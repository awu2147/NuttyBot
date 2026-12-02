using Discord;
using Discord.WebSocket;

namespace NuttyBot;

internal sealed class ImageGenerationFeature : IAsyncDisposable
{
    private ComfyImageGenerator? _generator;
    private ImageGenerationSettings? _settings;
    private HttpClient? _http;

    public async Task<string?> ReplyAsync(SocketMessage message, string subject,
        OllamaChatClient ollama, CancellationToken ct)
    {
        IUserMessage? progress = null;
        try
        {
            var settings = ImageGenerationSettings.Load();
            if (!settings.Enabled)
            {
                await DisposeAsync();
                await ReplyTextAsync(message, "Image generation isn't set up on this PC yet.", ct);
                return null;
            }
            settings.Validate();
            if (_settings != settings)
            {
                await DisposeAsync();
                _settings = settings;
                var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
                _http = new HttpClient(handler) { BaseAddress = settings.Endpoint, Timeout = TimeSpan.FromSeconds(30) };
                _generator = new ComfyImageGenerator(settings, _http, () => new ComfyImageRuntime(settings));
            }
            // MentionChat holds the same gate for chat and image generation.
            // Free Qwen's VRAM before starting the dedicated image runtime.
            await ollama.UnloadAsync(ct);
            progress = await ReplyTextAsync(message, "Drawing that—this may take a few minutes.", ct);
            var image = await _generator!.GenerateAsync(subject, ct);
            // Generation arms the idle timer before the Discord upload, so
            // upload failure cannot leave a warm runtime running indefinitely.
            using var png = new MemoryStream(image.Png, writable: false);
            await message.Channel.SendFileAsync(png, $"nuttybot-{image.Seed}.png",
                allowedMentions: AllowedMentions.None,
                messageReference: new MessageReference(message.Id, failIfNotExists: false),
                options: new RequestOptions { CancelToken = ct });
            return $"[Generated an image from the prompt: {subject}. I cannot inspect that image in this text conversation.]";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            Console.WriteLine($"Image generation failed: {ex.GetType().Name}: {ex.Message}");
            string text = ex is OperationCanceledException or TimeoutException
                ? "That image took too long. The image runtime has been stopped; try a simpler prompt."
                : ex is FileNotFoundException or InvalidDataException
                    ? "My image setup needs checking. Check ComfyUI, the model files and image-generation.local.json on the bot's PC."
                    : "I couldn't finish that image. Check the bot's image-generation log, then try again.";
            await ReplyTextAsync(message, text, ct);
            return null;
        }
        finally
        {
            if (progress is not null)
            {
                try { await progress.DeleteAsync(new RequestOptions { CancelToken = ct }); }
                catch (Exception ex) { Console.WriteLine($"Could not remove image progress message: {ex.Message}"); }
            }
        }
    }

    public Task PrepareForChatAsync(CancellationToken ct)
        => _generator?.ReleaseGpuForChatAsync(ct) ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_generator is not null) await _generator.DisposeAsync();
        _generator = null;
        _settings = null;
        _http?.Dispose();
        _http = null;
    }

    private static async Task<IUserMessage> ReplyTextAsync(SocketMessage message, string text, CancellationToken ct)
        => await message.Channel.SendMessageAsync(text, allowedMentions: AllowedMentions.None,
            messageReference: new MessageReference(message.Id, failIfNotExists: false),
            options: new RequestOptions { CancelToken = ct });
}
