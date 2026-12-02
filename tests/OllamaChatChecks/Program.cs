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
    ("Tool calls fetch and display verified shop data", CheckShopToolAsync),
    ("Normal chat does not contact Fortnite-API", CheckNormalChatAsync),
    ("Shop parsing preserves bundles, prices and cosmetic types", CheckShopParsingAsync),
    ("Shop filters match included items and distinguish no matches", CheckShopFiltersAsync),
    ("Static shop preview fits Discord and labels omitted offers", CheckShopStaticAsync),
    ("Broad shop requests select the latest addition batch", CheckLatestShopBatchAsync),
    ("Shop cache expires and failures never serve a stale result", CheckShopCacheAsync),
    ("Shop cache refreshes at UTC midnight", CheckShopMidnightAsync),
    ("Invalid shop responses fail explicitly and are not cached", CheckInvalidShopAsync),
    ("API failures are reported as lookup failures", CheckShopFailureAsync),
    ("A caption failure does not hide the shop", CheckCaptionFailureAsync),
    ("Unknown tools and invalid arguments do not execute requests", CheckRejectedToolsAsync),
    ("Cancellation interrupts the external lookup", CheckShopCancellationAsync),
    ("Writing requests and revisions get creative mode without changing casual chat", CheckCreativeStylesAsync),
    ("Creative generation gets structure instructions and room for complete lyrics", CheckCreativeGenerationAsync),
    ("Long poems split into Discord messages without losing text", CheckCreativeSplittingAsync),
    ("Writing history stays within its budget and preserves both ends", CheckCreativeHistoryAsync),
    ("The Gio poem request and its revisions cannot call the shop tool", CheckGioPoemRoutingAsync),
    ("Direct and indirect Bible replies attach delivery metadata without leaking it", CheckBibleChatAsync),
    ("Bible quotation fallback detects verses without flagging ordinary discussion", CheckBibleDetectionAsync),
    ("Bible instructions preserve the original conversation", CheckBibleInstructionsAsync),
    ("Bible metadata in shop captions is retained without hiding verified listings", CheckBibleShopCaptionAsync),
    ("Sermons ask Qwen for varying books and preserve the model's verse", CheckSermonsAsync),
    ("Sermons reject missing verses and incorrect book references", CheckSermonFailuresAsync),
    ("Slash sermons quote the verse exactly once without quoting the reference", CheckSermonQuotesAsync),
    ("Bible verse requests use scripture instructions instead of original poetry", CheckScriptureStyleAsync),
    ("The reported reference-only Bible reply is completed before media delivery", CheckMissingVerseRecoveryAsync),
    ("Repeated reference-only replies stop after one retry without triggering media", CheckMissingVerseFailureAsync),
    ("Requests for just Bible references remain reference-only without generating media", CheckReferenceOnlyRequestsAsync)
};

foreach (var (name, run) in checks)
{
    await run();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"All {checks.Length} checks passed. No Discord, Ollama or Fortnite-API connection was used.");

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

static async Task CheckShopToolAsync()
{
    int modelCalls = 0;
    int apiCalls = 0;
    using var modelHttp = CreateHttp(async (request, ct) =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("keep_alive").GetInt32() == 0, "Every model hop must unload independently");
        if (++modelCalls == 1)
        {
            Require(body.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString() == "get_fortnite_shop", "Shop tool advertised");
            return ToolResponse("");
        }
        Require(modelCalls == 2 && !body.TryGetProperty("tools", out _), "Caption cannot recurse into further tools");
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        Require(messages.Any(message => message.TryGetProperty("tool_calls", out _)), "Assistant tool call preserved");
        var tool = messages.Single(message => message.GetProperty("role").GetString() == "tool");
        Require(tool.GetProperty("tool_name").GetString() == "get_fortnite_shop", "Tool response associated with the call");
        using var summary = JsonDocument.Parse(tool.GetProperty("content").GetString()!);
        Require(summary.RootElement.GetProperty("matchingOffers").GetInt32() == 6, "Compact verified summary");
        return JsonResponse("""{"message":{"content":"Here you go."}}""");
    });
    using var shopHttp = CreateHttp((request, _) =>
    {
        apiCalls++;
        Require(request.Method == HttpMethod.Get && request.RequestUri!.PathAndQuery == "/v2/shop?language=en", "Fixed read-only shop endpoint");
        Require(request.Headers.Authorization is null, "Shop requires no credentials");
        return Task.FromResult(JsonResponse(ShopFixture()));
    });
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "What's in the Fortnite shop?")], CancellationToken.None);
    Require(turn.Text == "Here you go." && turn.Shop?.Offers.Count == 6 && apiCalls == 1, "Verified listing returned beside caption");
    Require(turn.HistoryText.Contains("Historical tool result") && turn.HistoryText.Length < 1900, "History stays compact and dated");
    string description = turn.Shop!.Description;
    Require(description.Contains("Test Bundle") && description.Contains("2,000 V-Bucks"), "Real names and prices rendered directly");
}

static async Task CheckNormalChatAsync()
{
    using var modelHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("""{"message":{"content":"alright?"}}""")));
    using var shopHttp = CreateHttp((_, _) => throw new Exception("Normal chat must not fetch the shop"));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "hey")], CancellationToken.None);
    Require(turn.Shop is null && turn.Text == "alright?", "Normal chat unchanged");
}

static Task CheckShopParsingAsync()
{
    var shop = ParseFixture();
    Require(shop.Offers.Count == 6, "Duplicate offer ID removed, distinct offers retained");
    var bundle = shop.Offers.Single(offer => offer.Name == "Test Bundle");
    Require(bundle.Price == 2000 && bundle.Items.SequenceEqual(new[] { "Test Outfit", "Test Back Bling" }), "Bundle price belongs to complete bundle");
    Require(shop.Offers.Any(offer => offer.Name == "Test Song") && shop.Offers.Any(offer => offer.Name == "Test Car") &&
            shop.Offers.Any(offer => offer.Name == "Test Guitar") && shop.Offers.Any(offer => offer.Name == "Test LEGO Kit"), "All supported cosmetic families included");
    Require(shop.Offers.Single(offer => offer.Name == "Test Car").Price is null, "Missing prices are not made up");
    Require(shop.Offers.Single(offer => offer.Name == "Test Guitar").Price == 0, "A real zero price is preserved");
    return Task.CompletedTask;
}

static Task CheckShopFiltersAsync()
{
    var shop = ParseFixture();
    var included = FortniteShopListing.Create(shop, "BACK BLING");
    Require(included.Offers.Count == 1 && included.Offers[0].Name == "Test Bundle" && included.Offers[0].Price == 2000, "Included item search retains bundle identity and price");
    Require(FortniteShopListing.Create(shop, "skins").Offers.Count == 2, "Skin alias matches outfits");
    Require(FortniteShopListing.Create(shop, "Festival").Offers.Count == 2, "Section search");
    var none = FortniteShopListing.Create(shop, "Not A Real Item");
    Require(none.Offers.Count == 0 && none.Description.Contains("No offers matched"), "No matches is a successful lookup, not an outage");
    return Task.CompletedTask;
}

static Task CheckShopStaticAsync()
{
    var offers = Enumerable.Range(0, 300).Select(index => new FortniteShopOffer(
        $"Offer-{index:D4}", 1500, "Test section", [], [])).ToArray();
    var snapshot = new FortniteShopSnapshot(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, offers);
    var listing = FortniteShopListing.Create(snapshot, "");
    Require(listing.DisplayedOffers == 12 && listing.Description.Length <= 3400, "Bounded static Discord preview");
    Require(listing.Description.Contains("Showing 12 of 300 offers") && listing.Description.Contains("Open shop"), "Overflow is explicit without pagination");
    Require(listing.Description.Contains("Addition dates are unavailable") && listing.LatestBatchDate is null, "Missing timestamps do not invent a latest batch");
    Require(listing.Description.Contains("1,500 V-Bucks"), "Invariant price formatting");
    var longOffer = new FortniteShopOffer(string.Concat(Enumerable.Repeat("🐈", 2500)), null, "Long names", [], []);
    var longListing = FortniteShopListing.Create(snapshot with { Offers = new[] { longOffer } }, "");
    Require(longListing.Description.Length <= 3400 && !char.IsHighSurrogate(longListing.Description[^1]) && !char.IsLowSurrogate(longListing.Description[0]), "Oversized names fit a static panel without breaking Unicode pairs");
    Require(longListing.Description.Contains("price unavailable"), "Missing price labelled honestly");
    Require(FortniteShopListing.Escape("**Hi**\n<@123>").Contains("\\*\\*Hi\\*\\* \\<@123\\>"), "API names cannot inject Markdown markup");
    return Task.CompletedTask;
}

static Task CheckLatestShopBatchAsync()
{
    using var json = JsonDocument.Parse("""
        {"status":200,"data":{"date":"2026-11-21T00:00:00Z","entries":[
          {"offerId":"old","devName":"Older Outfit","finalPrice":500,"inDate":"2026-11-19T00:00:00Z"},
          {"offerId":"new1","devName":"Newest Outfit","finalPrice":1500,"inDate":"2026-11-21T00:00:00Z"},
          {"offerId":"new2","devName":"Newest Emote","finalPrice":500,"inDate":"2026-11-21T01:00:00+01:00"},
          {"offerId":"unknown","devName":"Undated Offer","finalPrice":1000,"inDate":null}
        ]}}
        """);
    var snapshot = FortniteShopClient.Parse(json.RootElement, DateTimeOffset.UtcNow);
    var latest = FortniteShopListing.Create(snapshot, "");
    Require(latest.Offers.Count == 2 && latest.DisplayedOffers == 2, "All offers tied for the newest timestamp are selected");
    Require(latest.LatestBatchDate == DateTimeOffset.Parse("2026-11-21T00:00:00Z"), "Shop addition timestamp parsed from API");
    Require(latest.Description.Contains("Newest Outfit") && latest.Description.Contains("Newest Emote") &&
            !latest.Description.Contains("Older Outfit") && !latest.Description.Contains("Undated Offer"), "Older batches excluded from broad widget");
    var search = FortniteShopListing.Create(snapshot, "Older Outfit");
    Require(search.Offers.Count == 1 && search.Offers[0].Name == "Older Outfit", "Specific item availability still searches the full current shop");
    var empty = FortniteShopListing.Create(snapshot with { Offers = Array.Empty<FortniteShopOffer>() }, "");
    Require(empty.Offers.Count == 0 && empty.LatestBatchDate is null && empty.Description.Contains("empty shop"), "Empty shop handled without a maximum-timestamp error");
    return Task.CompletedTask;
}

static async Task CheckShopCacheAsync()
{
    var clock = new CheckClock(DateTimeOffset.Parse("2026-11-21T12:00:00Z"));
    int calls = 0;
    using var http = CreateHttp((_, _) => Task.FromResult(++calls == 1
        ? JsonResponse(ShopFixture()) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
    using var shop = new FortniteShopClient(http, clock);
    var first = await shop.GetAsync(CancellationToken.None);
    var second = await shop.GetAsync(CancellationToken.None);
    Require(ReferenceEquals(first, second) && calls == 1, "Brief cache avoids redundant requests");
    clock.Advance(TimeSpan.FromSeconds(61));
    await ExpectAsync<HttpRequestException>(() => shop.GetAsync(CancellationToken.None));
    Require(calls == 2, "Expired cache does not silently substitute stale data on failure");
}

static async Task CheckShopMidnightAsync()
{
    var clock = new CheckClock(DateTimeOffset.Parse("2026-11-21T23:59:55Z"));
    int calls = 0;
    using var http = CreateHttp((_, _) => { calls++; return Task.FromResult(JsonResponse(ShopFixture())); });
    using var shop = new FortniteShopClient(http, clock);
    await shop.GetAsync(CancellationToken.None);
    clock.Advance(TimeSpan.FromSeconds(10));
    await shop.GetAsync(CancellationToken.None);
    Require(calls == 2, "UTC date change invalidates cache before the 60-second TTL");
}

static async Task CheckInvalidShopAsync()
{
    foreach (string body in new[] { "{}", """{"status":"200","data":{}}""", """{"status":200,"data":{"date":"not a date","entries":[]}}""", """{"status":200,"data":{"date":"2026-11-21T00:00:00Z","entries":null}}""" })
    {
        int calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(JsonResponse(++calls == 1 ? body : ShopFixture())));
        using var shop = new FortniteShopClient(http);
        await ExpectAsync<InvalidDataException>(() => shop.GetAsync(CancellationToken.None));
        Require((await shop.GetAsync(CancellationToken.None)).Offers.Count == 6 && calls == 2, "Invalid result never cached");
    }
}

static async Task CheckShopFailureAsync()
{
    foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable })
    {
        int modelCalls = 0;
        using var modelHttp = CreateHttp((_, _) => { modelCalls++; return Task.FromResult(ToolResponse("")); });
        using var shopHttp = CreateHttp((_, _) => Task.FromResult(new HttpResponseMessage(status)));
        using var ollama = new OllamaChatClient(modelHttp);
        using var shop = new FortniteShopClient(shopHttp);
        var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "shop?")], CancellationToken.None);
        Require(turn.Shop is null && turn.Text.Contains("couldn't check the Fortnite shop") && modelCalls == 1, "API failure does not become invented stock or a missing-model error");
    }
}

static async Task CheckCaptionFailureAsync()
{
    int modelCalls = 0;
    using var modelHttp = CreateHttp((_, _) => Task.FromResult(++modelCalls == 1 ? ToolResponse("") : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
    using var shopHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse(ShopFixture())));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "shop?")], CancellationToken.None);
    Require(turn.Shop?.Offers.Count == 6 && turn.Text.Contains("shop listing"), "Successful lookup survives caption failure");
}

static async Task CheckRejectedToolsAsync()
{
    foreach (string call in new[]
    {
        """{"function":{"name":"run_command","arguments":{"command":"bad"}}}""",
        """{"function":{"name":"get_fortnite_shop","arguments":{"query":123}}}""",
        """{"function":{"name":"get_fortnite_shop","arguments":[]}}""",
        JsonSerializer.Serialize(new { function = new { name = "get_fortnite_shop", arguments = new { query = new string('x', 101) } } })
    })
    {
        using var modelHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse("{\"message\":{\"tool_calls\":[" + call + "]}}")));
        using var shopHttp = CreateHttp((_, _) => throw new Exception("Rejected tool must not reach the API"));
        using var ollama = new OllamaChatClient(modelHttp);
        using var shop = new FortniteShopClient(shopHttp);
        var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "shop?")], CancellationToken.None);
        Require(turn.Shop is null && turn.Text.Length > 0, "Unsupported tool or malformed query handled without executing");
    }
}

static async Task CheckShopCancellationAsync()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var modelHttp = CreateHttp((_, _) => Task.FromResult(ToolResponse("")));
    using var shopHttp = CreateHttp(async (_, ct) =>
    {
        started.SetResult();
        await Task.Delay(Timeout.Infinite, ct);
        return JsonResponse(ShopFixture());
    });
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    using var cancellation = new CancellationTokenSource();
    var task = new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "shop?")], cancellation.Token);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await cancellation.CancelAsync();
    await ExpectAsync<OperationCanceledException>(() => task);
}

static Task CheckCreativeStylesAsync()
{
    foreach (string request in new[] { "write a poem about autumn", "can you compose a song about finding myself?", "make me a haiku about rain", "a poem about space", "rewrite this as a rap", "give me lyrics about leaving home", "can we get a poem about a little yellow alien named gio", "could I have a song about the moon", "may we hear a haiku about rain", "a short poem about rain" })
        Require(ChatReplyStyle.For([new("user", request)]).MaxOutputTokens == 1024, $"Creative request: {request}");
    foreach (string request in new[] { "hey", "what's your favourite song?", "how do I write a song?", "what's in the Fortnite shop?", "that poem was nice" })
        Require(ChatReplyStyle.For([new("user", request)]).MaxOutputTokens == 256, $"Ordinary conversation: {request}");
    var revision = ChatReplyStyle.For([
        new("user", "write a song about leaving home"), new("assistant", "[Verse 1]\n..."),
        new("user", "make it sadder"), new("assistant", "[Verse 1]\n..."), new("user", "shorten it")]);
    Require(revision.Instructions!.Contains("singable lyrics"), "Consecutive revisions retain song guidance");
    var reset = ChatReplyStyle.For([
        new("user", "write a poem about rain"), new("assistant", "..."), new("user", "what's in the Fortnite shop?")]);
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
        Require(!body.TryGetProperty("tools", out _), "Creative writing never advertises the shop tool");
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
    using var shopHttp = CreateHttp((_, _) => throw new Exception("A fictional song must not fetch shop data"));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync(
        [new("system", "Be a mischievous cat."), new("user", "write a song about leaving home")], CancellationToken.None);
    Require(turn.Text == lyrics.Trim() && turn.Text.Length > 1900 && turn.Shop is null, "Complete generated work reaches the message formatter");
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

static async Task CheckGioPoemRoutingAsync()
{
    const string prompt = "can we get a poem about a little yellow alien named gio";
    const string poem = "Gio crossed the velvet night,\nA little spark of yellow light.";
    var messages = new List<ChatMessage>
    {
        new("system", "You are Nutty Bot. You can check the current Fortnite shop using get_fortnite_shop."),
        new("user", "what's in the Fortnite shop?"),
        new("assistant", "[Historical tool result: The bot will show every matching offer and its price in a separate paginated panel.]"),
        new("user", prompt)
    };
    int calls = 0;
    using var modelHttp = CreateHttp(async (request, ct) =>
    {
        calls++;
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Require(body.GetProperty("options").GetProperty("num_predict").GetInt32() == 1024, "Exact reported wording activates writing mode");
        // Simulate the reported model mistake whenever a shop tool is offered.
        // The fixed request must take the other path regardless of shop history.
        if (body.TryGetProperty("tools", out _))
            return ToolResponse("gio");
        Require(body.GetProperty("messages").EnumerateArray().Any(message =>
            message.GetProperty("role").GetString() == "system" &&
            message.GetProperty("content").GetString()!.Contains("This turn is text-only")), "Writing overrides earlier tool instructions");
        return JsonResponse(JsonSerializer.Serialize(new { message = new { content = poem } }));
    });
    using var shopHttp = CreateHttp((_, _) => throw new Exception("A poem request must never reach Fortnite-API"));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var chat = new FortniteShopChat(ollama, shop);
    var turn = await chat.ReplyAsync(messages, CancellationToken.None);
    Require(turn.Shop is null && turn.Text == poem && calls == 1, "Poem returned directly without tool selection or a shop caption");
    messages.Add(new("assistant", poem));
    messages.Add(new("user", "make it funnier"));
    var revision = await chat.ReplyAsync(messages, CancellationToken.None);
    Require(revision.Shop is null && revision.Text == poem && calls == 2, "Poem revisions retain the text-only path");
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
        using var shopHttp = CreateHttp((_, _) => throw new Exception("Scripture must not contact Fortnite-API"));
        using var ollama = new OllamaChatClient(modelHttp);
        using var shop = new FortniteShopClient(shopHttp);
        var chat = new FortniteShopChat(ollama, shop);
        var turn = await chat.ReplyAsync([new("system", "Be Nutty Bot."), new("user", prompt)], CancellationToken.None);
        Require(turn.ContainsBibleVerse && turn.Shop is null, "Actual answer determines image delivery even without a Bible keyword");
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

static async Task CheckBibleShopCaptionAsync()
{
    foreach (bool validCaption in new[] { true, false })
    {
        int calls = 0;
        using var modelHttp = CreateHttp((_, _) => Task.FromResult(++calls == 1 ? ToolResponse("") :
            JsonResponse(JsonSerializer.Serialize(new { message = new { content = validCaption
                ? "John 11:35 (KJV)\nJesus wept.\n" + BibleVerseReply.Marker : BibleVerseReply.Marker } }))));
        using var shopHttp = CreateHttp((_, _) => Task.FromResult(JsonResponse(ShopFixture())));
        using var ollama = new OllamaChatClient(modelHttp);
        using var shop = new FortniteShopClient(shopHttp);
        var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "shop and scripture please")], CancellationToken.None);
        Require(turn.Shop is not null && !turn.Text.Contains(BibleVerseReply.Marker) && !turn.HistoryText.Contains(BibleVerseReply.Marker), "Shop remains available without public or historical metadata");
        Require(turn.ContainsBibleVerse == validCaption, "Only actual verse caption requests a picture");
    }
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
    Require(ChatReplyStyle.For([new("user", "shop and scripture please")]) == ChatReplyStyle.Conversation, "Mixed shop requests can still use the existing tool");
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
            Require(!body.TryGetProperty("tools", out _) && body.GetProperty("options").GetProperty("num_predict").GetInt32() >= 512, "Scripture and correction cannot call the shop and have room for the verse");
            if (calls == 2)
            {
                Require(body.GetProperty("messages").EnumerateArray().Any(message => message.GetProperty("content").GetString()!.Contains("omitted the verse")), "Correction identifies missing verse text");
                var sentMessages = body.GetProperty("messages");
                Require(!sentMessages[sentMessages.GetArrayLength() - 2].GetProperty("content").GetString()!.Contains(BibleVerseReply.Marker), "Private marker is not mistaken for verse wording");
            }
            return JsonResponse(JsonSerializer.Serialize(new { message = new { content = calls == 1 ? raw : completed + "\n" + BibleVerseReply.Marker } }));
        });
        using var shopHttp = CreateHttp((_, _) => throw new Exception("Bible completion must not fetch the shop"));
        using var ollama = new OllamaChatClient(modelHttp);
        using var shop = new FortniteShopClient(shopHttp);
        var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "give me a bible verse")], CancellationToken.None);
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
    using var shopHttp = CreateHttp((_, _) => throw new Exception("Must not reach shop"));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "give me a bible verse")], CancellationToken.None);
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
    using var shopHttp = CreateHttp((_, _) => throw new Exception("Must not reach shop"));
    using var ollama = new OllamaChatClient(modelHttp);
    using var shop = new FortniteShopClient(shopHttp);
    var turn = await new FortniteShopChat(ollama, shop).ReplyAsync([new("user", "give me only the reference for a Bible verse about hope")], CancellationToken.None);
    Require(calls == 1 && turn.Text == reference && !turn.ContainsBibleVerse, "Explicit reference-only request is honored without speech, GIF or an unnecessary retry");
}

static HttpResponseMessage ToolResponse(string query)
    => JsonResponse(JsonSerializer.Serialize(new { message = new
    {
        content = "", tool_calls = new[] { new { function = new
        {
            name = "get_fortnite_shop", arguments = new { query }
        } } }
    } }));

static FortniteShopSnapshot ParseFixture()
{
    using var json = JsonDocument.Parse(ShopFixture());
    return FortniteShopClient.Parse(json.RootElement, DateTimeOffset.UtcNow);
}

static string ShopFixture() => """
    {"status":200,"data":{"date":"2026-11-21T00:00:00Z","entries":[
      {"offerId":"bundle","finalPrice":2000,"regularPrice":3000,"bundle":{"name":"Test Bundle"},"layout":{"name":"Featured"},"brItems":[{"id":"outfit","name":"Test Outfit","type":{"value":"outfit"}},{"id":"backbling","name":"Test Back Bling","type":{"value":"backpack"}}]},
      {"offerId":"bundle","finalPrice":2000,"bundle":{"name":"Test Bundle"},"brItems":[{"name":"Test Outfit"}]},
      {"offerId":"outfit","finalPrice":1500,"bundle":null,"layout":{"name":"Featured"},"brItems":[{"id":"outfit","name":"Test Outfit","type":{"value":"outfit"}}]},
      {"offerId":"track","finalPrice":500,"layout":{"name":"Festival"},"tracks":[{"id":"track","title":"Test Song"}]},
      {"offerId":"car","finalPrice":null,"layout":null,"cars":[{"id":"car","name":"Test Car"}]},
      {"offerId":"instrument","finalPrice":0,"layout":{"name":"Festival"},"instruments":[{"id":"instrument","name":"Test Guitar"}]},
      {"offerId":"lego","finalPrice":800,"layout":{"name":"LEGO"},"legoKits":[{"id":"lego","name":"Test LEGO Kit"}]}
    ]}}
    """;

static HttpClient CreateHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    => new(new StubHandler(send)) { BaseAddress = new Uri("http://127.0.0.1:11434/") };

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

sealed class CheckClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan elapsed) => _now += elapsed;
}
