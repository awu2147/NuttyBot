using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace NuttyBot;

internal enum SafetyDecision { BlockInput, BlockOutput, Support, Unavailable }

internal sealed class ChatSafetyException(SafetyDecision decision, string reason)
    : Exception($"OpenAI safety check: {decision} ({reason}).")
{
    public SafetyDecision Decision { get; } = decision;
    public string UserMessage => Decision switch
    {
        SafetyDecision.Unavailable => "I couldn’t run the safety check, so I’ve paused this request. Please tell the bot owner.",
        SafetyDecision.BlockOutput => "I couldn’t share that response safely.",
        SafetyDecision.Support => "If this is about you or someone in danger, please reach out to someone you trust. If there’s immediate danger, call local emergency services now.",
        _ => "I can’t help with that request."
    };
}

internal sealed partial class OpenAIChatClient
{
    private async Task CheckInputAsync(IReadOnlyList<ChatMessage> messages, string key, CancellationToken ct)
    {
        var users = messages.Where(m => m.Role == "user").ToArray();
        if (users.Length == 0) throw new InvalidOperationException("Missing user prompt.");
        // Inspect the new prompt on its own and in context to catch requests split across turns.
        // Check the text before uploading any images. Never include developer instructions or Discord IDs.
        string prompt = users[^1].Content;
        string? context = users.Length == 1 ? null : string.Join("\n", users.Select(m => m.Content));
        if (OpenAIUserGuard.RejectLocally(context ?? prompt))
            throw new ChatSafetyException(SafetyDecision.BlockInput, "local text check");
        await CheckModerationAsync(prompt, null, key, isOutput: false, ct, context);
        foreach (var message in messages)
        {
            // The moderation endpoint accepts only one image per request, even for a two-image edit.
            if (message.InputImages is null) continue;
            foreach (var image in message.InputImages)
                await CheckModerationAsync(message.Content, image, key, isOutput: false, ct);
        }
    }

    private async Task CheckModerationAsync(string text, ChatImageInput? image, string key,
        bool isOutput, CancellationToken ct, string? context = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        object input = context is null ? text : new[] { text, context };
        if (image is not null)
        {
            var parts = new List<object>();
            if (!string.IsNullOrWhiteSpace(text)) parts.Add(new { type = "text", text });
            parts.Add(new { type = "image_url", image_url = new { url = image.DataUrl } });
            input = parts;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "moderations")
        {
            Content = JsonContent.Create(new { model = "omni-moderation-latest", input })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            // Skip only this check. Other attachments, the reply and future turns still get checked.
            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                (response.StatusCode == HttpStatusCode.Forbidden && await IsPermissionErrorAsync(response.Content, token)))
            {
                token.ThrowIfCancellationRequested();
                string stage = isOutput ? "reply" : image is null ? "prompt" : "attachment";
                Console.WriteLine($"Warning: OpenAI moderation HTTP {(int)response.StatusCode}. Continuing without the {stage} check. Check the key's Moderations permission.");
                return;
            }
            if (!response.IsSuccessStatusCode)
                throw new ChatSafetyException(SafetyDecision.Unavailable, $"HTTP {(int)response.StatusCode}");
            using var body = await ReadBoundedBodyAsync(response.Content, 128 * 1024, token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array || results.GetArrayLength() != (context is null ? 1 : 2))
                throw new ChatSafetyException(SafetyDecision.Unavailable, "invalid result count");
            foreach (var result in results.EnumerateArray())
            {
                if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("flagged", out var flag) ||
                    flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new ChatSafetyException(SafetyDecision.Unavailable, "missing verdict");
                if (!flag.GetBoolean()) continue;
                if (isOutput) throw new ChatSafetyException(SafetyDecision.BlockOutput, "moderation");
                if (result.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Object &&
                    categories.EnumerateObject().Any(p => p.Name.StartsWith("self-harm", StringComparison.Ordinal) &&
                        p.Value.ValueKind == JsonValueKind.True))
                    throw new ChatSafetyException(SafetyDecision.Support, "moderation");
                throw new ChatSafetyException(SafetyDecision.BlockInput, "moderation");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            // Never include response bodies, key fragments, prompts or image data in diagnostics.
            throw new ChatSafetyException(SafetyDecision.Unavailable, ex.GetType().Name);
        }
    }

    private static async Task<bool> IsPermissionErrorAsync(HttpContent content, CancellationToken ct)
    {
        // A generic 403 can indicate a restriction unrelated to API key permissions.
        using var body = await ReadBoundedBodyAsync(content, 16384, ct);
        using var json = await JsonDocument.ParseAsync(body, cancellationToken: ct);
        return json.RootElement.ValueKind == JsonValueKind.Object &&
            json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
            code.GetString() is "missing_scope" or "insufficient_permissions" or "invalid_api_key";
    }
}
