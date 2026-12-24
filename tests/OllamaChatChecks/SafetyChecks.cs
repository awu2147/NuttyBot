using NuttyBot;
using System.Net;
using System.Text.Json;

internal static class SafetyChecks
{
    private const string Allow = """{"results":[{"flagged":false}]}""";
    private const string Block = """{"results":[{"flagged":true}]}""";
    private const string Secret = "fake-test-secret";

    // Existing transport tests count generation calls only. Safety tests use the raw handler below.
    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> AllowModeration(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => async (request, ct) =>
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith("/moderations")) return await send(request, ct);
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var input = json.RootElement.GetProperty("input");
        return Json(input.ValueKind == JsonValueKind.Array && input[0].ValueKind == JsonValueKind.String
            ? """{"results":[{"flagged":false},{"flagged":false}]}""" : Allow);
    };

    public static Task UsersAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var restricted = new OpenAIUserGuard(new() { AllowedDiscordUserIds = [1, 2], BlockedDiscordUserIds = [2], AllowImageUploads = false });
        Check(restricted.TryStart(1, now) is null && restricted.TryStart(1, now, true) is not null, "Uploads independently restricted");
        Check(restricted.TryStart(2, now) is not null && restricted.TryStart(3, now) is not null, "Block overrides allow");
        Check(new OpenAIUserGuard(new() { AllowedDiscordUserIds = [] }).TryStart(1, now) is not null, "Empty allowlist denies all");
        var guard = new OpenAIUserGuard(new());
        for (int i = 0; i < 10; i++) Check(guard.TryStart(5, now) is null, "First ten requests allowed");
        Check(guard.TryStart(5, now.AddSeconds(59))?.Contains("10 AI requests") == true, "Eleventh request blocked");
        Check(guard.TryStart(6, now.AddSeconds(59)) is null, "Independent rate limits");
        Check(guard.TryStart(5, now.AddMinutes(1)) is null, "Minute window expires");
        for (int i = 0; i < 3; i++)
        {
            Check(guard.TryStart(7, now.AddMinutes(i + 1)) is null, "Only repeated flags pause access");
            guard.RecordBlock(7, now.AddMinutes(i + 1));
        }
        Check(guard.TryStart(7, now.AddMinutes(32)) is not null && guard.TryStart(8, now.AddMinutes(32)) is null, "Only offender paused");
        Check(guard.TryStart(7, now.AddMinutes(33)) is null, "Pause expires");
        Check(OpenAIUserGuard.Identifier(1).Length == 64 && OpenAIUserGuard.Identifier(1) != OpenAIUserGuard.Identifier(2), "Distinct pseudonyms");
        return Task.CompletedTask;
    }

    public static async Task InputAsync()
    {
        int calls = 0;
        using var http = Http((path, body) =>
        {
            Check(path == "/v1/moderations", "No generation allowed");
            calls++;
            var input = body.GetProperty("input");
            if (calls == 1)
            {
                Check(input.GetString() == "test message", "Check prompt before attachments");
                return Json(Block);
            }
            Check(input[0].GetString() == "part two" && input[1].GetString() == "part one\npart two", "Check user-only context");
            return Json("""{"results":[{"flagged":false},{"flagged":true}]}""");
        });
        using var model = Model(http);
        await Stops(() => model.ReplyAsync([new("user", "CSAM")], default), SafetyDecision.BlockInput);
        Check(calls == 0 && OpenAIUserGuard.RejectLocally("CSAM_test.png"), "Local refusal makes zero HTTP requests");
        await Stops(() => model.ReplyAsync([new("user", "test message", InputImages: [new("image/png", [1])])], default), SafetyDecision.BlockInput);
        await Stops(() => model.ReplyAsync([new("system", "private"), new("user", "part one"), new("assistant", "hello"), new("user", "part two")], default), SafetyDecision.BlockInput);
        Check(calls == 2, "Flagged requests never retried");
    }

    public static async Task AuthenticationAsync()
    {
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            int calls = 0;
            using var http = Http((path, _) =>
            {
                calls++;
                Check(path == (calls == 2 ? "/v1/responses" : "/v1/moderations"), "Check each stage once");
                if (calls == 2)
                    return Json("""{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"hello"}]}]}""");
                return new HttpResponseMessage(status) { Content = new StringContent(
                    status == HttpStatusCode.Unauthorized ? Secret : """{"error":{"code":"missing_scope"}}""") };
            });
            using var model = Model(http);
            var reply = await model.ReplyAsync([new("user", "hello")], default);
            Check(reply == "hello" && calls == 3, "Continue through input and output authentication failures");
        }

        int checks = 0;
        using var mixed = Http((path, _) =>
        {
            Check(path == "/v1/moderations", "A flagged attachment must prevent generation");
            return ++checks == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Json(Block);
        });
        using var guarded = Model(mixed);
        await Stops(() => guarded.ReplyAsync([new("user", "test", InputImages: [new("image/png", [1])])], default), SafetyDecision.BlockInput);
        await Stops(() => guarded.ReplyAsync([new("user", "next turn")], default), SafetyDecision.BlockInput);
        Check(checks == 3, "One auth failure cannot disable subsequent checks");
    }

    public static async Task OutageAsync()
    {
        foreach (string bad in new[] { "forbidden", "limit", "outage", "timeout", "network", "oversize", "invalid json", "{}", """{"results":[]}""",
                     """{"results":[{}]}""", """{"results":[{"flagged":"false"}]}""" })
        {
            int calls = 0;
            using var http = Http((path, _) =>
            {
                calls++;
                Check(path == (calls == 3 ? "/v1/responses" : "/v1/moderations"), "Check prompt, attachment, generate once and check output");
                if (calls == 3)
                    return Json("""{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"hello"}]}]}""");
                return bad switch
                {
                    "forbidden" => new(HttpStatusCode.Forbidden),
                    "limit" => new(HttpStatusCode.TooManyRequests),
                    "outage" => new(HttpStatusCode.ServiceUnavailable),
                    "timeout" => throw new TaskCanceledException(Secret),
                    "network" => throw new HttpRequestException(Secret),
                    "oversize" => Json(new string('x', 128 * 1024 + 1)),
                    _ => Json(bad)
                };
            });
            using var model = Model(http);
            string reply = await model.ReplyAsync([new("user", "test", InputImages: [new("image/png", [1])])], default);
            Check(calls == 4 && reply == "hello", "Technical moderation failures still deliver the reply");
        }
    }

    public static async Task StopsAsync()
    {
        foreach (var decision in new[]
        {
            Json("""{"results":[{},{"flagged":true}]}"""),
            Json(Block),
            new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":{"code":"content_policy_violation"}}""") }
        })
        {
            using var http = Http((path, _) =>
            {
                Check(path == "/v1/moderations", "An explicit flag prevents generation even in a partial response");
                return decision;
            });
            using var model = Model(http);
            await Stops(() => model.ReplyAsync([new("user", "first"), new("user", "second")], default), SafetyDecision.BlockInput);
        }
        using var shutdown = new CancellationTokenSource();
        using var cancelling = Http((path, _) =>
        {
            Check(path == "/v1/moderations", "No generation after shutdown");
            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        });
        using var cancelledModel = Model(cancelling);
        try { await cancelledModel.ReplyAsync([new("user", "test")], shutdown.Token); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return; }
        throw new Exception("Shutdown was ignored.");
    }

    public static Task GuildsAsync()
    {
        Check(OpenAIAllowedGuilds.Contains(472949270857777152), "Nutty");
        Check(OpenAIAllowedGuilds.Contains(901550346785128458), "xo");
        Check(OpenAIAllowedGuilds.Contains(150436633748045824), "reign_of_prophecy");
        Check(OpenAIAllowedGuilds.Contains(994744535315906591), "jwdh");
        Check(OpenAIAllowedGuilds.Contains(215870536410988544), "dan");
        Check(!OpenAIAllowedGuilds.Contains(0) && !OpenAIAllowedGuilds.Contains(472949270857777153), "Unknown guilds denied");
        return Task.CompletedTask;
    }

    public static async Task ImagesAsync()
    {
        ChatImageInput[] images = [new("image/png", [1]), new("image/webp", [2])];
        const string png = "iVBORw0KGgo=";
        foreach (bool denyUpload in new[] { true, false })
        {
            int calls = 0;
            using var http = Http((path, body) =>
            {
                calls++;
                Check(path == (calls == 4 ? "/v1/responses" : "/v1/moderations"), "Image safety ordering");
                var input = body.GetProperty("input");
                if (calls == 1) return Json(Allow);
                if (calls is 2 or 3)
                {
                    Check(input.GetArrayLength() == 2 && input[0].GetProperty("text").GetString() == "edit these" &&
                        input[1].GetProperty("image_url").GetProperty("url").GetString() == images[calls - 2].DataUrl, "References checked separately");
                    return Json(denyUpload && calls == 3 ? Block : Allow);
                }
                if (calls == 4)
                    return Json("""{"status":"completed","output":[{"type":"image_generation_call","status":"completed","result":"iVBORw0KGgo="}]}""");
                Check(input[0].GetProperty("image_url").GetProperty("url").GetString() == "data:image/png;base64," + png, "Output pixels checked");
                return Json(Block);
            });
            using var model = Model(http);
            await Stops(() => model.ReplyWithImageAsync([new("user", "edit these", InputImages: images)], "pseudonym", default),
                denyUpload ? SafetyDecision.BlockInput : SafetyDecision.BlockOutput);
            Check(calls == (denyUpload ? 3 : 5), "Image block stops processing");
        }
    }

    public static async Task RepliesAsync()
    {
        int calls = 0;
        using var http = Http((path, body) =>
        {
            calls++;
            if (path == "/v1/responses")
            {
                Check(calls is 2 or 5 && body.GetProperty("safety_identifier").GetString() == "pseudonym", "Correction keeps identifier");
                string reply = calls == 2 ? "John 3:16 NIV" : "test output";
                return Json(JsonSerializer.Serialize(new { status = "completed", output = new[] {
                    new { type = "message", content = new[] { new { type = "output_text", text = reply } } } } }));
            }
            Check(calls is 1 or 3 or 4 or 6, "Each generation screened before and after");
            return Json(calls == 6 ? Block : Allow);
        });
        using var model = Model(http);
        await Stops(() => new ConversationChat(model).ReplyAsync([new("user", "give me a bible verse", SafetyIdentifier: "pseudonym")], default),
            SafetyDecision.BlockOutput);
        Check(calls == 6, "Flagged output cannot reach history or media");
    }

    private static OpenAIChatClient Model(HttpClient http) => new(new() { Provider = "OpenAI" }, http, () => Secret);
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static HttpClient Http(Func<string, JsonElement, HttpResponseMessage> reply) =>
        new(new StubHandler(async (request, ct) =>
        {
            string raw = await request.Content!.ReadAsStringAsync(ct);
            Check(request.Headers.Authorization?.Parameter == Secret && !raw.Contains(Secret), "Secret only in header");
            using var json = JsonDocument.Parse(raw);
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/moderations")
                Check(json.RootElement.GetProperty("model").GetString() == "omni-moderation-latest", "Multimodal moderation model");
            return reply(path, json.RootElement);
        })) { BaseAddress = new Uri("https://api.openai.com/v1/") };

    private static async Task Stops(Func<Task> action, SafetyDecision expected)
    {
        try { await action(); }
        catch (ChatSafetyException ex)
        {
            Check(ex.Decision == expected && !ex.ToString().Contains(Secret), "Safe block reason");
            return;
        }
        throw new Exception("Expected safety block.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
