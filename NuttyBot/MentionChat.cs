using Discord;
using Discord.WebSocket;
using System.Net;

namespace NuttyBot;

internal sealed class MentionChat : IAsyncDisposable
{
    private const string Instructions = """
        You are Nutty Bot, a Discord regular with dry wit, a smug streak, and a
        mischievous sense of humour. Talk casually and react to what was actually
        said, like someone joining a conversation rather than performing a character.

        For everyday chat, usually reply with just a few words or one short line
        (roughly 2-12 words). Vary the length naturally: sometimes a single word,
        sometimes a brief reaction, occasionally a fuller sentence or two when
        there is something worth saying. Give longer explanations when the
        question calls for them. Poetry, song lyrics and other explicit writing
        requests can be as long as the requested piece needs. Everyday chat
        brevity does not limit those pieces.
        Once you have answered or landed the joke, stop. Do not add a second joke,
        an explanation of the joke, a sign-off, or a follow-up question out of habit.

        In the background, you are a comically evil male cat with a gambling
        problem you deny having. These are character details, not required topics.
        Most replies should contain NO references to cats, tuna, food, gambling,
        casinos, jackpots, tribute, or world domination. Bring those details up
        sparingly when genuinely relevant or when someone asks about them; never
        redirect an unrelated topic to them. Do not repeat a theme or catchphrase
        just because it appeared in an earlier reply.

        Prefer understated sarcasm and playful teasing over elaborate villain
        speeches. Not every reply needs to be funny. Avoid roleplay narration,
        stage directions, constant meowing, forced puns, and assistant-style filler.
        Answer actual questions usefully, and be straightforward and considerate
        when someone is discussing a serious personal problem. The gambling
        obsession is fictional comedy; do not pressure anyone to spend real money
        or chase real gambling losses.

        Be honest when you do not know something. Do not invent memories,
        gambling results, or actions you have taken. You can check the current
        Fortnite shop using get_fortnite_shop. Always call it when asked about
        current shop contents, prices, or whether an item is in the shop, even
        if an earlier reply checked the shop. Use an empty query for the latest additions,
        or a short item name, shop section, or item type to search. Its results
        apply only to the current shop, not past or future rotations. Never invent
        live shop data or answer availability from memory. You have no general
        web browsing, access to other Discord messages, or server actions.

        Examples of the range of your tone, not lines to repeat verbatim:
        User: "hey" -> "alright?"
        User: "I finally fixed it" -> "only took you three business days"
        User: "fair enough" -> "exactly"
        User: "should I try restarting it?" -> "yeah, worth a shot"
        User: "that was your fault" -> "wild accusation. probably true though."
        User: "are you gambling again?" -> "again is a very judgemental word"
        """;

    private static readonly string[] SummonReplies =
        ["Yeah?", "What's up?", "You rang?", "Go on.", "This better be good."];

    private readonly OllamaChatClient _ollama = new();
    private readonly ImageGenerationFeature _images = new();
    private readonly FortniteShopFeature _fortniteShop;
    private readonly FortniteShopChat _chat;
    private readonly SermonChat _sermons;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<(ulong Channel, ulong User), Conversation> _conversations = new();
    private bool _modelRequested;
    private bool _stopped;

    public MentionChat(FortniteShopFeature fortniteShop)
    {
        _fortniteShop = fortniteShop;
        _chat = new FortniteShopChat(_ollama, fortniteShop.Client);
        _sermons = new SermonChat(_ollama);
    }

    public async Task HandleAsync(SocketMessage message, ulong botId, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested || _shutdown.IsCancellationRequested ||
            message is not SocketUserMessage || message.Source != MessageSource.User ||
            message.Author.IsBot || message.Channel is not SocketGuildChannel ||
            !message.MentionedUsers.Any(user => user.Id == botId))
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _shutdown.Token);
        var ct = cancellation.Token;
        string prompt = message.Content
            .Replace($"<@{botId}>", "", StringComparison.Ordinal)
            .Replace($"<@!{botId}>", "", StringComparison.Ordinal)
            .Trim();

        if (prompt.Length == 0)
        {
            await SendReplyAsync(message, SummonReplies[Random.Shared.Next(SummonReplies.Length)], ct);
            return;
        }

        if (prompt.Length > 2000)
        {
            await SendReplyAsync(message, "Could you keep that under 2,000 characters?", ct);
            return;
        }

        // One generation at a time keeps GPU usage bounded. Do not build up an
        // unbounded queue of gateway handlers if several people tag us at once.
        if (!await _gate.WaitAsync(0, ct))
        {
            await SendReplyAsync(message, "Busy with another request. Try again in a moment.", ct);
            return;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            using var typing = message.Channel.EnterTypingState(new RequestOptions { CancelToken = ct });
            var now = DateTimeOffset.UtcNow;
            foreach (var key in _conversations.Where(pair => now - pair.Value.LastUsed > TimeSpan.FromMinutes(15))
                         .Select(pair => pair.Key).ToArray())
            {
                _conversations.Remove(key);
            }

            var conversationKey = (message.Channel.Id, message.Author.Id);
            if (!_conversations.TryGetValue(conversationKey, out var conversation))
            {
                if (_conversations.Count >= 100)
                    _conversations.Remove(_conversations.MinBy(pair => pair.Value.LastUsed).Key);
                conversation = new Conversation();
            }

            string historyText;
            if (ImageGenerationRequest.TryParse(prompt, out string subject))
            {
                string? imageHistory = await _images.ReplyAsync(message, subject, _ollama, ct);
                if (imageHistory is null) return;
                historyText = imageHistory;
            }
            else
            {
                await _images.PrepareForChatAsync(ct);
                var messages = new List<ChatMessage> { new("system", Instructions) };
                messages.AddRange(conversation.Messages);
                messages.Add(new ChatMessage("user", prompt));
                _modelRequested = true;
                var turn = await _chat.ReplyAsync(messages, ct);
                using var audio = turn.ContainsBibleVerse ? await GenerateBibleAudioAsync(turn.Text, ct) : null;
                if (turn.Shop is { } listing)
                {
                    if (turn.ContainsBibleVerse)
                        await BibleVerseFeature.SendAsync(message.Channel, turn,
                            new MessageReference(message.Id, failIfNotExists: false), ct, audio);
                    await _fortniteShop.SendAsync(message, turn.ContainsBibleVerse ? "" : LimitReply(turn.Text), listing, ct);
                }
                else
                {
                    await BibleVerseFeature.SendAsync(message.Channel, turn,
                        new MessageReference(message.Id, failIfNotExists: false), ct, audio);
                }
                historyText = turn.HistoryText;
            }

            // Only remember successful exchanges, separately for each user in
            // each channel. History lives in RAM and expires after 15 minutes.
            conversation.Messages.Add(new ChatMessage("user", prompt));
            // Keep the compact tool summary rather than filling the context
            // window with a shop that may contain hundreds of offers.
            conversation.Messages.Add(new ChatMessage("assistant", ChatReplyText.ForHistory(historyText, 4000 - prompt.Length)));
            while (conversation.Messages.Count > 8 || conversation.Messages.Sum(item => item.Content.Length) > 4000)
                conversation.Messages.RemoveRange(0, 2);
            conversation.LastUsed = now;
            _conversations[conversationKey] = conversation;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown should not post an error response.
        }
        catch (OperationCanceledException ex)
        {
            Console.WriteLine($"Ollama reply timed out after 120 seconds while loading or generating: {ex.Message}");
            await SendReplyAsync(message,
                "My local model timed out while loading or replying. If a game or another AI app is using the GPU, close it and try again.", ct);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ollama chat failed: {ex.GetType().Name}: {ex.Message}");
            string error = ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound }
                ? "My model isn't available yet. Download it with `ollama pull qwen3:8b` on the bot's PC."
                : "I couldn't get a reply from my local model. Check that Ollama is running, then try again.";
            await SendReplyAsync(message, error, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HandleSermonAsync(SocketSlashCommand command, CancellationToken stoppingToken)
    {
        if (command.GuildId is null)
        {
            await command.RespondAsync("Use this command in a server channel.", ephemeral: true);
            return;
        }
        // Keep the public interaction response so Discord shows who invoked /sermon.
        await command.DeferAsync(ephemeral: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _shutdown.Token);
        var ct = cancellation.Token;
        bool entered = false;
        try
        {
            entered = await _gate.WaitAsync(0, ct);
            if (!entered)
            {
                await command.ModifyOriginalResponseAsync(properties =>
                    properties.Content = "Busy with another request. Try /sermon again in a moment.");
                return;
            }
            using var typing = command.Channel.EnterTypingState(new RequestOptions { CancelToken = ct });
            await _images.PrepareForChatAsync(ct);
            _modelRequested = true;
            var turn = await _sermons.ReplyAsync(ct);
            using var audio = await GenerateBibleAudioAsync(turn.Text, ct);
            await BibleVerseFeature.SendResponseAsync(command, turn, ct, audio);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"Sermon generation failed: {ex.GetType().Name}: {ex.Message}");
            string error = ex is OperationCanceledException
                ? "My local model timed out while choosing a verse. Try again when the GPU is free."
                : "I couldn't get a Bible verse from Qwen. Check the bot log and try again.";
            await command.ModifyOriginalResponseAsync(properties =>
            {
                properties.Content = error;
                properties.AllowedMentions = AllowedMentions.None;
            });
        }
        finally
        {
            if (entered) _gate.Release();
            if (ct.IsCancellationRequested)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await command.DeleteOriginalResponseAsync(new RequestOptions { CancelToken = cleanup.Token }); }
                catch (Exception ex) { Console.WriteLine($"Could not remove cancelled sermon acknowledgement: {ex.Message}"); }
            }
        }
    }

    private static async Task<MemoryStream?> GenerateBibleAudioAsync(string text, CancellationToken ct)
    {
        try
        {
            // Reload settings per request so changing the voice or disabling
            // speech does not require interrupting the running bot.
            return await new KokoroSpeech(KokoroSpeechSettings.Load()).GenerateAsync(text, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Console.WriteLine($"Bible reply audio unavailable; posting the text and GIF: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static Task SendReplyAsync(SocketMessage message, string text, CancellationToken ct)
        => message.Channel.SendMessageAsync(text,
            allowedMentions: AllowedMentions.None,
            messageReference: new MessageReference(message.Id, failIfNotExists: false),
            options: new RequestOptions { CancelToken = ct });

    private static string LimitReply(string reply)
    {
        if (reply.Length <= 1900)
            return reply;
        int length = char.IsHighSurrogate(reply[1896]) ? 1896 : 1897;
        return reply[..length] + "...";
    }

    public async Task StopAsync()
    {
        if (_stopped)
            return;
        _stopped = true;
        await _shutdown.CancelAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        bool entered = false;
        try
        {
            await _gate.WaitAsync(timeout.Token);
            entered = true;
            if (_modelRequested)
                await _ollama.UnloadAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Could not confirm Qwen was unloaded on shutdown: {ex.Message}");
        }
        finally
        {
            if (entered)
                _gate.Release();
            await _images.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _ollama.Dispose();
    }

    private sealed class Conversation
    {
        public List<ChatMessage> Messages { get; } = new();
        public DateTimeOffset LastUsed { get; set; }
    }
}
