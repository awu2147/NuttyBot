using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace NuttyBot;

internal enum SafetyDecision { BlockInput, BlockOutput, Support }

internal sealed class ChatSafetyException(SafetyDecision decision, string reason)
    : Exception($"OpenAI safety check: {decision} ({reason}).")
{
    public SafetyDecision Decision { get; } = decision;
    public string UserMessage => Decision switch
    {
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
        string stage = isOutput ? "reply" : image is null ? "prompt" : "attachment";
        string? httpError = null;
        void Warn(string reason)
        {
            ct.ThrowIfCancellationRequested();
            Console.WriteLine($"Warning: OpenAI moderation unavailable ({reason}). Continuing without a complete {stage} check.");
        }

        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
                httpError = $"HTTP {(int)response.StatusCode}";
            using var body = await ReadBoundedBodyAsync(response.Content, 128 * 1024, token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
            ct.ThrowIfCancellationRequested();
            var root = json.RootElement;
            var block = isOutput ? SafetyDecision.BlockOutput : SafetyDecision.BlockInput;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
                code.GetString() is "moderation_blocked" or "content_policy_violation")
                throw new ChatSafetyException(block, "provider policy block");

            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array)
            {
                Warn(httpError ?? "missing results");
                return;
            }
            // An incomplete batch can still contain an explicit flag for another item.
            bool incomplete = results.GetArrayLength() != (context is null ? 1 : 2);
            foreach (var result in results.EnumerateArray())
            {
                if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("flagged", out var flag) ||
                    flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    incomplete = true;
                    continue;
                }
                if (!flag.GetBoolean()) continue;
                if (isOutput) throw new ChatSafetyException(SafetyDecision.BlockOutput, "moderation");
                if (result.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Object &&
                    categories.EnumerateObject().Any(p => p.Name.StartsWith("self-harm", StringComparison.Ordinal) &&
                        p.Value.ValueKind == JsonValueKind.True))
                    throw new ChatSafetyException(SafetyDecision.Support, "moderation");
                throw new ChatSafetyException(SafetyDecision.BlockInput, "moderation");
            }
            if (incomplete || httpError is not null) Warn(httpError ?? "incomplete results");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or TimeoutException)
        {
            // Never include response bodies, key fragments, prompts or image data in diagnostics.
            Warn(httpError ?? ex.GetType().Name);
        }
    }
}
