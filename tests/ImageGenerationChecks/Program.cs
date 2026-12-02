using NuttyBot;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

if (args.Contains("--job-child"))
{
    await Task.Delay(TimeSpan.FromSeconds(45));
    return;
}

var checks = new (string Name, Func<Task> Run)[]
{
    ("Explicit drawing requests cannot steal poems, shop lookups or figurative drawing", CheckRouting),
    ("Image generation is disabled without configuration and rejects invalid resource settings", CheckSettings),
    ("A queued image uses its own history and bounded PNG, then disposes its runtime", CheckSuccess),
    ("Cancellation stops an image request and disposes its runtime", CheckCancellation),
    ("Workflow rejection, execution failure and invalid outputs dispose the runtime", CheckFailures),
    ("Windows job closure terminates only its owned helper process", CheckJob),
    ("Warm drawings reuse one runtime and reset the idle deadline", CheckWarmReuse),
    ("A stale idle callback cannot interrupt an active or recently completed drawing", CheckWarmTimerRace),
    ("Shutdown stops both idle and active warm runtimes", CheckWarmShutdown),
    ("A failed warm drawing stops the runtime and the next request starts fresh", CheckWarmFailure),
    ("Chat releases GPU memory without resetting the drawing idle deadline", CheckChatGpuRelease),
    ("An unconfirmed GPU release stops the owned runtime before chat", CheckChatGpuFailure)
};
foreach (var (name, run) in checks)
{
    await run();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"All {checks.Length} image checks passed. No Discord, Ollama, ComfyUI or GPU generation was used.");

static Task CheckRouting()
{
    foreach (string text in new[]
    {
        "draw a little yellow alien named gio", "Can you draw me a cat?", "please generate an image of a casino",
        "could you create a picture showing a rainy street", "can we get a picture of a tiny astronaut",
        "paint a moonlit beach", "make me an illustration of a tree"
    }) Require(ImageGenerationRequest.TryParse(text, out var subject) && subject.Length > 0, text);
    foreach (string text in new[]
    {
        "can we get a poem about a little yellow alien named gio", "write a song about drawing",
        "what's in the fortnite shop right now", "is the picture skin in the shop?", "how do I draw a cat?",
        "draw a conclusion from this", "draw cards", "can you draw a comparison between these?",
        "generate a poem about a picture", "this image is great", "draw "
    }) Require(!ImageGenerationRequest.TryParse(text, out _), text);
    return Task.CompletedTask;
}

static Task CheckSettings()
{
    Require(!ImageGenerationSettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")).Enabled, "Absent config must not start models");
    foreach (var settings in new[]
    {
        new ImageGenerationSettings { Enabled = true, Port = 11434 },
        new ImageGenerationSettings { Enabled = true, Port = 65536 },
        new ImageGenerationSettings { Enabled = true, Width = 4096 },
        new ImageGenerationSettings { Enabled = true, Height = 513 },
        new ImageGenerationSettings { Enabled = true, TimeoutSeconds = 1 },
        new ImageGenerationSettings { Enabled = true, IdleTimeoutSeconds = -1 },
        new ImageGenerationSettings { Enabled = true, IdleTimeoutSeconds = 1801 }
    })
    {
        try { settings.Validate(); throw new Exception("Invalid settings accepted"); }
        catch (InvalidDataException) { }
    }
    Require(new ImageGenerationSettings().Endpoint.Host == "127.0.0.1", "Fixed loopback endpoint");
    Require(new ImageGenerationSettings().IdleTimeoutSeconds == 180, "Existing configs default to three minutes warm");
    return Task.CompletedTask;
}

static async Task CheckSuccess()
{
    var runtime = new FakeRuntime();
    string id = Guid.NewGuid().ToString();
    int histories = 0;
    byte[] expected = FakePng();
    using var http = Http(async (request, ct) =>
    {
        Require(!runtime.Disposed, "Runtime alive while reading output");
        string path = request.RequestUri!.AbsolutePath;
        if (path == "/system_stats" || path == "/history") return Json("{}");
        if (path == "/prompt")
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var graph = payload.RootElement.GetProperty("prompt");
            Require(graph.GetProperty("4").GetProperty("inputs").GetProperty("prompt").GetString() == "a cat \"on the moon\"", "Prompt is literal JSON data");
            Require(graph.GetProperty("2").GetProperty("inputs").GetProperty("device").GetString() == "cpu", "Encoder on CPU");
            var latent = graph.GetProperty("5").GetProperty("inputs");
            Require(latent.GetProperty("width").GetInt32() == 512 && latent.GetProperty("height").GetInt32() == 512 && latent.GetProperty("batch_size").GetInt32() == 1, "Bounded single image");
            Require(graph.GetProperty("9").GetProperty("inputs").GetProperty("sigmas").GetString()!.Split(',').Length == 9, "Eight Turbo steps");
            Require(graph.GetProperty("12").GetProperty("class_type").GetString() == "PreviewImage", "Temporary output only");
            Require(graph.EnumerateObject().Count() == 12, "No extra prompt enhancer or arbitrary tool nodes");
            return Json(Queued(id));
        }
        if (path == $"/history/{id}") return ++histories == 1 ? Json("{}") : Json(History(id));
        Require(path == "/view", "Only expected endpoints");
        Require(request.RequestUri.Query.Contains("type=temp"), "Read temporary output");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(expected) };
    });
    var result = await Generator(http, runtime).GenerateAsync("a cat \"on the moon\"", CancellationToken.None);
    Require(result.Png.SequenceEqual(expected) && result.Seed is >= 0 and < (1L << 53), "PNG and safe seed returned");
    Require(runtime.Disposed && histories == 2, "Runtime stopped after completion");
}

static async Task CheckCancellation()
{
    var runtime = new FakeRuntime();
    using var cancel = new CancellationTokenSource();
    using var http = Http(async (_, ct) =>
    {
        cancel.Cancel();
        await Task.Delay(Timeout.Infinite, ct);
        throw new Exception("Unreachable");
    });
    await ExpectFailure<OperationCanceledException>(() => Generator(http, runtime).GenerateAsync("a tree", cancel.Token));
    Require(runtime.Disposed, "Cancellation releases runtime");
}

static async Task CheckFailures()
{
    foreach (string mode in new[] { "rejected", "execution", "missing", "corrupt", "size", "path", "startup" })
    {
        var runtime = new FakeRuntime { FailStart = mode == "startup" };
        string id = Guid.NewGuid().ToString();
        using var http = Http((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            HttpResponseMessage response;
            if (path == "/system_stats") response = Json("{}");
            else if (path == "/prompt") response = mode == "rejected" ? Json("""{"error":{"type":"missing_node"}}""") : Json(Queued(id));
            else if (path.StartsWith("/history/")) response = Json(mode switch
            {
                "execution" => """{"$id":{"status":{"status_str":"error","completed":false}}}""".Replace("$id", id),
                "missing" => """{"$id":{"status":{"status_str":"success","completed":true},"outputs":{}}}""".Replace("$id", id),
                "path" => History(id, "../other.png"),
                _ => History(id)
            });
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(mode == "corrupt" ? Encoding.UTF8.GetBytes("not a PNG") : FakePng()) };
                if (mode == "size") response.Content.Headers.ContentLength = 9 * 1024 * 1024;
            }
            return Task.FromResult(response);
        });
        await ExpectFailure<Exception>(() => Generator(http, runtime).GenerateAsync("a cat", CancellationToken.None));
        Require(runtime.Disposed, $"{mode} releases runtime");
    }
}

static async Task CheckJob()
{
    if (!OperatingSystem.IsWindows()) return;
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
    start.ArgumentList.Add("--job-child");
    using var process = Process.Start(start)!;
    try
    {
        using (var job = WindowsImageJob.Create())
        {
            WindowsImageJob.Assign(job, process);
            Require(!process.HasExited, "Helper started");
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync(timeout.Token);
        Require(process.HasExited, "Closing the job terminated the owned helper");
    }
    finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
}

static async Task CheckWarmReuse()
{
    var clock = new ManualClock();
    var runtimes = new List<FakeRuntime>();
    using var http = WarmHttp();
    await using var generator = WarmGenerator(http, clock, () => { var runtime = new FakeRuntime(); runtimes.Add(runtime); return runtime; });
    await generator.GenerateAsync("a cat", CancellationToken.None);
    clock.Advance(TimeSpan.FromSeconds(120));
    await generator.GenerateAsync("a dog", CancellationToken.None);
    Require(runtimes.Count == 1 && runtimes[0].StartCount == 1 && !runtimes[0].Disposed, "Two images reuse a single process");
    clock.Advance(TimeSpan.FromSeconds(60));
    Require(!runtimes[0].Disposed, "Original deadline no longer stops the process");
    clock.Advance(TimeSpan.FromSeconds(120));
    await runtimes[0].Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Require(runtimes[0].DisposeCount == 1, "Expired once after the last image");
    await generator.GenerateAsync("another cat", CancellationToken.None);
    Require(runtimes.Count == 2 && runtimes[1].StartCount == 1, "First image after expiry starts a new process");
}

static async Task CheckWarmTimerRace()
{
    var clock = new ManualClock();
    var runtime = new FakeRuntime();
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int prompts = 0;
    using var http = WarmHttp(async (request, ct) =>
    {
        if (request.RequestUri!.AbsolutePath == "/prompt" && ++prompts == 2)
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
        }
        return null;
    });
    await using var generator = WarmGenerator(http, clock, () => runtime);
    await generator.GenerateAsync("first", CancellationToken.None);
    var staleCallback = clock.CaptureCallback();
    var second = generator.GenerateAsync("second", CancellationToken.None);
    await entered.Task;
    clock.Advance(TimeSpan.FromMinutes(4));
    staleCallback(); // Simulate a callback queued just before disarming.
    Require(!runtime.Disposed, "In-flight image is never stopped by an old idle deadline");
    release.SetResult();
    await second;
    Require(!runtime.Disposed && runtime.StartCount == 1, "Queued callback respects the new deadline");
    clock.Advance(TimeSpan.FromMinutes(3));
    await runtime.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
}

static async Task CheckWarmShutdown()
{
    foreach (bool active in new[] { false, true })
    {
        var runtime = new FakeRuntime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = WarmHttp(async (request, ct) =>
        {
            if (active && request.RequestUri!.AbsolutePath == "/prompt")
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return null;
        });
        var clock = new ManualClock();
        var generator = WarmGenerator(http, clock, () => runtime);
        var drawing = generator.GenerateAsync("a cat", CancellationToken.None);
        if (active) await entered.Task;
        else { await drawing; Require(!runtime.Disposed, "Warm process before shutdown"); }
        await generator.DisposeAsync();
        if (active) await ExpectFailure<OperationCanceledException>(() => drawing);
        await generator.DisposeAsync();
        clock.Advance(TimeSpan.FromHours(1));
        Require(runtime.DisposeCount == 1, "Shutdown is prompt and idempotent, including an active drawing");
    }
}

static async Task CheckWarmFailure()
{
    bool fail = false;
    var runtimes = new List<FakeRuntime>();
    using var http = WarmHttp((request, _) => Task.FromResult<HttpResponseMessage?>(
        fail && request.RequestUri!.AbsolutePath == "/prompt" ? Json("""{"error":{"type":"failed"}}""") : null));
    await using var generator = WarmGenerator(http, new ManualClock(), () => { var runtime = new FakeRuntime(); runtimes.Add(runtime); return runtime; });
    await generator.GenerateAsync("first", CancellationToken.None);
    fail = true;
    await ExpectFailure<InvalidDataException>(() => generator.GenerateAsync("second", CancellationToken.None));
    Require(runtimes[0].Disposed, "A failed request stops warm execution");
    fail = false;
    await generator.GenerateAsync("third", CancellationToken.None);
    Require(runtimes.Count == 2, "Request after failure starts clean");
}

static async Task CheckChatGpuRelease()
{
    var clock = new ManualClock();
    var runtime = new FakeRuntime();
    bool freeing = false;
    int observations = 0;
    using var http = WarmHttp(async (request, ct) =>
    {
        string path = request.RequestUri!.AbsolutePath;
        if (path == "/free")
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Require(json.RootElement.GetProperty("unload_models").GetBoolean(), "Unload GPU models");
            Require(!json.RootElement.GetProperty("free_memory").GetBoolean(), "Preserve CPU-side execution cache");
            freeing = true;
            return Json("{}");
        }
        if (freeing && path == "/system_stats")
            return Json(++observations == 1
                ? """{"devices":[{"type":"cuda","torch_vram_total":4294967296}]}"""
                : """{"devices":[{"type":"cuda","torch_vram_total":0}]}""");
        return null;
    });
    await using var generator = WarmGenerator(http, clock, () => runtime);
    await generator.GenerateAsync("first", CancellationToken.None);
    clock.Advance(TimeSpan.FromSeconds(170));
    await generator.ReleaseGpuForChatAsync(CancellationToken.None);
    Require(observations == 2 && !runtime.Disposed, "Wait for GPU release but retain process");
    clock.Advance(TimeSpan.FromSeconds(10));
    await runtime.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Require(runtime.DisposeCount == 1, "Chat does not extend the image idle window");
}

static async Task CheckChatGpuFailure()
{
    var runtime = new FakeRuntime();
    using var http = WarmHttp((request, _) => Task.FromResult<HttpResponseMessage?>(
        request.RequestUri!.AbsolutePath == "/free" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null));
    await using var generator = WarmGenerator(http, new ManualClock(), () => runtime);
    await generator.GenerateAsync("first", CancellationToken.None);
    await generator.ReleaseGpuForChatAsync(CancellationToken.None);
    Require(runtime.Disposed, "Stop process if GPU unload cannot be confirmed");
}

static ComfyImageGenerator WarmGenerator(HttpClient http, ManualClock clock, Func<IComfyImageRuntime> factory)
    => new(new ImageGenerationSettings(), http, factory, TimeSpan.Zero, clock);

static HttpClient WarmHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>>? intercept = null)
{
    string id = Guid.NewGuid().ToString();
    return Http(async (request, ct) =>
    {
        if (intercept is not null && await intercept(request, ct) is { } custom) return custom;
        return request.RequestUri!.AbsolutePath switch
        {
            "/system_stats" or "/history" => Json("{}"),
            "/prompt" => Json(Queued(id)),
            "/view" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FakePng()) },
            var path when path == $"/history/{id}" => Json(History(id)),
            var path => throw new Exception($"Unexpected endpoint {path}")
        };
    });
}

static ComfyImageGenerator Generator(HttpClient http, FakeRuntime runtime)
    => new(new ImageGenerationSettings { IdleTimeoutSeconds = 0 }, http, () => runtime, TimeSpan.Zero);
static HttpClient Http(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    => new(new FakeHandler(send)) { BaseAddress = new Uri("http://127.0.0.1:8189/") };
static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
static string Queued(string id) => JsonSerializer.Serialize(new { prompt_id = id, node_errors = new { } });
static string History(string id, string filename = "image.png")
    => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        [id] = new
        {
            status = new { status_str = "success", completed = true },
            outputs = new Dictionary<string, object>
            {
                ["12"] = new { images = new[] { new { filename, subfolder = "", type = "temp" } } }
            }
        }
    });
// Only the header is needed to exercise transport guards, not image decoding.
static byte[] FakePng()
{
    byte[] png = new byte[33];
    new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(png, 0);
    "IHDR"u8.CopyTo(png.AsSpan(12));
    BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), 512);
    BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20, 4), 512);
    return png;
}
static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task ExpectFailure<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}
sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
}
sealed class FakeRuntime : IComfyImageRuntime
{
    public bool Disposed { get; private set; }
    public bool FailStart { get; init; }
    public int StartCount { get; private set; }
    public int DisposeCount { get; private set; }
    public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task StartAsync(CancellationToken ct) { StartCount++; if (FailStart) throw new IOException("Failed startup"); return Task.CompletedTask; }
    public void ThrowIfExited() { }
    public ValueTask DisposeAsync() { Disposed = true; DisposeCount++; Stopped.TrySetResult(); return ValueTask.CompletedTask; }
}

sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
    private readonly List<ManualTimer> _timers = new();
    public override DateTimeOffset GetUtcNow() => _now;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }
    public Action CaptureCallback() => _timers.Single().InvokeCallback;
    public void Advance(TimeSpan duration)
    {
        _now += duration;
        foreach (var timer in _timers.ToArray()) timer.FireIfDue();
    }
    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset? _due;
        private bool _disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.GetUtcNow() + dueTime;
            return true;
        }
        public void InvokeCallback() => callback(state);
        public void FireIfDue()
        {
            if (!_disposed && _due is { } due && clock.GetUtcNow() >= due)
            {
                _due = null;
                InvokeCallback();
            }
        }
        public void Dispose() { _disposed = true; _due = null; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
