using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NuttyBot;

internal sealed class OllamaChatClient : IChatClient
{
    internal const string Model = "qwen3:8b";
    public string ProviderName => "Ollama";
    public string ModelName => Model;
    public bool IsLocal => true;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public OllamaChatClient(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:11434/"),
            Timeout = TimeSpan.FromMinutes(2)
        };
    }

    public async Task<string> ReplyAsync(
        IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken, ChatReplyStyle? style = null)
    {
        style ??= ChatReplyStyle.Conversation;
        using var response = await _http.PostAsJsonAsync("api/chat", new
        {
            model = Model,
            messages,
            stream = false,
            think = false,
            // Set this on EVERY request, so Ollama releases the model even if
            // the bot exits before it can send a separate unload request.
            keep_alive = 0,
            options = new { num_ctx = 4096, num_predict = style.MaxOutputTokens, temperature = style.Temperature }
        }, JsonOptions, cancellationToken);

        await EnsureSuccessAsync(response, "chat", cancellationToken);
        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        if (!json.RootElement.TryGetProperty("message", out var messageElement) ||
            messageElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Ollama returned an invalid message.");

        string text = "";
        if (messageElement.TryGetProperty("content", out var content) && content.ValueKind != JsonValueKind.Null)
        {
            if (content.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("Ollama returned an invalid reply.");
            text = content.GetString()!.Trim();
        }
        if (messageElement.TryGetProperty("tool_calls", out var toolCalls) &&
            toolCalls.ValueKind == JsonValueKind.Array && toolCalls.GetArrayLength() > 0)
            throw new InvalidOperationException("Ollama returned an unsupported function call.");
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Ollama returned an empty reply.");
        return text;
    }

    public async Task UnloadAsync(CancellationToken cancellationToken)
    {
        // An empty generate request with keep_alive=0 unloads an existing model.
        // It does not load the model if it is already unloaded.
        using var response = await _http.PostAsJsonAsync("api/generate", new
        {
            model = Model,
            stream = false,
            keep_alive = 0
        }, cancellationToken);
        await EnsureSuccessAsync(response, "unload", cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string detail = "";
        // Preserve Ollama's own error (for example failed allocation or model
        // loading), rather than losing it behind a generic HTTP status message.
        // Only the bounded 'error' field is logged, never the request/history.
        string body = await response.Content.ReadAsStringAsync(ct);
        if (body.Length is > 0 and <= 16384)
        {
            try
            {
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                {
                    detail = error.GetString()!.Replace('\r', ' ').Replace('\n', ' ');
                    if (detail.Length > 500) detail = detail[..500];
                }
            }
            catch (JsonException) { }
        }
        throw new HttpRequestException($"Ollama {operation} failed (HTTP {(int)response.StatusCode})" +
            (detail.Length > 0 ? $": {detail}" : "."), null, response.StatusCode);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }
}
