using NuttyBot;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

if (args is ["-I", "-u", _, var outputFile])
{
    using var request = JsonDocument.Parse(await Console.In.ReadToEndAsync());
    var body = request.RootElement;
    string text = body.GetProperty("text").GetString()!;
    Require(body.GetProperty("voice").GetString() == "am_fenrir", "Voice reaches helper");
    Require(body.GetProperty("speed").GetDouble() == 0.9 && body.GetProperty("cpu_threads").GetInt32() == 2, "CPU and speed settings reach helper");
    double pitchCents = body.GetProperty("pitch_cents").GetDouble();
    Require(pitchCents == 0 || (pitchCents == 400 && File.Exists(body.GetProperty("ffmpeg_executable").GetString())), "Pitch setting and FFmpeg path reach helper");
    Require(Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES") == "-1" &&
        Environment.GetEnvironmentVariable("HF_HUB_OFFLINE") == "1", "CPU and offline environment");
    if (text == "error")
    {
        Console.Error.WriteLine("simulated synthesis failure " + new string('x', 20000));
        Environment.Exit(23);
    }
    if (text == "missing") return;
    if (text == "invalid") { await File.WriteAllBytesAsync(outputFile, new byte[50]); return; }
    if (text == "oversize") { using var file = File.Create(outputFile); file.SetLength(25 * 1024 * 1024); return; }
    if (text.StartsWith("hang:"))
    {
        string marker = text["hang:".Length..];
        await File.WriteAllTextAsync(marker + ".tmp", JsonSerializer.Serialize(new { pid = Environment.ProcessId, directory = Path.GetDirectoryName(outputFile) }));
        File.Move(marker + ".tmp", marker);
        await Task.Delay(Timeout.Infinite);
        return;
    }
    Require(text == "Luke 1:45. Quoted \"words\", Unicode: caf\u00e9. $(not-a-command)", "Text reaches helper intact as JSON data");
    await File.WriteAllBytesAsync(outputFile, Wav());
    return;
}

string root = Path.Combine(Path.GetTempPath(), "NuttyBotSpeechChecks", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string script = Path.Combine(root, "helper.py");
await File.WriteAllTextAsync(script, "fixture helper executed by the test apphost");
var settings = new KokoroSpeechSettings
{
    Enabled = true, PythonExecutable = Environment.ProcessPath!, Voice = "am_fenrir",
    Speed = 0.9, CpuThreads = 2, TimeoutSeconds = 15
};
var checks = new (string Name, Func<Task> Run)[]
{
    ("Disabled speech starts no helper and needs no installation", async () =>
    {
        using var audio = await new KokoroSpeech(new(), "missing.py").GenerateAsync("verse", CancellationToken.None);
        Require(audio is null, "Disabled speech returns no attachment");
    }),
    ("Speech configuration rejects invalid resources before launching a helper", () =>
    {
        foreach (var invalid in new[]
        {
            settings with { PythonExecutable = "missing.exe" }, settings with { Voice = "am_fenrir;echo" },
            settings with { Speed = double.NaN }, settings with { Speed = 0.1 },
            settings with { CpuThreads = 0 }, settings with { TimeoutSeconds = 0 },
            settings with { PitchCents = double.NaN }, settings with { PitchCents = 1201 },
            settings with { PitchCents = 400, FfmpegExecutable = "missing.exe" }
        }) Expect<Exception>(invalid.Validate);
        return Task.CompletedTask;
    }),
    ("CPU helper receives literal Unicode text and returns a WAV attachment", async () =>
    {
        using var audio = await new KokoroSpeech(settings, script).GenerateAsync(
            "Luke 1:45. Quoted \"words\", Unicode: caf\u00e9. $(not-a-command)", CancellationToken.None);
        Require(audio is not null && audio.Position == 0 && audio.ToArray().SequenceEqual(Wav()), "Recording ready to attach from the beginning");
    }),
    ("Helper failures preserve bounded diagnostic text", async () =>
    {
        var error = await ExpectAsync<IOException>(() => new KokoroSpeech(settings, script).GenerateAsync("error", CancellationToken.None));
        Require(error.Message.Contains("23") && error.Message.Contains("simulated synthesis failure") && error.Message.Length < 9000, "Bounded actionable diagnostics");
    }),
    ("Configured pitch and FFmpeg settings are passed without changing speech speed", async () =>
    {
        using var audio = await new KokoroSpeech(settings with { PitchCents = 400, FfmpegExecutable = Environment.ProcessPath! }, script)
            .GenerateAsync("Luke 1:45. Quoted \"words\", Unicode: caf\u00e9. $(not-a-command)", CancellationToken.None);
        Require(audio is { Length: > 44 }, "Pitch-capable helper returns audio");
    }),
    ("Missing, invalid and oversized helper output cannot be uploaded as speech", async () =>
    {
        foreach (string scenario in new[] { "missing", "invalid", "oversize" })
            await ExpectAsync<InvalidDataException>(() => new KokoroSpeech(settings, script).GenerateAsync(scenario, CancellationToken.None));
    }),
    ("Cancellation kills the owned helper and removes its temporary recording directory", async () =>
    {
        string marker = Path.Combine(root, "cancel.json");
        using var cancellation = new CancellationTokenSource();
        var generation = new KokoroSpeech(settings, script).GenerateAsync("hang:" + marker, cancellation.Token);
        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(marker)) await Task.Delay(20, startup.Token);
        await cancellation.CancelAsync();
        await ExpectAsync<OperationCanceledException>(() => generation);
        VerifyStopped(marker);
    }),
    ("A speech timeout stops the helper and remains distinguishable from shutdown", async () =>
    {
        string marker = Path.Combine(root, "timeout.json");
        await ExpectAsync<TimeoutException>(() => new KokoroSpeech(settings with { TimeoutSeconds = 2 }, script)
            .GenerateAsync("hang:" + marker, CancellationToken.None));
        Require(File.Exists(marker), "Helper actually started before timeout");
        VerifyStopped(marker);
    })
};

try
{
    foreach (var (name, run) in checks) { await run(); Console.WriteLine("PASS: " + name); }
    Console.WriteLine($"All {checks.Length} speech checks passed without model inference or Discord.");
    if (args.Contains("--live"))
    {
        var watch = Stopwatch.StartNew();
        var liveSettings = KokoroSpeechSettings.Load(Path.GetFullPath("NuttyBot/speech.local.json"));
        using var audio = await new KokoroSpeech(liveSettings, Path.GetFullPath("NuttyBot/Speech/kokoro_speech.py"))
            .GenerateAsync("Luke 1:45. And blessed is she that believed: for there shall be a performance of those things which were told her from the Lord.", CancellationToken.None);
        Require(audio is { Length: > 1000 }, "Live local Fenrir returned audio");
        Console.WriteLine($"PASS: Live Fenrir CPU generation through the C# bridge: {audio!.Length:N0} bytes in {watch.Elapsed.TotalSeconds:F1}s. No Discord message was sent.");
    }
}
finally
{
    // Remove only files in this check's explicitly created directory.
    foreach (string file in Directory.EnumerateFiles(root)) File.Delete(file);
    Directory.Delete(root);
}

static void VerifyStopped(string marker)
{
    using var json = JsonDocument.Parse(File.ReadAllText(marker));
    int pid = json.RootElement.GetProperty("pid").GetInt32();
    bool running;
    try { using var process = Process.GetProcessById(pid); running = !process.HasExited; }
    catch (ArgumentException) { running = false; }
    Require(!running, "Owned helper no longer runs");
    Require(!Directory.Exists(json.RootElement.GetProperty("directory").GetString()), "Temporary recording directory removed");
}

static byte[] Wav()
{
    byte[] bytes = new byte[60];
    Encoding.ASCII.GetBytes("RIFF").CopyTo(bytes, 0);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
    Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(bytes, 8);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 24000);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 48000);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
    Encoding.ASCII.GetBytes("data").CopyTo(bytes, 36);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), 16);
    return bytes;
}

static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Expect<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
static async Task<T> ExpectAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T error) { return error; }
    throw new Exception("Expected " + typeof(T).Name);
}
