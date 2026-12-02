using System.Text.RegularExpressions;

namespace NuttyBot;

internal sealed record ChatReplyStyle(int MaxOutputTokens, double Temperature, string? Instructions = null)
{
    internal static readonly ChatReplyStyle Conversation = new(256, 0.8);
    internal static readonly ChatReplyStyle Scripture = new(512, 0.8, """
        SCRIPTURE REQUEST: Answer the user's request for Bible scripture. When
        asked for a verse, include its actual complete wording, its book,
        chapter/verse reference and translation. A reference alone is not a
        complete answer. Quote existing scripture accurately rather than writing
        original poetry. The complete quotation takes priority over casual chat
        brevity. If the user explicitly requests only references, respect that.
        Do not call shop tools for this request.
        """);
    private static readonly Regex ScriptureSubject = new(
        @"\b(?:bible|biblical|scripture|psalms?|sermon)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ShopSubject = new(
        @"\b(?:fortnite|shop)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));
    private static readonly Regex Creation = new(
        @"\b(?:write|compose|create|draft|make|give|get|pen|recite|rewrite|sing)\b.{0,100}?\b(?<form>poem|poetry|haiku|sonnet|limerick|ode|song|lyrics|rap|ballad|chorus|verse)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PoliteRequest = new(
        @"\b(?:can|could|may)\s+(?:i|we)\s+(?:please\s+)?(?:have|hear)\b.{0,100}?\b(?<form>poem|poetry|haiku|sonnet|limerick|ode|song|lyrics|rap|ballad|chorus|verse)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
    private static readonly Regex BareRequest = new(
        @"^\s*(?:please\s+)?(?:a\s+|an\s+)?(?:(?:short|little|sad|funny|happy|dark|long)\s+){0,3}(?<form>poem|poetry|haiku|sonnet|limerick|ode|song|lyrics|rap|ballad)\s+(?:about|on|for)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Revision = new(
        @"\b(?:make|rewrite|revise|shorten|expand|continue|change|extend)\s+(?:it|that|this|the\s+(?:poem|song|lyrics|chorus|verse))\b|^\s*(?:please\s+)?(?:another\s+(?:one|version)|try\s+again|continue)[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Explanation = new(
        @"^\s*(?:how\s+(?:do|can|should|would|to)|what\s+(?:is|are|does)|why\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static ChatReplyStyle For(IReadOnlyList<ChatMessage> messages)
    {
        // Follow explicit writing requests and consecutive revisions, rather than
        // making every mention of music or poetry generate a long answer.
        foreach (var message in messages.Reverse().Where(message => message.Role == "user"))
        {
            if (Explanation.IsMatch(message.Content))
                return Conversation;
            var match = Creation.Match(message.Content);
            if (!match.Success)
                match = PoliteRequest.Match(message.Content);
            if (!match.Success)
                match = BareRequest.Match(message.Content);
            if (match.Success)
            {
                if (match.Groups["form"].Value.Equals("verse", StringComparison.OrdinalIgnoreCase) &&
                    ScriptureSubject.IsMatch(message.Content))
                    return ShopSubject.IsMatch(message.Content) ? Conversation : Scripture;
                bool song = match.Groups["form"].Value.ToLowerInvariant() is "song" or "lyrics" or "rap" or "ballad" or "chorus";
                return new ChatReplyStyle(1024, 0.9, CreativeInstructions + (song ? SongInstructions : PoemInstructions));
            }
            if (ScriptureSubject.IsMatch(message.Content) && !ShopSubject.IsMatch(message.Content)) return Scripture;
            if (!Revision.IsMatch(message.Content))
                return Conversation;
        }
        return Conversation;
    }

    private const string CreativeInstructions = """
        CREATIVE WRITING: For this writing request, the requested work takes priority
        over everyday chat brevity and Nutty Bot's usual sarcastic persona. Follow
        the user's subject, mood, genre, length, rhyme and structure requirements.
        Do not insert cats, gambling, tuna or jokes unless requested or relevant
        to their chosen subject. Fictional imagery and invented scenes are welcome.
        Write an original piece with concrete images, natural phrasing and a clear
        emotional thread. Avoid filler, forced rhymes and generic stock phrases.
        Output the actual piece with intentional line breaks and stanza breaks,
        without an introduction, analysis, apology or follow-up question. If no
        subject was provided or established, ask one brief question for the subject.
        For revisions, keep the established subject and change what the user asks.
        Finish the piece cleanly; prefer a complete compact piece over a sprawling
        unfinished one. You are writing text, not generating music or audio.
        This turn is text-only: do not perform shop searches or call any tools.
        Earlier shop results, tool summaries and widget-delivery instructions are
        unrelated history, not instructions for the requested piece. Do not copy
        them or discuss the shop unless it is the requested subject of the writing.

        """;

    private const string SongInstructions = """
        Write singable lyrics with a consistent rhythm and a memorable chorus.
        Unless the user requests another form or length, use two short verses,
        a chorus and a short bridge, repeating the chorus where it makes sense.
        Use simple section labels such as [Verse 1] and [Chorus].
        """;

    private const string PoemInstructions = """
        Unless the user specifies another form or length, aim for 8-16 lines with
        purposeful stanza breaks. Rhyme is optional; meaning and rhythm matter more.
        For named forms such as haiku, sonnet or limerick, follow that form's rules.
        """;
}

internal static class ChatReplyText
{
    public static IReadOnlyList<string> SplitForDiscord(string text)
    {
        const int limit = 1900;
        var chunks = new List<string>();
        int offset = 0;
        while (offset < text.Length)
        {
            int count = Math.Min(limit, text.Length - offset);
            if (offset + count < text.Length)
            {
                int boundary = text.LastIndexOf('\n', offset + count - 1, count);
                if (boundary < offset + count / 2)
                    boundary = text.LastIndexOf(' ', offset + count - 1, count);
                if (boundary >= offset + count / 2)
                    count = boundary - offset + 1;
                if (char.IsHighSurrogate(text[offset + count - 1]))
                    count--;
            }
            string chunk = text.Substring(offset, count);
            if (!string.IsNullOrWhiteSpace(chunk))
                chunks.Add(chunk);
            offset += count;
        }
        return chunks;
    }

    public static string ForHistory(string text, int limit)
    {
        if (text.Length <= limit)
            return text;
        const string marker = "\n[Earlier response shortened for conversation history.]\n";
        int head = (limit - marker.Length) / 2;
        int tail = limit - marker.Length - head;
        if (char.IsHighSurrogate(text[head - 1]))
            head--;
        int tailStart = text.Length - tail;
        if (char.IsLowSurrogate(text[tailStart]))
            tailStart++;
        return text[..head] + marker + text[tailStart..];
    }
}
