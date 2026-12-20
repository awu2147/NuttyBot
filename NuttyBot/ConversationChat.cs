namespace NuttyBot;

internal sealed record ChatTurn(string Text, string HistoryText, bool ContainsBibleVerse = false,
    GeneratedChatImage? GeneratedImage = null);

internal sealed class ConversationChat(IChatClient model)
{
    public async Task<ChatTurn> ReplyAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct, string? safetyIdentifier = null)
    {
        if (ImageGenerationRequest.IsRequested(messages))
        {
            if (model is not IImageChatClient { ImageGenerationEnabled: true } images)
                return Failure("Image generation is disabled. Enable it with the OpenAI chat provider in the bot's configuration.");
            var response = await images.ReplyWithImageAsync(messages, safetyIdentifier, ct);
            string text = response.Content.Length > 0 ? response.Content : "Here you go.";
            string imageHistory = response.GeneratedImage is null ? text :
                text + "\n[Generated a new image for this request. Image data is not retained for editing.]";
            return new ChatTurn(text, imageHistory, GeneratedImage: response.GeneratedImage);
        }
        var style = ChatReplyStyle.For(messages);
        messages = BibleVerseReply.Configure(messages);
        if (style.Instructions is not null)
        {
            var configured = messages.ToList();
            // Keep task instructions with the personality, before the conversation.
            configured.Insert(configured.Count > 0 && configured[0].Role == "system" ? 1 : 0,
                new ChatMessage("system", style.Instructions));
            messages = configured;
        }
        string reply = await model.ReplyAsync(messages, ct, style);
        return await CompleteTextAsync(messages, reply, style, ct);
    }

    private async Task<ChatTurn> CompleteTextAsync(IReadOnlyList<ChatMessage> messages, string raw, ChatReplyStyle style, CancellationToken ct)
    {
        if (!BibleVerseReply.NeedsCompletion(raw, messages, style)) return BibleVerseReply.Parse(raw);

        Console.WriteLine("Bible reply contained only a reference; asking the model once for the missing verse text.");
        var correction = messages.ToList();
        correction.Add(new ChatMessage("assistant", BibleVerseReply.Parse(raw).Text));
        correction.Add(new ChatMessage("system", "Your last answer contained only a Bible reference and omitted the verse. " +
            "Complete the user's request with the full actual verse wording for that reference. " +
            "Include the quotation and reference, using the translation already named, or name the one you use. " +
            "Preserve any requested explanation or writing format. Never invent scripture. " +
            "If you cannot recall its wording, say so plainly rather than repeating just the reference. " +
            "Append [[BIBLE_VERSE]] only if your answer actually includes verse text."));
        string completed = await model.ReplyAsync(correction, ct,
            new ChatReplyStyle(Math.Max(512, style.MaxOutputTokens), 0.5));
        if (BibleVerseReply.IsReferenceOnly(completed))
            return Failure("I couldn't recall the full wording of that verse. Try asking for another one.");
        return BibleVerseReply.Parse(completed);
    }

    private static ChatTurn Failure(string text) => new(text, text);
}
