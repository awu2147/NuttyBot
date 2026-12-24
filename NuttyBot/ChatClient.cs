using System.Text.Json;
using System.Text.Json.Serialization;

namespace NuttyBot;

internal interface IChatClient : IDisposable
{
    string ProviderName { get; }
    string ModelName { get; }
    bool IsLocal { get; }
    Task<string> ReplyAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct, ChatReplyStyle? style = null);
    Task UnloadAsync(CancellationToken ct);
}

internal interface IImageChatClient
{
    bool ImageGenerationEnabled { get; }
    Task<ChatMessage> ReplyWithImageAsync(IReadOnlyList<ChatMessage> messages, string? safetyIdentifier, CancellationToken ct);
}

internal sealed record GeneratedChatImage(byte[] Data)
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const string FileName = "nuttybot.png";

    public static GeneratedChatImage FromBase64(string encoded)
    {
        if (encoded.Length > ((MaxBytes + 2) / 3) * 4)
            throw new InvalidDataException("The generated image exceeds the upload size limit.");
        byte[] data;
        try { data = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw new InvalidDataException("OpenAI returned invalid image data."); }
        if (data.Length > MaxBytes || data.Length < 8 ||
            !data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("OpenAI returned an oversized or invalid PNG image.");
        return new(data);
    }
}

internal sealed record ChatImageInput(string MediaType, byte[] Data)
{
    public string DataUrl => $"data:{MediaType};base64,{Convert.ToBase64String(Data)}";
}

internal sealed record ChatMessage(string Role, string Content,
    [property: JsonIgnore] GeneratedChatImage? GeneratedImage = null,
    [property: JsonIgnore] IReadOnlyList<ChatImageInput>? InputImages = null,
    [property: JsonIgnore] string? SafetyIdentifier = null);

internal sealed record ChatModelSettings
{
    public string Provider { get; init; } = "Ollama";
    public string Model { get; init; } = "gpt-6.2-sol";
    public string ReasoningEffort { get; init; } = "low";
    public int MaxOutputTokens { get; init; } = 4096;
    public bool ImageGenerationEnabled { get; init; } = true;
    public string ImageModel { get; init; } = "gpt-image-2.5-flare";
    public string ImageQuality { get; init; } = "low";
    public bool AllowImageUploads { get; init; } = true;
    public ulong[]? AllowedDiscordUserIds { get; init; }
    public ulong[] BlockedDiscordUserIds { get; init; } = [];

    public static ChatModelSettings Load(string? file = null)
    {
        file ??= Path.Combine(AppContext.BaseDirectory, "chat.local.json");
        return File.Exists(file)
            ? JsonSerializer.Deserialize<ChatModelSettings>(File.ReadAllText(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
              ?? throw new InvalidDataException("Empty chat configuration.")
            : new();
    }

    public void Validate()
    {
        if (BlockedDiscordUserIds is null || BlockedDiscordUserIds.Contains(0UL) || AllowedDiscordUserIds?.Contains(0UL) == true)
            throw new InvalidDataException("Discord access lists must contain valid numeric user IDs.");
        if (!Provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) &&
            !Provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Chat Provider must be OpenAI or Ollama.");
        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 100 || Model.Any(char.IsWhiteSpace))
            throw new InvalidDataException("Set a valid OpenAI model ID.");
        if (ReasoningEffort is not ("low" or "medium" or "high") || MaxOutputTokens is < 1024 or > 8192)
            throw new InvalidDataException("ReasoningEffort must be low, medium or high; MaxOutputTokens must be 1024-8192.");
        if (string.IsNullOrWhiteSpace(ImageModel) || ImageModel.Length > 100 || ImageModel.Any(char.IsWhiteSpace) ||
            ImageQuality is not ("low" or "medium" or "high"))
            throw new InvalidDataException("Set a valid ImageModel and ImageQuality (low, medium or high).");
    }

    public IChatClient CreateClient()
    {
        Validate();
        return Provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase)
            ? new OpenAIChatClient(this) : new OllamaChatClient();
    }
}
