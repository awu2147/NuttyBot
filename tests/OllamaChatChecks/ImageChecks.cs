using NuttyBot;
using System.Net;
using System.Text;
using System.Text.Json;

internal static class ImageChecks
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aN1cAAAAASUVORK5CYII=";
    private static readonly ChatImageInput Reference = new("image/png", Convert.FromBase64String(Png));

    public static Task RoutingAsync()
    {
        foreach (string prompt in new[] { "draw a cat", "Could you draw me a casino cat?", "please sketch a robot", "generate an image of a forest", "make me a picture of a house", "create a funny meme about Monday", "can you paint a portrait of a cat?" })
            Require(ImageGenerationRequest.IsRequested([new("user", prompt)]), $"Image request: {prompt}");
        foreach (string prompt in new[] { "hey", "give me a Bible verse", "write a poem about a picture", "what is your favourite colour?", "can you generate images?", "how do I draw a cat?", "don't draw a cat", "tell me about image generation", "make it shorter" })
            Require(!ImageGenerationRequest.IsRequested([new("user", prompt)]), $"No generation: {prompt}");
        Require(ImageGenerationRequest.IsRequested([new("user", "make the cat wear a hat", InputImages: [Reference])]), "Attached-reference edit");
        foreach (string prompt in new[]
        {
            "recreate this scene but make it even more epic", "enhance this image", "improve this picture",
            "please upscale this", "could you sharpen this image?", "retouch this photo", "restore this picture",
            "re-create this scene", "I would like you to enhance this", "enhance", "upscale!"
        })
        {
            Require(ImageGenerationRequest.IsRequested([new("user", prompt, InputImages: [Reference])]), $"Reference enhancement: {prompt}");
            Require(!ImageGenerationRequest.IsRequested([new("user", prompt)]), "An enhancement needs a currently attached reference");
        }
        foreach (string prompt in new[] { "how do I enhance this image?", "what would improve this picture?", "don't enhance this image", "describe this scene", "write a prompt for this image" })
            Require(!ImageGenerationRequest.IsRequested([new("user", prompt, InputImages: [Reference])]), "Visual discussion and prompt writing remain text-only");
        Require(!ImageGenerationRequest.IsRequested([new("user", "what is in this image?", InputImages: [Reference])]), "Vision analysis does not generate");
        Require(!ImageGenerationRequest.IsRequested([new("user", "draw a cat"), new("assistant", "Done"), new("user", "thanks")]), "Only latest request matters");
        return Task.CompletedTask;
    }

    public static async Task GenerationAsync()
    {
        int calls = 0;
        using var http = Http(async (request, ct) =>
        {
            calls++;
            Require(request.RequestUri!.AbsolutePath == "/v1/responses" && request.Headers.Authorization?.Parameter == "test-key", "Responses API with authorization header");
            string raw = await request.Content!.ReadAsStringAsync(ct);
            Require(!raw.Contains("test-key"), "No key in image payload");
            using var json = JsonDocument.Parse(raw);
            var body = json.RootElement;
            var tool = body.GetProperty("tools");
            Require(tool.GetArrayLength() == 1 && tool[0].GetProperty("type").GetString() == "image_generation", "Only image tool offered");
            Require(tool[0].GetProperty("model").GetString() == "gpt-image-2.5-flare" && tool[0].GetProperty("quality").GetString() == "low", "Explicit image model and quality");
            Require(tool[0].GetProperty("size").GetString() == "1024x1024" && tool[0].GetProperty("output_format").GetString() == "png" && tool[0].GetProperty("action").GetString() == "generate", "Predictable PNG size and generation action");
            Require(body.GetProperty("max_tool_calls").GetInt32() == 1 && !body.GetProperty("store").GetBoolean(), "One paid tool call, no server-side response storage");
            Require(body.GetProperty("safety_identifier").GetString() == "hashed-user", "Pseudonymous safety identifier");
            return Response(new { type = "image_generation_call", status = "completed", result = Png });
        });
        using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
        var turn = await new ConversationChat(model).ReplyAsync([new("user", "draw a cat")], CancellationToken.None, "hashed-user");
        Require(turn.GeneratedImage!.Data.SequenceEqual(Reference.Data) && turn.Text == "Here you go." && calls == 1, "Image-only response delivered with caption");
        Require(!turn.ContainsBibleVerse && !turn.HistoryText.Contains(Png), "No accidental sermon or image data in history");
        using var offlineHttp = Http((_, _) => throw new Exception("Disabled image generation must not make a model request"));
        using var local = new OllamaChatClient(offlineHttp);
        var unavailable = await new ConversationChat(local).ReplyAsync([new("user", "draw a cat")], CancellationToken.None);
        Require(unavailable.GeneratedImage is null && unavailable.Text.Contains("disabled"), "Local provider gives a clear unsupported reply");
        using var disabled = new OpenAIChatClient(new() { Provider = "OpenAI", ImageGenerationEnabled = false }, offlineHttp, () => "test-key");
        var off = await new ConversationChat(disabled).ReplyAsync([new("user", "draw a cat")], CancellationToken.None);
        Require(off.GeneratedImage is null && calls == 1, "Disabled feature spends no credits");
        using var refusalHttp = Http((_, _) => Task.FromResult(Response(new { type = "message", content = new[] { new { type = "refusal", refusal = "I can't help with that image." } } })));
        using var refusal = new OpenAIChatClient(new() { Provider = "OpenAI" }, refusalHttp, () => "test-key");
        var declined = await new ConversationChat(refusal).ReplyAsync([new("user", "draw a cat")], CancellationToken.None);
        Require(declined.GeneratedImage is null && declined.Text == "I can't help with that image.", "Refusals do not invent image success");
    }

    public static async Task InputAsync()
    {
        int calls = 0;
        string[] prompts = ["is this a cat?", "make the cat wear a hat", "recreate this scene but make it even more epic", "enhance this image", "upscale this", "sharpen this picture"];
        using var http = Http(async (request, ct) =>
        {
            calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = json.RootElement;
            var current = body.GetProperty("input").EnumerateArray().Last();
            var parts = current.GetProperty("content");
            Require(parts[0].GetProperty("type").GetString() == "input_text" && parts[0].GetProperty("text").GetString() == prompts[calls - 1], "Image and literal user prompt share a message");
            Require(parts[1].GetProperty("type").GetString() == "input_image" && parts[1].GetProperty("image_url").GetString() == Reference.DataUrl, "Reference pixels are embedded as an image, not prompt text");
            Require(body.GetProperty("safety_identifier").GetString() == "hashed-user", "Vision safety identifier retained");
            if (calls == 1)
            {
                Require(!body.TryGetProperty("tools", out _), "Vision chat is text-only and does not offer tools");
                return Response(new { type = "message", content = new[] { new { type = "output_text", text = "A cat." } } });
            }
            Require(body.GetProperty("tools")[0].GetProperty("action").GetString() == "auto", "Image tool may edit attached reference");
            return Response(new { type = "image_generation_call", status = "completed", result = Png });
        });
        using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
        var chat = new ConversationChat(model);
        var analysis = await chat.ReplyAsync([new("user", prompts[0], InputImages: [Reference], SafetyIdentifier: "hashed-user")], CancellationToken.None);
        Require(analysis.Text == "A cat." && analysis.GeneratedImage is null, "Vision-only answer");
        foreach (string prompt in prompts.Skip(1))
        {
            var edit = await chat.ReplyAsync([new("user", prompt, InputImages: [Reference], SafetyIdentifier: "hashed-user")], CancellationToken.None);
            Require(edit.GeneratedImage is not null, "Attached-reference edits and enhancements use the image tool");
        }
        Require(calls == prompts.Length, "Each reference request makes exactly one model request");
        string serialized = JsonSerializer.Serialize(new ChatMessage("user", "hello", InputImages: [Reference]));
        Require(!serialized.Contains(Png), "Input pixels are ignored by local-provider JSON serialization");
    }

    public static async Task InvalidOutputAsync()
    {
        foreach (object[] items in new[]
        {
            new object[] { new { type = "image_generation_call", status = "completed", result = "not-base64" } },
            new object[] { new { type = "image_generation_call", status = "completed", result = Convert.ToBase64String(Encoding.UTF8.GetBytes("not a PNG")) } },
            new object[] { new { type = "image_generation_call", status = "completed", result = new string('A', ((GeneratedChatImage.MaxBytes + 2) / 3) * 4 + 4) } }
        })
        {
            using var http = Http((_, _) => Task.FromResult(Response(items)));
            using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
            await ExpectAsync<InvalidDataException>(() => model.ReplyWithImageAsync([new("user", "draw a cat")], null, CancellationToken.None));
        }
        using var incompleteHttp = Http((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new { status = "incomplete", output = new[] { new { type = "image_generation_call", status = "completed", result = Png } } })) }));
        using var incomplete = new OpenAIChatClient(new() { Provider = "OpenAI" }, incompleteHttp, () => "test-key");
        await ExpectAsync<OpenAIImageException>(() => incomplete.ReplyWithImageAsync([new("user", "draw a cat")], null, CancellationToken.None));
        foreach (object[] items in new[]
        {
            new object[] { new { type = "image_generation_call", status = "in_progress", result = Png } },
            new object[] { new { type = "image_generation_call", status = "completed", result = (string?)null } },
            new object[] { new { type = "image_generation_call", status = "completed", result = Png }, new { type = "image_generation_call", status = "completed", result = Png } },
            new object[] { new { type = "image_generation_call", status = "failed", result = (string?)null,
                error = new { code = "moderation_blocked", message = "sensitive key fragment: sk-NEVER-LOG-THIS" } } }
        })
        {
            using var http = Http((_, _) =>
            {
                var response = Response(items);
                response.Headers.Add("x-request-id", "req_test_image");
                return Task.FromResult(response);
            });
            using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
            var error = await ExpectAsync<OpenAIImageException>(() => model.ReplyWithImageAsync([new("user", "draw a cat")], null, CancellationToken.None));
            Require(error.Message.Contains("req_test_image") && !error.ToString().Contains(Png) && !error.ToString().Contains("sk-NEVER-LOG-THIS"), "Image failures preserve correlation without leaking pixels or error messages");
            if (error.ErrorCode == "moderation_blocked") Require(error.UserMessage.Contains("blocked"), "Moderation failures are distinguished from broken API replies");
        }
    }

    public static async Task AttachmentsAsync()
    {
        int calls = 0;
        using var http = Http((request, _) =>
        {
            calls++;
            Require(request.Headers.Authorization is null, "Discord download never receives the OpenAI key");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Reference.Data) });
        });
        using var client = new ImageAttachmentClient(http);
        var source = new ImageAttachmentSource("https://cdn.discordapp.com/attachments/123/456/cat.png?sig=test", "cat.png", Reference.Data.Length);
        var images = await client.ReadAsync([source], CancellationToken.None);
        Require(images.Count == 1 && images[0].MediaType == "image/png" && images[0].Data.SequenceEqual(Reference.Data), "Read only supported attachment pixels");
        foreach (var invalid in new[]
        {
            source with { Url = "http://cdn.discordapp.com/attachments/123/cat.png" },
            source with { Url = "https://example.com/cat.png" },
            source with { Url = "https://cdn.discordapp.com.evil.example/attachments/cat.png" },
            source with { Url = "https://cdn.discordapp.com/other-path/cat.png" },
            source with { Url = "https://cdn.discordapp.com:444/attachments/cat.png" },
            source with { FileName = "cat.gif" }, source with { Size = ImageAttachmentClient.MaxBytes + 1 }
        }) await ExpectAsync<ImageAttachmentException>(() => client.ReadAsync([invalid], CancellationToken.None));
        await ExpectAsync<ImageAttachmentException>(() => client.ReadAsync([source, source, source], CancellationToken.None));
        Require(calls == 1, "Invalid sources rejected before downloading anything");
        foreach (var response in new[]
        {
            new HttpResponseMessage(HttpStatusCode.Found),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("not an image")) },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[ImageAttachmentClient.MaxBytes + 1]) }
        })
        {
            using var badHttp = Http((_, _) => Task.FromResult(response));
            using var badClient = new ImageAttachmentClient(badHttp);
            await ExpectAsync<ImageAttachmentException>(() => badClient.ReadAsync([source], CancellationToken.None));
        }
        using var failedHttp = Http((_, _) => throw new HttpRequestException("network failure"));
        using var failedClient = new ImageAttachmentClient(failedHttp);
        var failed = await ExpectAsync<ImageAttachmentException>(() => failedClient.ReadAsync([source], CancellationToken.None));
        Require(failed.Message.Contains("Discord attachment"), "Download failures aren't misreported as model failures");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ExpectAsync<OperationCanceledException>(() => client.ReadAsync([source], cancelled.Token));
    }

    public static async Task FailuresAsync()
    {
        int calls = 0;
        using var http = Http((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            { Content = new StringContent("{\"error\":{\"code\":\"credit_balance_exhausted\",\"message\":\"private\"}}") });
        });
        using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
        var error = await ExpectAsync<OpenAIRequestException>(() => model.ReplyWithImageAsync([new("user", "draw a cat")], null, CancellationToken.None));
        Require(calls == 1 && error.ErrorCode == "credit_balance_exhausted" && !error.ToString().Contains("private"), "Billing failure stops without retries or unsafe diagnostics");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellationHttp = Http(async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new Exception("Cancellation should interrupt image generation");
        });
        using var cancellable = new OpenAIChatClient(new() { Provider = "OpenAI" }, cancellationHttp, () => "test-key");
        using var cancellation = new CancellationTokenSource();
        var pending = cancellable.ReplyWithImageAsync([new("user", "draw a cat")], null, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await ExpectAsync<OperationCanceledException>(() => pending);
    }

    private static HttpClient Http(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        => new(new ImageHandler(SafetyChecks.AllowModeration(send))) { BaseAddress = new Uri("https://api.openai.com/v1/") };
    private static HttpResponseMessage Response(params object[] output)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { status = "completed", output }), Encoding.UTF8, "application/json") };
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<T> ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T error) { return error; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
    private sealed class ImageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }
}
