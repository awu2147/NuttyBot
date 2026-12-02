using System.Buffers.Binary;
using System.Net.Http.Json;
using System.Text.Json;

namespace NuttyBot;

internal sealed record GeneratedBotImage(byte[] Png, long Seed);

internal sealed class ComfyImageGenerator(
    ImageGenerationSettings settings, HttpClient http,
    Func<IComfyImageRuntime> runtimeFactory, TimeSpan? pollInterval = null, TimeProvider? timeProvider = null) : IAsyncDisposable
{
    private const int MaximumImageBytes = 8 * 1024 * 1024;
    private readonly TimeSpan _poll = pollInterval ?? TimeSpan.FromMilliseconds(750);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _disposeLock = new();
    private IComfyImageRuntime? _runtime;
    private ITimer? _idleTimer;
    private DateTimeOffset? _idleDeadline;
    private volatile bool _disposed;
    private Task? _disposeTask;

    public async Task<GeneratedBotImage> GenerateAsync(string subject, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 2000)
            throw new ArgumentException("Supply an image subject of at most 2,000 characters.", nameof(subject));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        var ct = timeout.Token;
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _idleDeadline = null;
            _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_runtime is not null)
            {
                try { _runtime.ThrowIfExited(); }
                catch (IOException) { await StopRuntimeAsync(); }
            }
            if (_runtime is null)
            {
                _runtime = runtimeFactory();
                await _runtime.StartAsync(ct);
            }
            var image = await GenerateCoreAsync(subject, _runtime, ct);
            ct.ThrowIfCancellationRequested();
            if (settings.IdleTimeoutSeconds == 0)
                await StopRuntimeAsync();
            else
            {
                var idle = TimeSpan.FromSeconds(settings.IdleTimeoutSeconds);
                _idleDeadline = _clock.GetUtcNow() + idle;
                _idleTimer ??= _clock.CreateTimer(static state =>
                {
                    _ = ((ComfyImageGenerator)state!).StopIfIdleAsync();
                }, this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _idleTimer.Change(idle, Timeout.InfiniteTimeSpan);
            }
            return image;
        }
        catch
        {
            // A cancelled/failed request may still be executing on the server.
            // Stop our process immediately instead of reusing uncertain state.
            await StopRuntimeAsync();
            throw;
        }
        finally { _gate.Release(); }
    }

    private async Task<GeneratedBotImage> GenerateCoreAsync(string subject, IComfyImageRuntime runtime, CancellationToken ct)
    {
        await WaitUntilReadyAsync(runtime, ct);

        long seed = Random.Shared.NextInt64(0, 1L << 53);
        using var queued = await http.PostAsJsonAsync("prompt", new
        {
            client_id = Guid.NewGuid().ToString("N"), prompt = ComfyWorkflow.Build(subject, settings, seed)
        }, ct);
        queued.EnsureSuccessStatusCode();
        using var queueJson = await ReadJsonAsync(queued, ct);
        var root = queueJson.RootElement;
        if (root.TryGetProperty("error", out _) ||
            (root.TryGetProperty("node_errors", out var errors) && errors.ValueKind == JsonValueKind.Object && errors.EnumerateObject().Any()) ||
            !root.TryGetProperty("prompt_id", out var id) || !Guid.TryParse(id.GetString(), out var promptId))
            throw new InvalidDataException("ComfyUI rejected the workflow. Update ComfyUI and check the three model files.");

        string historyPath = $"history/{promptId}";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            runtime.ThrowIfExited();
            using var response = await http.GetAsync(historyPath, ct);
            response.EnsureSuccessStatusCode();
            using var history = await ReadJsonAsync(response, ct);
            if (history.RootElement.TryGetProperty(promptId.ToString(), out var result))
            {
                if (result.TryGetProperty("status", out var status))
                {
                    if (status.TryGetProperty("status_str", out var statusText) && statusText.GetString() == "error")
                        throw new InvalidOperationException("ComfyUI image generation failed. Check its logs for memory or model errors.");
                    if (status.TryGetProperty("completed", out var completed) && completed.ValueKind == JsonValueKind.True)
                    {
                        if (result.TryGetProperty("outputs", out var outputs) &&
                            outputs.TryGetProperty("12", out var output) &&
                            output.TryGetProperty("images", out var images) && images.GetArrayLength() == 1)
                        {
                            byte[] png = await DownloadAsync(images[0], ct);
                            runtime.DeleteTemporaryImage(images[0].GetProperty("filename").GetString()!,
                                images[0].GetProperty("subfolder").GetString()!);
                            // Keep model caches, but discard this request's
                            // completed history so a long warm session is bounded.
                            using var deleted = await http.PostAsJsonAsync("history", new { delete = new[] { promptId.ToString() } }, ct);
                            deleted.EnsureSuccessStatusCode();
                            return new GeneratedBotImage(png, seed);
                        }
                        throw new InvalidDataException("ComfyUI finished without a single image.");
                    }
                }
            }
            await Task.Delay(_poll, ct);
        }
    }

    // Normal chat uses Ollama on the same GPU. Unload image models from VRAM
    // while retaining ComfyUI and its CPU-side model cache for the next drawing.
    public async Task ReleaseGpuForChatAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_runtime is null) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                _runtime.ThrowIfExited();
                using var freed = await http.PostAsJsonAsync("free", new { unload_models = true, free_memory = false }, timeout.Token);
                freed.EnsureSuccessStatusCode();
                // /free acknowledges a queued flag, not completed unloading.
                // Confirm this process's torch reservation before loading Qwen.
                while (true)
                {
                    using var response = await http.GetAsync("system_stats", timeout.Token);
                    response.EnsureSuccessStatusCode();
                    using var stats = await ReadJsonAsync(response, timeout.Token);
                    var devices = stats.RootElement.GetProperty("devices").EnumerateArray()
                        .Where(device => device.GetProperty("type").GetString() == "cuda").ToArray();
                    if (devices.Length > 0 && devices.All(device => device.GetProperty("torch_vram_total").GetInt64() <= 64 * 1024 * 1024))
                        return;
                    await Task.Delay(_poll, timeout.Token);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Stopping warm ComfyUI to free GPU for chat: {ex.Message}");
                await StopRuntimeAsync();
                ct.ThrowIfCancellationRequested();
            }
        }
        finally { _gate.Release(); }
    }

    private async Task StopIfIdleAsync()
    {
        await _gate.WaitAsync();
        try
        {
            // An old timer callback can be queued behind a newer drawing.
            // Recheck its current deadline while holding the generation gate.
            if (_idleDeadline is { } deadline && _clock.GetUtcNow() >= deadline)
                await StopRuntimeAsync();
        }
        catch (Exception ex) { Console.WriteLine($"Could not stop idle ComfyUI: {ex.Message}"); }
        finally { _gate.Release(); }
    }

    private async Task StopRuntimeAsync()
    {
        _idleDeadline = null;
        _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var runtime = _runtime;
        _runtime = null;
        if (runtime is not null) await runtime.DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeLock) return new ValueTask(_disposeTask ??= ShutdownAsync());
    }

    private async Task ShutdownAsync()
    {
        _disposed = true;
        await _shutdown.CancelAsync();
        await _gate.WaitAsync();
        try
        {
            await StopRuntimeAsync();
            if (_idleTimer is not null) await _idleTimer.DisposeAsync();
        }
        finally { _gate.Release(); }
    }

    private async Task WaitUntilReadyAsync(IComfyImageRuntime runtime, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            runtime.ThrowIfExited();
            try
            {
                using var response = await http.GetAsync("system_stats", ct);
                response.EnsureSuccessStatusCode();
                return;
            }
            catch (HttpRequestException) when (DateTimeOffset.UtcNow < deadline) { }
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("ComfyUI did not become ready within 90 seconds.");
            await Task.Delay(_poll, ct);
        }
    }

    private async Task<byte[]> DownloadAsync(JsonElement image, CancellationToken ct)
    {
        string filename = image.GetProperty("filename").GetString() ?? "";
        string subfolder = image.GetProperty("subfolder").GetString() ?? "";
        string type = image.GetProperty("type").GetString() ?? "";
        if (filename.Length == 0 || filename != Path.GetFileName(filename) ||
            subfolder.Split('/', '\\').Any(part => part == "..") || type != "temp")
            throw new InvalidDataException("Unexpected ComfyUI output location.");
        string url = $"view?filename={Uri.EscapeDataString(filename)}&subfolder={Uri.EscapeDataString(subfolder)}&type=temp";
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumImageBytes) throw new InvalidDataException("Generated image is too large for upload.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        byte[] block = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(block, ct)) != 0)
        {
            if (buffer.Length + count > MaximumImageBytes) throw new InvalidDataException("Generated image is too large for upload.");
            buffer.Write(block, 0, count);
        }
        byte[] png = buffer.ToArray();
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)) != settings.Width ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)) != settings.Height)
            throw new InvalidDataException("ComfyUI did not return a PNG with the requested dimensions.");
        return png;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
}
