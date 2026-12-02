using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuttyBot;

internal sealed record ImageGenerationSettings
{
    public bool Enabled { get; init; }
    public string ComfyDirectory { get; init; } = "";
    public string PythonExecutable { get; init; } = "";
    public int Port { get; init; } = 8189;
    public int Width { get; init; } = 512;
    public int Height { get; init; } = 512;
    public int TimeoutSeconds { get; init; } = 600;
    public int IdleTimeoutSeconds { get; init; } = 180;
    public Uri Endpoint => new($"http://127.0.0.1:{Port}/");

    public static ImageGenerationSettings Load(string? file = null)
    {
        file ??= Path.Combine(AppContext.BaseDirectory, "image-generation.local.json");
        return File.Exists(file)
            ? JsonSerializer.Deserialize<ImageGenerationSettings>(File.ReadAllText(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
              ?? throw new InvalidDataException("Empty image configuration.")
            : new();
    }

    public void Validate()
    {
        if (!Enabled) throw new InvalidOperationException("Image generation is disabled.");
        if (Port is < 1024 or > 65535 || Port == 11434)
            throw new InvalidDataException("Choose a dedicated ComfyUI port between 1024 and 65535.");
        if (Width is < 256 or > 1024 || Height is < 256 or > 1024 || Width % 64 != 0 || Height % 64 != 0)
            throw new InvalidDataException("Image dimensions must be multiples of 64 between 256 and 1024.");
        if (TimeoutSeconds is < 30 or > 1800)
            throw new InvalidDataException("Image timeout must be between 30 and 1800 seconds.");
        if (IdleTimeoutSeconds is < 0 or > 1800)
            throw new InvalidDataException("Image idle timeout must be between 0 and 1800 seconds.");
        if (!Path.IsPathFullyQualified(ComfyDirectory) || !File.Exists(Path.Combine(ComfyDirectory, "main.py")) ||
            !Path.IsPathFullyQualified(PythonExecutable) || !File.Exists(PythonExecutable))
            throw new InvalidDataException("Set the ComfyUI directory and its isolated Python executable.");
        foreach (string model in ComfyWorkflow.ModelPaths)
            if (!File.Exists(Path.Combine(ComfyDirectory, "models", model)))
                throw new FileNotFoundException($"Missing image model: {model}. Run Setup-ImageGeneration.ps1.");
    }
}

internal static class ImageGenerationRequest
{
    // Explicit requests only: neither shop tools nor casual/creative text get to
    // choose arbitrary workflows or start an expensive generation by accident.
    private static readonly Regex Request = new(
        @"^\s*(?:(?:hey|please)[,\s]+)?(?:(?:can|could|would|will)\s+(?:you|we)\s+)?(?:please\s+)?(?:" +
        @"(?:generate|create|make|give|get)\s+(?:(?:me|us)\s+)?(?:an?\s+)?(?:image|picture|illustration|photo|painting|drawing)\s+(?:of|showing|depicting)\s+|" +
        @"(?:draw|paint|sketch|illustrate)\s+(?:(?:me|us)\s+)?)(?<subject>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Figurative = new(
        @"^(?:a\s+)?(?:conclusion|comparison|distinction|parallel|blank|card|cards|attention|breath|line\s+between)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool TryParse(string text, out string subject)
    {
        var match = Request.Match(text);
        subject = match.Success ? match.Groups["subject"].Value.Trim() : "";
        if (subject.Length == 0 || Figurative.IsMatch(subject))
        {
            subject = "";
            return false;
        }
        return true;
    }
}
