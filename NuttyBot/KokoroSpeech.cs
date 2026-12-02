using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuttyBot;

internal sealed record KokoroSpeechSettings
{
    public bool Enabled { get; init; }
    public string PythonExecutable { get; init; } = "";
    public string EspeakLibrary { get; init; } = "";
    public string CacheDirectory { get; init; } = "";
    public string Voice { get; init; } = "am_fenrir";
    public double Speed { get; init; } = 1;
    public double PitchCents { get; init; }
    public string FfmpegExecutable { get; init; } = "";
    public int CpuThreads { get; init; } = 2;
    public int TimeoutSeconds { get; init; } = 120;

    public static KokoroSpeechSettings Load(string? file = null)
    {
        file ??= Path.Combine(AppContext.BaseDirectory, "speech.local.json");
        return File.Exists(file)
            ? JsonSerializer.Deserialize<KokoroSpeechSettings>(File.ReadAllText(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
              ?? throw new InvalidDataException("Empty speech configuration.")
            : new();
    }

    public void Validate()
    {
        if (!Path.IsPathFullyQualified(PythonExecutable) || !File.Exists(PythonExecutable))
            throw new FileNotFoundException("Set speech.local.json PythonExecutable to Kokoro's isolated Python.");
        if (EspeakLibrary.Length > 0 && (!Path.IsPathFullyQualified(EspeakLibrary) || !File.Exists(EspeakLibrary)))
            throw new FileNotFoundException("The configured eSpeak NG library does not exist.");
        if (CacheDirectory.Length > 0 && (!Path.IsPathFullyQualified(CacheDirectory) || !Directory.Exists(CacheDirectory)))
            throw new DirectoryNotFoundException("The configured Kokoro model cache does not exist.");
        if (!Regex.IsMatch(Voice, @"^am_[a-z]+$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            throw new InvalidDataException("Choose an American English male Kokoro voice, such as am_fenrir.");
        if (!double.IsFinite(Speed) || Speed is < 0.5 or > 2 || CpuThreads is < 1 or > 8 || TimeoutSeconds is < 1 or > 600)
            throw new InvalidDataException("Speech speed must be 0.5-2, CPU threads 1-8, and timeout 1-600 seconds.");
        if (!double.IsFinite(PitchCents) || PitchCents is < -1200 or > 1200)
            throw new InvalidDataException("Speech pitch must be between -1200 and +1200 cents.");
        if (PitchCents != 0 && (!Path.IsPathFullyQualified(FfmpegExecutable) || !File.Exists(FfmpegExecutable)))
            throw new FileNotFoundException("Set FfmpegExecutable to an FFmpeg build with Rubber Band support for pitch shifting.");
    }
}

internal sealed class KokoroSpeech(KokoroSpeechSettings settings, string? scriptPath = null)
{
    private readonly string _scriptPath = scriptPath ?? Path.Combine(AppContext.BaseDirectory, "Speech", "kokoro_speech.py");
    private const int MaxAudioBytes = 24 * 1024 * 1024;

    public async Task<MemoryStream?> GenerateAsync(string text, CancellationToken ct)
    {
        if (!settings.Enabled) return null;
        settings.Validate();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000)
            throw new InvalidDataException("Speech requires between 1 and 8,000 characters.");
        if (!File.Exists(_scriptPath)) throw new FileNotFoundException("Kokoro speech helper is missing.", _scriptPath);

        string directory = Path.Combine(Path.GetTempPath(), "NuttyBotSpeech", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string outputFile = Path.Combine(directory, "sermon.wav");
        var start = new ProcessStartInfo(settings.PythonExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_scriptPath))!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in new[] { "-I", "-u", Path.GetFullPath(_scriptPath), outputFile })
            start.ArgumentList.Add(argument);
        start.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
        // The Fenrir installation test downloads the required files once.
        // Normal bot requests use that cache without checking the internet.
        start.Environment["HF_HUB_OFFLINE"] = "1";
        if (settings.EspeakLibrary.Length > 0)
            start.Environment["PHONEMIZER_ESPEAK_LIBRARY"] = settings.EspeakLibrary;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using var process = new Process { StartInfo = start };
        bool started = false;
        Task<string>? stdout = null;
        Task<string>? stderr = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            started = process.Start();
            if (!started) throw new IOException("Could not start Kokoro.");
            stdout = ReadDiagnosticsAsync(process.StandardOutput, timeout.Token);
            stderr = ReadDiagnosticsAsync(process.StandardError, timeout.Token);
            string request = JsonSerializer.Serialize(new
            {
                text, voice = settings.Voice, speed = settings.Speed,
                cpu_threads = settings.CpuThreads, cache_directory = settings.CacheDirectory,
                pitch_cents = settings.PitchCents, ffmpeg_executable = settings.FfmpegExecutable
            });
            await process.StandardInput.WriteAsync(request.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            string diagnostics = (await stderr) + (await stdout);
            if (process.ExitCode != 0)
                throw new IOException($"Kokoro exited with code {process.ExitCode}: {diagnostics}");
            var info = new FileInfo(outputFile);
            if (!info.Exists || info.Length is < 44 or > MaxAudioBytes)
                throw new InvalidDataException("Kokoro did not produce a bounded WAV recording.");
            byte[] bytes = await File.ReadAllBytesAsync(outputFile, timeout.Token);
            if (!bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
                throw new InvalidDataException("Kokoro output is not a WAV recording.");
            return new MemoryStream(bytes, writable: false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Kokoro did not finish within {settings.TimeoutSeconds} seconds.", ex);
        }
        finally
        {
            if (started)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(cleanup.Token); }
                catch (OperationCanceledException) { Console.WriteLine("Could not confirm Kokoro stopped after cancellation."); }
                // Observe both pipe readers even when a generation is cancelled.
                try { await Task.WhenAll(stdout!, stderr!).WaitAsync(cleanup.Token); }
                catch (OperationCanceledException) { }
                catch (IOException) { }
            }
            try { File.Delete(outputFile); Directory.Delete(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Console.WriteLine($"Could not remove temporary speech output: {ex.Message}"); }
        }
    }

    private static async Task<string> ReadDiagnosticsAsync(StreamReader reader, CancellationToken ct)
    {
        var result = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            int available = 4096 - result.Length;
            if (available > 0) result.Append(buffer, 0, Math.Min(available, count));
        }
        return result.ToString();
    }
}
