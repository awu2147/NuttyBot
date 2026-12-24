using NuttyBot;
using System.Net;
using System.Text;
using System.Text.Json;

var checks = new (string Name, Func<Task> Run)[]
{
    ("Lazy loading, conversation payload and automatic unload", CheckChatAsync),
    ("Shutdown sends an empty unload request", CheckUnloadAsync),
    ("Shutdown unload still works after cancelling a reply", CheckCancellationAsync),
    ("Missing model preserves the HTTP status", CheckMissingModelAsync),
    ("Model server failures preserve bounded diagnostics and the HTTP status", CheckServerDiagnosticsAsync),
    ("A model timeout remains distinguishable from an HTTP or connection failure", CheckModelTimeoutAsync),
    ("Empty or malformed replies are rejected", CheckEmptyRepliesAsync),
    ("Normal chat uses one text-only model request", CheckNormalChatAsync),
    ("Former shop questions are ordinary text-only chat for both providers", CheckRemovedShopAsync),
    ("Unsolicited function calls are rejected without executing anything", CheckUnsupportedCallsAsync),
    ("Writing requests and revisions get creative mode without changing casual chat", CheckCreativeStylesAsync),
    ("Creative generation gets structure instructions and room for complete lyrics", CheckCreativeGenerationAsync),
    ("Long poems split into Discord messages without losing text", CheckCreativeSplittingAsync),
    ("Writing history stays within its budget and preserves both ends", CheckCreativeHistoryAsync),
    ("Direct and indirect Bible replies attach delivery metadata without leaking it", CheckBibleChatAsync),
    ("Bible quotation fallback detects verses without flagging ordinary discussion", CheckBibleDetectionAsync),
    ("Bible instructions preserve the original conversation", CheckBibleInstructionsAsync),
    ("Sermons ask Qwen for varying books and preserve the model's verse", CheckSermonsAsync),
    ("Sermons reject missing verses and incorrect book references", CheckSermonFailuresAsync),
    ("Slash sermons quote the verse exactly once without quoting the reference", CheckSermonQuotesAsync),
    ("Bible verse requests use scripture instructions instead of original poetry", CheckScriptureStyleAsync),
    ("The reported reference-only Bible reply is completed before media delivery", CheckMissingVerseRecoveryAsync),
    ("Repeated reference-only replies stop after one retry without triggering media", CheckMissingVerseFailureAsync),
    ("Requests for just Bible references remain reference-only without generating media", CheckReferenceOnlyRequestsAsync),
    ("OpenAI preserves conversation instructions, bounds output and keeps the key out of JSON", CheckOpenAITextAsync),
    ("OpenAI billing and authentication failures stop without retries or leaking secrets", CheckOpenAIErrorsAsync),
    ("Incomplete or empty OpenAI responses are rejected rather than posted", CheckOpenAIInvalidAsync),
    ("OpenAI Bible chat and slash sermons preserve full verse text and media delivery", CheckOpenAIScriptureAsync),
    ("Chat provider configuration selects explicitly without loading a local model", CheckChatProviderAsync),
    ("Discord access, rate limits and pauses are local and per user", SafetyChecks.UsersAsync),
    ("Local stops, flagged prompts and unsafe context never reach generation", SafetyChecks.InputAsync),
    ("Authentication failures skip only the affected moderation check", SafetyChecks.AuthenticationAsync),
    ("Moderation outages and malformed decisions allow generation and delivery", SafetyChecks.OutageAsync),
    ("Partial moderation results, explicit policy blocks and shutdown still stop requests", SafetyChecks.StopsAsync),
    ("OpenAI access is restricted to the selected Discord servers", SafetyChecks.GuildsAsync),
    ("Both attachments and generated images are checked before delivery", SafetyChecks.ImagesAsync),
    ("Safety checks cover text, Bible corrections and per-user identifiers", SafetyChecks.RepliesAsync),
    ("Image requests are explicit and do not inherit generation from older turns", ImageChecks.RoutingAsync),
    ("Image generation uses one bounded OpenAI image tool and keeps pixels out of history", ImageChecks.GenerationAsync),
    ("Attached images reach OpenAI vision and editing with the user prompt", ImageChecks.InputAsync),
    ("Malformed, incomplete and oversized generated images cannot be delivered", ImageChecks.InvalidOutputAsync),
    ("Discord image downloads validate source, format, count and byte limits", ImageChecks.AttachmentsAsync),
    ("Image billing failures and cancellation stop without a retry", ImageChecks.FailuresAsync)
};

foreach (var (name, run) in checks)
{
    await run();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"All {checks.Length} checks passed. No Discord or model API connection was used.");

if (args.Contains("--live-openai"))
{
    // Explicit opt-in: this small real API request can use API credits.
    var settings = ChatModelSettings.Load(Path.GetFullPath("NuttyBot/chat.local.json"));
    using var http = new HttpClient { BaseAddress = new Uri("https://api.openai.com/v1/"), Timeout = TimeSpan.FromSeconds(30) };
    using var live = new OpenAIChatClient(settings with { MaxOutputTokens = 1024 }, http,
        () => Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY", EnvironmentVariableTarget.User));
    string reply = await live.ReplyAsync([new("system", "Reply with just OK."), new("user", "Connection test. Reply OK.")], CancellationToken.None);
    Require(!string.IsNullOrWhiteSpace(reply), "Live OpenAI text response");
    Console.WriteLine($"PASS: Connected to {live.ModelName} through the Responses API. No Discord message was sent.");
}

if (args.Contains("--live-openai-image"))
{
    // Explicit opt-in: exactly one image request, using real API credits.
    var settings = ChatModelSettings.Load(Path.GetFullPath("NuttyBot/chat.local.json"));
    using var http = new HttpClient { BaseAddress = new Uri("https://api.openai.com/v1/"), Timeout = TimeSpan.FromMinutes(5) };
    using var live = new OpenAIChatClient(settings, http,
        () => Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY", EnvironmentVariableTarget.User));
    var result = await live.ReplyWithImageAsync([new("user", "Draw a simple orange cat silhouette on a plain white background. Return one image.")],
        "nuttybot-integration-check", CancellationToken.None);
    Require(result.GeneratedImage is { Data.Length: > 8 }, "Live image tool returned PNG bytes");
    Console.WriteLine($"PASS: OpenAI image tool returned a PNG ({result.GeneratedImage!.Data.Length:N0} bytes). No Discord message was sent.");
}

if (args.Contains("--live-openai-edit"))
{
    // Explicit opt-in: one real edit of the bot's existing Casino Cat asset.
    var settings = ChatModelSettings.Load(Path.GetFullPath("NuttyBot/chat.local.json"));
    using var http = new HttpClient { BaseAddress = new Uri("https://api.openai.com/v1/"), Timeout = TimeSpan.FromMinutes(5) };
    using var live = new OpenAIChatClient(settings, http,
        () => Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY", EnvironmentVariableTarget.User));
    byte[] reference = await File.ReadAllBytesAsync("NuttyBot/Assets/Summons/472949270857777152/1.png");
    var result = await live.ReplyWithImageAsync([new("user", "Put a wizard hat on this cat. Keep the rest of the picture unchanged. Return one image.",
        InputImages: [new ChatImageInput("image/png", reference)])], "nuttybot-integration-check", CancellationToken.None);
    Require(result.GeneratedImage is { Data.Length: > 8 }, "Live edit tool returned PNG bytes");
    Console.WriteLine($"PASS: OpenAI edited a reference image and returned a PNG ({result.GeneratedImage!.Data.Length:N0} bytes). No Discord message was sent.");
}

static async Task CheckChatAsync()
{
    int calls = 0;
    using var http = CreateHttp(async (request, ct) =>
    {
        calls++;
        Require(request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/chat", "Chat endpoint");
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("model").GetString() == "qwen3:8b", "Local model");
        Require(body.GetProperty("keep_alive").GetInt32() == 0, "Unload after every request");
        Require(!body.GetProperty("stream").GetBoolean(), "Single JSON response");
        Require(!body.GetProperty("think").GetBoolean(), "Thinking disabled for chat latency");
        Require(body.GetProperty("options").GetProperty("num_ctx").GetInt32() == 4096, "Bounded context");
        Require(body.GetProperty("options").GetProperty("num_predict").GetInt32() == 256, "Bounded output");
        var messages = body.GetProperty("messages");
        Require(messages.GetArrayLength() == 3, "Conversation history sent");
        Require(messages[0].GetProperty("role").GetString() == "system", "System instructions");
        Require(messages[1].GetProperty("role").GetString() == "assistant", "Previous reply role");
        Require(messages[2].GetProperty("content").GetString() == "Hello!", "Current message");
        return JsonResponse("""{"message":{"role":"assistant","content":"  Hi there!  "},"done":true}""");
    });
    using var client = new OllamaChatClient(http);
    Require(calls == 0, "Constructing the client must not load a model");
    string result = await client.ReplyAsync(
        [new("system", "Be friendly."), new("assistant", "Welcome."), new("user", "Hello!")], CancellationToken.None);
    Require(result == "Hi there!" && calls == 1, "Parsed reply");
}

static async Task CheckUnloadAsync()
{
    using var http = CreateHttp(async (request, ct) =>
    {
        Require(request.RequestUri!.AbsolutePath == "/api/generate", "Unload endpoint");
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("model").GetString() == "qwen3:8b", "Only unload the configured model");
        Require(body.GetProperty("keep_alive").GetInt32() == 0, "Unload immediately");
        Require(!body.TryGetProperty("prompt", out _) && !body.TryGetProperty("messages", out _), "No generation during unload");
        return JsonResponse("""{"done":true,"done_reason":"unload"}""");
    });
    using var client = new OllamaChatClient(http);
    await client.UnloadAsync(CancellationToken.None);
}

static async Task CheckCancellationAsync()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool unloaded = false;
    using var http = CreateHttp(async (request, ct) =>
    {
        if (request.RequestUri!.AbsolutePath == "/api/chat")
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
        ct.ThrowIfCancellationRequested();
        unloaded = true;
        return JsonResponse("""{"done":true}""");
    });
    using var client = new OllamaChatClient(http);
    using var cancellation = new CancellationTokenSource();
    var reply = client.ReplyAsync([new("user", "Hello")], cancellation.Token);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await cancellation.CancelAsync();
    await ExpectAsync<OperationCanceledException>(() => reply);
    await client.UnloadAsync(CancellationToken.None);
    Require(unloaded, "Fresh cancellation token permits shutdown cleanup");
}

static async Task CheckMissingModelAsync()
{
    using var http = CreateHttp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
    using var client = new OllamaChatClient(http);
    var error = await ExpectAsync<HttpRequestException>(() => client.ReplyAsync([new("user", "Hello")], CancellationToken.None));
    Require(error.StatusCode == HttpStatusCode.NotFound, "Missing model can be explained to the user");
}

static async Task CheckServerDiagnosticsAsync()
{
    foreach (string body in new[]
    {
        """{"error":"unable to allocate CUDA buffer"}""",
        "not JSON", "[]", "{}",
        JsonSerializer.Serialize(new { error = new string('x', 2000) })
    })
    {
        using var http = CreateHttp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent(body)
        }));
        using var client = new OllamaChatClient(http);
        var error = await ExpectAsync<HttpRequestException>(() => client.ReplyAsync([new("user", "Hello")], CancellationToken.None));
        Require(error.StatusCode == HttpStatusCode.InternalServerError, "Server HTTP status retained");
        Require(error.Message.Length < 600 && error.Message.Contains("Ollama chat failed"), "Bounded model failure diagnostics");
        if (body.Contains("CUDA")) Require(error.Message.Contains("unable to allocate CUDA buffer"), "Real model error retained");
        if (body == "not JSON") Require(!error.Message.Contains(body), "Do not echo arbitrary response bodies");
    }
}

static async Task CheckModelTimeoutAsync()
{
    using var http = CreateHttp((_, _) => throw new TaskCanceledException("The configured HttpClient.Timeout of 120 seconds elapsed."));
    using var client = new OllamaChatClient(http);
    await ExpectAsync<OperationCanceledException>(() => client.ReplyAsync([new("user", "Hello")], CancellationToken.None));
}

static async Task CheckEmptyRepliesAsync()
{
    foreach (string body in new[] { "{}", """{"message":{"content":"  "}}""", """{"message":{"content":123}}""" })
    {
        using var http = CreateHttp((_, _) => Task.FromResult(JsonResponse(body)));
        using var client = new OllamaChatClient(http);
        await ExpectAsync<InvalidOperationException>(() => client.ReplyAsync([new("user", "Hello")], CancellationToken.None));
    }
}

static async Task CheckNormalChatAsync()
{
    using var modelHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("""{"message":{"content":"alright?"}}""")));
    using var ollama = new OllamaChatClient(modelHttp);
    var turn = await new ConversationChat(ollama).ReplyAsync([new("user", "hey")], CancellationToken.None);
    Require(turn.Text == "alright?", "Normal chat unchanged");
}

static async Task CheckRemovedShopAsync()
{
    const string prompt = "what's in the Fortnite shop right now?";
    foreach (bool cloud in new[] { false, true })
    {
        int calls = 0;
        using var http = CreateHttp(async (request, ct) =>
        {
            calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = json.RootElement;
            Require(!body.TryGetProperty("tools", out _) && !body.TryGetProperty("include", out _) &&
                !body.TryGetProperty("parallel_tool_calls", out _), "Normal requests offer no lookup tools or tool continuation settings");
            var messages = body.GetProperty(cloud ? "input" : "messages");
            Require(messages[messages.GetArrayLength() - 1].GetProperty("content").GetString() == prompt, "Current user question is preserved");
            return cloud ? OpenAIResponse("I can't look up the live shop.") : JsonResponse("""{"message":{"content":"I can't look up the live shop."}}""");
        });
        using IChatClient model = cloud ? new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key") : new OllamaChatClient(http);
        var turn = await new ConversationChat(model).ReplyAsync([new("user", prompt)], CancellationToken.None);
        Require(calls == 1 && turn.Text == "I can't look up the live shop." && turn.GeneratedImage is null && !turn.ContainsBibleVerse,
            "One ordinary reply without a widget, image or external lookup");
    }
}

static async Task CheckUnsupportedCallsAsync()
{
    using var localHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("""{"message":{"content":"","tool_calls":[{"function":{"name":"unsupported","arguments":{}}}]}}""")));
    using var local = new OllamaChatClient(localHttp);
    await ExpectAsync<InvalidOperationException>(() => local.ReplyAsync([new("user", "hello")], CancellationToken.None));
    using var cloudHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("""{"status":"completed","output":[{"type":"function_call","name":"unsupported","arguments":"{}","call_id":"call_1"}]}""")));
    using var cloud = new OpenAIChatClient(new() { Provider = "OpenAI" }, cloudHttp, () => "test-key");
    await ExpectAsync<InvalidOperationException>(() => cloud.ReplyAsync([new("user", "hello")], CancellationToken.None));
}

static Task CheckCreativeStylesAsync()
{
    foreach (string request in new[] { "write a poem about autumn", "can you compose a song about finding myself?", "make me a haiku about rain", "a poem about space", "rewrite this as a rap", "give me lyrics about leaving home", "can we get a poem about a little yellow alien named gio", "could I have a song about the moon", "may we hear a haiku about rain", "a short poem about rain" })
        Require(ChatReplyStyle.For([new("user", request)]).MaxOutputTokens == 1024, $"Creative request: {request}");
    foreach (string request in new[] { "hey", "what's your favourite song?", "how do I write a song?", "what is your favourite colour?", "that poem was nice" })
        Require(ChatReplyStyle.For([new("user", request)]).MaxOutputTokens == 256, $"Ordinary conversation: {request}");
    var revision = ChatReplyStyle.For([
        new("user", "write a song about leaving home"), new("assistant", "[Verse 1]\n..."),
        new("user", "make it sadder"), new("assistant", "[Verse 1]\n..."), new("user", "shorten it")]);
    Require(revision.Instructions!.Contains("singable lyrics"), "Consecutive revisions retain song guidance");
    var reset = ChatReplyStyle.For([
        new("user", "write a poem about rain"), new("assistant", "..."), new("user", "what is your favourite colour?")]);
    Require(reset.MaxOutputTokens == 256, "A new topic resets the writing budget");
    Require(ChatReplyStyle.For([new("user", "make it shorter")]).MaxOutputTokens == 256, "A revision without writing context stays normal chat");
    return Task.CompletedTask;
}

static async Task CheckCreativeGenerationAsync()
{
    string lyrics = "[Verse 1]\n" + string.Concat(Enumerable.Repeat("A quiet road beneath the stars\n", 80));
    using var modelHttp = CreateHttp(async (request, ct) =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("options").GetProperty("num_predict").GetInt32() == 1024, "Creative output budget");
        Require(body.GetProperty("options").GetProperty("temperature").GetDouble() == 0.9, "Creative sampling");
        Require(!body.TryGetProperty("tools", out _), "Creative writing uses a text-only request");
        Require(body.GetProperty("options").GetProperty("num_ctx").GetInt32() == 4096 &&
                body.GetProperty("keep_alive").GetInt32() == 0, "Context and GPU unloading retained");
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        Require(messages[0].GetProperty("content").GetString()!.StartsWith("Be a mischievous cat.\n\n") &&
                messages[0].GetProperty("content").GetString()!.Contains(BibleVerseReply.Marker), "Base identity retained alongside Bible delivery instructions");
        string instructions = messages[1].GetProperty("content").GetString()!;
        Require(instructions.Contains("requested work takes priority") && instructions.Contains("singable lyrics") &&
                instructions.Contains("Do not insert cats"), "Writing can follow the subject rather than default banter");
        Require(messages[^1].GetProperty("content").GetString() == "write a song about leaving home", "Subject passed intact");
        return JsonResponse(JsonSerializer.Serialize(new { message = new { content = lyrics } }));
    });
    using var ollama = new OllamaChatClient(modelHttp);
    var turn = await new ConversationChat(ollama).ReplyAsync(
        [new("system", "Be a mischievous cat."), new("user", "write a song about leaving home")], CancellationToken.None);
    Require(turn.Text == lyrics.Trim() && turn.Text.Length > 1900, "Complete generated work reaches the message formatter");
    Require(!turn.ContainsBibleVerse, "Original lyrics with verse headings do not attach the Bible picture");
}

static Task CheckCreativeSplittingAsync()
{
    foreach (string text in new[]
    {
        "a short poem\n\nwith two stanzas",
        string.Concat(Enumerable.Repeat("A line beneath the moon\nAnother line comes soon\n\n", 150)),
        string.Concat(Enumerable.Repeat("🐈", 3000)),
        new string('x', 4500)
    })
    {
        var parts = ChatReplyText.SplitForDiscord(text);
        Require(string.Concat(parts) == text, "Text preserved across message boundaries");
        Require(parts.All(part => part.Length is > 0 and <= 1900 && !char.IsHighSurrogate(part[^1]) && !char.IsLowSurrogate(part[0])), "Discord message limits and Unicode boundaries");
    }
    return Task.CompletedTask;
}

static Task CheckCreativeHistoryAsync()
{
    string text = "[Verse 1]\n" + string.Concat(Enumerable.Repeat("🐈 a line\n", 1000)) + "[Final chorus]\nThe end.";
    string history = ChatReplyText.ForHistory(text, 2000);
    Require(history.Length <= 2000 && history.StartsWith("[Verse 1]") && history.EndsWith("The end."), "Beginning and ending retained within budget");
    Require(history.Contains("shortened for conversation history"), "History shortening is explicit");
    Require(ChatReplyText.ForHistory("short poem", 2000) == "short poem", "Short works are stored intact");
    return Task.CompletedTask;
}

static async Task CheckBibleChatAsync()
{
    foreach (string prompt in new[] { "give me a Bible verse", "something from scripture for when I feel lost", "another one please", "write a poem including John 11:35" })
    {
        const string verse = "John 11:35 (KJV)\nJesus wept.";
        int calls = 0;
        using var modelHttp = CreateHttp(async (request, ct) =>
        {
            calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Require(json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!.Contains(BibleVerseReply.Marker), "Qwen receives semantic delivery instructions");
            return JsonResponse(JsonSerializer.Serialize(new { message = new { content = verse + "\n" + BibleVerseReply.Marker } }));
        });
        using var ollama = new OllamaChatClient(modelHttp);
        var chat = new ConversationChat(ollama);
        var turn = await chat.ReplyAsync([new("system", "Be Nutty Bot."), new("user", prompt)], CancellationToken.None);
        Require(turn.ContainsBibleVerse, "Actual answer determines image delivery even without a Bible keyword");
        Require(turn.Text == verse && turn.HistoryText == verse && calls == 1, "Marker removed from public reply and history without another model call");
    }
}

static async Task CheckBibleDetectionAsync()
{
    foreach (string verse in new[]
    {
        "\"Jesus wept.\" - John 11:35",
        "\u201cJesus wept.\u201d \u2014 John 11:35",
        "Psalm 23:1 (KJV)\nThe LORD is my shepherd; I shall not want.",
        "**1 Thessalonians 5:16 (KJV)**\nRejoice evermore.",
        "Comfort can come from knowing you are not alone.\n[[bible_verse]]"
    }) Require(BibleVerseReply.Parse(verse).ContainsBibleVerse, "Formatted quotation or semantic marker detected");
    foreach (string text in new[]
    {
        "John 3:16", "**John 3:16 (KJV)**", "The Bible is a collection of religious books.",
        "John 3:16 is a well-known reference.", "Which translation would you like?",
        "A tiny cat beneath the moon,\nIs singing out a sleepy tune.", "I cannot recall that verse accurately."
    }) Require(!BibleVerseReply.Parse(text).ContainsBibleVerse, "Discussion, references alone, poems and refusals do not trigger images");
    Require(BibleVerseReply.HasReferenceTo("Psalm 23:1", "Psalms"), "Psalm alias");
    Require(BibleVerseReply.HasReferenceTo("1John 4:8", "1 John"), "Numbered book spacing");
    Require(BibleVerseReply.HasReferenceTo("Song of Songs 2:1", "Song of Solomon"), "Song of Songs alias");
    await ExpectAsync<InvalidOperationException>(() => Task.FromResult(BibleVerseReply.Parse(BibleVerseReply.Marker)));
}

static Task CheckBibleInstructionsAsync()
{
    ChatMessage[] original = [new("system", "Original personality."), new("assistant", "Earlier reply."), new("user", "A verse please.")];
    var configured = BibleVerseReply.Configure(original);
    Require(original[0].Content == "Original personality." && original.Length == 3, "Original history not mutated");
    Require(configured.Count == 3 && configured[0].Content.StartsWith(original[0].Content) && configured[0].Content.Contains(BibleVerseReply.Marker), "Personality preserved alongside Bible instructions");
    var withoutSystem = BibleVerseReply.Configure([new("user", "hello")]);
    Require(withoutSystem.Count == 2 && withoutSystem[0].Role == "system" && withoutSystem[1].Content == "hello", "System instructions inserted when absent");
    return Task.CompletedTask;
}

static async Task CheckSermonsAsync()
{
    var selected = new List<string>();
    string supplied = "";
    using var http = CreateHttp(async (request, ct) =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("model").GetString() == "qwen3:8b", "Sermon uses local Qwen");
        Require(body.GetProperty("keep_alive").GetInt32() == 0 && !body.GetProperty("think").GetBoolean(), "Existing GPU lifecycle and latency settings retained");
        Require(!body.TryGetProperty("tools", out _) && body.GetProperty("options").GetProperty("num_predict").GetInt32() == 512, "Text-only verse generation with enough room for a full verse");
        string prompt = body.GetProperty("messages")[1].GetProperty("content").GetString()!;
        string book = prompt.Split('\n')[0]["Book: ".Length..];
        Require(BibleVerseReply.Books.Contains(book), "Choose a real Bible book");
        selected.Add(book);
        // This fixture tests transport and selection, not scriptural accuracy.
        supplied = $"{book} 1:1\nMock Qwen verse number {selected.Count}.";
        string generated = (selected.Count % 3) switch
        {
            0 => supplied,
            1 => supplied.Replace("1:1\n", "1:1 (KJV)\n"),
            _ => supplied.Replace("1:1\n", "1:1\n( kjv )\n")
        };
        return JsonResponse(JsonSerializer.Serialize(new { message = new { content = generated + "\n" + BibleVerseReply.Marker } }));
    });
    using var ollama = new OllamaChatClient(http);
    var sermons = new SermonChat(ollama, new Random(42));
    for (int i = 0; i < 12; i++)
    {
        var turn = await sermons.ReplyAsync(CancellationToken.None);
        string expected = supplied.Replace("\n", "\n\"") + "\"";
        Require(turn.Text == expected && turn.HistoryText == expected && turn.ContainsBibleVerse && !turn.Text.Contains(BibleVerseReply.Marker), "Preserve and quote the model's verse, remove KJV labels, and retain image delivery");
    }
    Require(selected.Distinct().Count() > 1 && selected.Zip(selected.Skip(1)).All(pair => pair.First != pair.Second), "Book selection varies without consecutive repeats");
}

static async Task CheckSermonQuotesAsync()
{
    foreach (var (input, expected) in new[]
    {
        ("John 11:35\nJesus wept.", "John 11:35\n\"Jesus wept.\""),
        ("John 11:35\n\"Jesus wept.\"", "John 11:35\n\"Jesus wept.\""),
        ("John 11:35\n\u201cJesus wept.\u201d", "John 11:35\n\u201cJesus wept.\u201d"),
        ("John 11:35\n'Jesus wept.'", "John 11:35\n'Jesus wept.'"),
        ("**John 11:35**\nFirst line.\nSecond line.", "John 11:35\n\"First line.\nSecond line.\""),
        ("John 11:35 \u2014 Jesus wept.", "John 11:35\n\"Jesus wept.\"")
    })
    {
        Require(BibleVerseReply.FormatSermon(input) == expected, "Reference stays outside quotes and verse content is preserved");
        Require(BibleVerseReply.FormatSermon(expected) == expected, "Already quoted sermons are not double quoted");
    }
    const string chat = "John 3:16, NIV\n\"For God so loved the world...\"";
    Require(BibleVerseReply.Parse(chat).Text == chat, "Normal chat retains its model-chosen translation and quotation format");
    await ExpectAsync<InvalidOperationException>(() => Task.FromResult(BibleVerseReply.FormatSermon("John 11:35")));
}

static async Task CheckSermonFailuresAsync()
{
    foreach (int scenario in Enumerable.Range(0, 4))
    {
        using var http = CreateHttp(async (request, ct) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            string prompt = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            string book = prompt.Split('\n')[0]["Book: ".Length..];
            string wrongBook = book == "John" ? "Genesis" : "John";
            string content = scenario switch
            {
                0 => "I cannot recall a verse accurately.",
                1 => "Unreferenced verse text.\n" + BibleVerseReply.Marker,
                2 => $"{wrongBook} 1:1 (KJV)\nMock verse.\n{BibleVerseReply.Marker}",
                _ => BibleVerseReply.Marker
            };
            return JsonResponse(JsonSerializer.Serialize(new { message = new { content } }));
        });
        using var ollama = new OllamaChatClient(http);
        await ExpectAsync<InvalidOperationException>(() => new SermonChat(ollama, new Random(42)).ReplyAsync(CancellationToken.None));
    }
}

static Task CheckScriptureStyleAsync()
{
    foreach (string prompt in new[] { "give me a bible verse", "give us a biblical verse about hope", "share some scripture", "a Bible verse please" })
    {
        var style = ChatReplyStyle.For([new("user", prompt)]);
        Require(style == ChatReplyStyle.Scripture && style.MaxOutputTokens == 512, "Verse requests have a factual scripture budget");
        Require(style.Instructions!.Contains("actual complete wording") && !style.Instructions.Contains("CREATIVE WRITING"), "No conflicting original-poetry instructions");
    }
    foreach (string prompt in new[] { "write a poem about the Bible", "write a song including a Bible verse", "write a verse about a little cat" })
        Require(ChatReplyStyle.For([new("user", prompt)]).MaxOutputTokens == 1024, "Explicit creative writing still works");
    Require(ChatReplyStyle.For([new("user", "a verse of scripture please")]) == ChatReplyStyle.Scripture, "Scripture requests keep the full verse budget");
    return Task.CompletedTask;
}

static async Task CheckMissingVerseRecoveryAsync()
{
    // Protocol fixture: verse text is supplied by the mock model, not a lookup table.
    const string completed = "John 3:16 NIV\n\"Full verse text supplied by mock Qwen.\"";
    foreach (string raw in new[]
    {
        "John 3:16 NIV\n[[BIBLE_VERSE]]", "John 3:16, NIV", "**John 3:16 (NIV)**\n[[BIBLE_VERSE]]",
        "John 11:35 (KJV)\n[[BIBLE_VERSE]]"
    })
    {
        int calls = 0;
        using var modelHttp = CreateHttp(async (request, ct) =>
        {
            calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = json.RootElement;
            Require(!body.TryGetProperty("tools", out _) && body.GetProperty("options").GetProperty("num_predict").GetInt32() >= 512, "Scripture and correction stay text-only with room for the verse");
            if (calls == 2)
            {
                Require(body.GetProperty("messages").EnumerateArray().Any(message => message.GetProperty("content").GetString()!.Contains("omitted the verse")), "Correction identifies missing verse text");
                var sentMessages = body.GetProperty("messages");
                Require(!sentMessages[sentMessages.GetArrayLength() - 2].GetProperty("content").GetString()!.Contains(BibleVerseReply.Marker), "Private marker is not mistaken for verse wording");
            }
            return JsonResponse(JsonSerializer.Serialize(new { message = new { content = calls == 1 ? raw : completed + "\n" + BibleVerseReply.Marker } }));
        });
        using var ollama = new OllamaChatClient(modelHttp);
        var turn = await new ConversationChat(ollama).ReplyAsync([new("user", "give me a bible verse")], CancellationToken.None);
        Require(calls == 2 && turn.Text == completed && turn.HistoryText == completed && turn.ContainsBibleVerse, "Only the complete corrected reply reaches image/audio delivery and history");
        Require(string.Concat(ChatReplyText.SplitForDiscord(turn.Text)) == completed, "Discord message splitting retains the actual quotation");
    }
}

static async Task CheckMissingVerseFailureAsync()
{
    const string bad = "John 3:16 NIV\n[[BIBLE_VERSE]]";
    Require(BibleVerseReply.IsReferenceOnly(bad) && !BibleVerseReply.Parse(bad).ContainsBibleVerse, "A false model marker cannot cause audio or GIF for a bare reference");
    int calls = 0;
    using var modelHttp = CreateHttp((_, _) =>
    {
        calls++;
        return Task.FromResult(JsonResponse(JsonSerializer.Serialize(new { message = new { content = bad } })));
    });
    using var ollama = new OllamaChatClient(modelHttp);
    var turn = await new ConversationChat(ollama).ReplyAsync([new("user", "give me a bible verse")], CancellationToken.None);
    Require(calls == 2 && !turn.ContainsBibleVerse && turn.Text.Contains("couldn't recall"), "One bounded retry followed by a clear text failure without misleading media");
}

static async Task CheckReferenceOnlyRequestsAsync()
{
    int calls = 0;
    const string reference = "John 3:16, NIV";
    using var modelHttp = CreateHttp((_, _) =>
    {
        calls++;
        return Task.FromResult(JsonResponse(JsonSerializer.Serialize(new { message = new { content = reference + "\n" + BibleVerseReply.Marker } })));
    });
    using var ollama = new OllamaChatClient(modelHttp);
    var turn = await new ConversationChat(ollama).ReplyAsync([new("user", "give me only the reference for a Bible verse about hope")], CancellationToken.None);
    Require(calls == 1 && turn.Text == reference && !turn.ContainsBibleVerse, "Explicit reference-only request is honored without speech, GIF or an unnecessary retry");
}

static async Task CheckOpenAITextAsync()
{
    int calls = 0;
    const string secret = "test-secret-must-not-appear-in-payload";
    using var http = CreateHttp(async (request, ct) =>
    {
        calls++;
        Require(request.RequestUri!.AbsolutePath.EndsWith("/responses"), "Responses endpoint");
        Require(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == secret, "Key is only in authorization header");
        string raw = await request.Content!.ReadAsStringAsync(ct);
        Require(!raw.Contains(secret), "Secret is absent from payload and conversation");
        using var json = JsonDocument.Parse(raw);
        var body = json.RootElement;
        Require(body.GetProperty("model").GetString() == "gpt-6.2-sol", "Configured regular API model");
        Require(!body.GetProperty("store").GetBoolean() && !body.GetProperty("stream").GetBoolean(), "Application manages history and asks for one result");
        Require(body.GetProperty("reasoning").GetProperty("effort").GetString() == "low", "Bounded reasoning effort");
        Require(body.GetProperty("max_output_tokens").GetInt32() == 2048, "Output includes a bounded reasoning budget");
        Require(!body.TryGetProperty("tools", out _) && !body.TryGetProperty("keep_alive", out _) && !body.TryGetProperty("temperature", out _), "Provider-specific parameters do not leak between backends");
        var input = body.GetProperty("input");
        Require(input[0].GetProperty("role").GetString() == "developer" && input[0].GetProperty("content").GetString() == "Casino Cat personality.", "System personality maps to developer instructions");
        Require(input[1].GetProperty("role").GetString() == "assistant" && input[2].GetProperty("content").GetString() == "Hello!", "History and user text preserved");
        return OpenAIResponse("Hi there!");
    });
    using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => secret);
    string reply = await model.ReplyAsync([new("system", "Casino Cat personality."), new("assistant", "Earlier reply."), new("user", "Hello!")], CancellationToken.None);
    await model.UnloadAsync(CancellationToken.None);
    Require(reply == "Hi there!" && calls == 1 && !model.IsLocal, "Cloud replies never load or unload Ollama");
}

static async Task CheckOpenAIErrorsAsync()
{
    foreach (var (status, code) in new[]
    {
        (HttpStatusCode.TooManyRequests, "credit_balance_exhausted"),
        (HttpStatusCode.TooManyRequests, "api_key_spend_limit_exceeded"),
        (HttpStatusCode.Unauthorized, "invalid_api_key"),
        (HttpStatusCode.Forbidden, "insufficient_permissions")
    })
    {
        int calls = 0;
        using var http = CreateHttp((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { code, message = "sensitive key fragment: sk-NEVER-LOG-THIS" } })) });
        });
        using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
        var error = await ExpectAsync<OpenAIRequestException>(() => model.ReplyAsync([new("user", "hello")], CancellationToken.None));
        Require(error.StatusCode == status && error.ErrorCode == code && calls == 1, "Preserve safe billing error code without retrying");
        Require(!error.ToString().Contains("sk-NEVER-LOG-THIS"), "Server authentication message cannot leak a key into logs");
    }
    using var absentHttp = CreateHttp((_, _) => throw new Exception("Missing key must not make a request"));
    using var absent = new OpenAIChatClient(new() { Provider = "OpenAI" }, absentHttp, () => null);
    await ExpectAsync<InvalidOperationException>(() => absent.ReplyAsync([new("user", "hello")], CancellationToken.None));
}

static async Task CheckOpenAIInvalidAsync()
{
    foreach (string body in new[]
    {
        """{"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"unfinished verse"}]}]}""",
        """{"status":"failed","output":[]}""", """{"status":"completed","output":[]}"""
    })
    {
        using var http = CreateHttp((_, _) => Task.FromResult(JsonResponse(body)));
        using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
        await ExpectAsync<InvalidOperationException>(() => model.ReplyAsync([new("user", "hello")], CancellationToken.None));
    }
    using var refusalHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("""{"status":"completed","output":[{"type":"message","content":[{"type":"refusal","refusal":"I cannot help with that."}]}]}""")));
    using var refusal = new OpenAIChatClient(new() { Provider = "OpenAI" }, refusalHttp, () => "test-key");
    Require(await refusal.ReplyAsync([new("user", "hello")], CancellationToken.None) == "I cannot help with that.", "Refusals remain honest text replies");
}

static async Task CheckOpenAIScriptureAsync()
{
    int calls = 0;
    using var http = CreateHttp(async (request, ct) =>
    {
        calls++;
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(!body.TryGetProperty("tools", out _), "Bible replies remain text-only model requests");
        var input = body.GetProperty("input");
        string prompt = input.EnumerateArray().Last(item => item.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!;
        if (prompt.StartsWith("Book: "))
        {
            string book = prompt.Split('\n')[0]["Book: ".Length..];
            Require(body.GetProperty("safety_identifier").GetString() == OpenAIUserGuard.Identifier(123), "Slash command identifies the invoking user");
            return OpenAIResponse($"{book} 1:1 (KJV)\nMock verse for transport testing.\n{BibleVerseReply.Marker}");
        }
        return OpenAIResponse($"John 11:35\n\"Jesus wept.\"\n{BibleVerseReply.Marker}");
    });
    using var model = new OpenAIChatClient(new() { Provider = "OpenAI" }, http, () => "test-key");
    var chat = await new ConversationChat(model).ReplyAsync([new("user", "give me a Bible verse")], CancellationToken.None);
    Require(chat.Text == "John 11:35\n\"Jesus wept.\"" && chat.ContainsBibleVerse, "Chat preserves complete quotation and audio/GIF delivery flag");
    var sermon = await new SermonChat(model, new Random(42)).ReplyAsync(CancellationToken.None, OpenAIUserGuard.Identifier(123));
    Require(sermon.Text.EndsWith("\n\"Mock verse for transport testing.\"") && !sermon.Text.Contains("KJV") &&
        sermon.ContainsBibleVerse && calls == 2, "Slash sermon quotes once, strips translation label and keeps media delivery");
}

static Task CheckChatProviderAsync()
{
    using var local = new ChatModelSettings().CreateClient();
    using var cloud = new ChatModelSettings { Provider = "OpenAI" }.CreateClient();
    Require(local.IsLocal && local.ModelName == "qwen3:8b" && !cloud.IsLocal && cloud.ModelName == "gpt-6.2-sol", "Explicit provider choice with compatible local default");
    foreach (var invalid in new[] { new ChatModelSettings { Provider = "invalid" }, new ChatModelSettings { MaxOutputTokens = 0 }, new ChatModelSettings { ReasoningEffort = "none" } })
    {
        try { invalid.Validate(); throw new Exception("Invalid configuration was accepted"); }
        catch (InvalidDataException) { }
    }
    return Task.CompletedTask;
}

static HttpResponseMessage OpenAIResponse(string text)
    => JsonResponse(JsonSerializer.Serialize(new { status = "completed", output = new object[]
    {
        new { id = "rs_text", type = "reasoning", summary = Array.Empty<object>() },
        new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }
    } }));

static HttpClient CreateHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    => new(new StubHandler(SafetyChecks.AllowModeration(send))) { BaseAddress = new Uri("http://127.0.0.1:11434/") };

static HttpResponseMessage JsonResponse(string body)
    => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

static void Require(bool condition, string description)
{
    if (!condition)
        throw new Exception($"Check failed: {description}");
}

static async Task<T> ExpectAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => send(request, cancellationToken);
}
