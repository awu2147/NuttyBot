using System.Text.RegularExpressions;

namespace NuttyBot;

internal static class BibleVerseReply
{
    internal const string Marker = "[[BIBLE_VERSE]]";
    internal const string Instructions = """
        BIBLE VERSE DELIVERY: Decide from your actual answer, not just words in
        the question. If your reply includes a quotation or paraphrase of a
        Bible verse, append [[BIBLE_VERSE]] on a final line. This is private
        delivery metadata for attaching an image, not part of the public reply.
        Apply this to direct requests, scripture references, indirect requests
        for comfort or wisdom, follow-ups, explanations and creative writing
        that actually include scripture. Do not flag general discussion of
        religion, a reference alone, refusals, or an original poem/song with no
        Bible quotation. Never invent a verse or its reference. Include the
        book, chapter, verse and translation AND the actual verse text when
        quoting scripture. A reference such as John 3:16 NIV is not the verse
        itself. Never omit the quotation to satisfy everyday chat brevity.
        Preserve the complete verse wording.
        """;

    internal static readonly string[] Books =
    [
        "Genesis", "Exodus", "Leviticus", "Numbers", "Deuteronomy", "Joshua", "Judges", "Ruth",
        "1 Samuel", "2 Samuel", "1 Kings", "2 Kings", "1 Chronicles", "2 Chronicles", "Ezra", "Nehemiah",
        "Esther", "Job", "Psalms", "Proverbs", "Ecclesiastes", "Song of Solomon", "Isaiah", "Jeremiah",
        "Lamentations", "Ezekiel", "Daniel", "Hosea", "Joel", "Amos", "Obadiah", "Jonah", "Micah",
        "Nahum", "Habakkuk", "Zephaniah", "Haggai", "Zechariah", "Malachi", "Matthew", "Mark", "Luke",
        "John", "Acts", "Romans", "1 Corinthians", "2 Corinthians", "Galatians", "Ephesians", "Philippians",
        "Colossians", "1 Thessalonians", "2 Thessalonians", "1 Timothy", "2 Timothy", "Titus", "Philemon",
        "Hebrews", "James", "1 Peter", "2 Peter", "1 John", "2 John", "3 John", "Jude", "Revelation"
    ];
    private static readonly Regex Metadata = new(@"\[\[\s*BIBLE_VERSE\s*\]\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly string BookNames = string.Join("|", Books.Concat(
        ["Psalm", "Song of Songs", "Ps", "Prov", "Matt", "Rom", "Phil", "Rev"])
        .OrderByDescending(book => book.Length).Select(book => Regex.Escape(book).Replace(@"\ ", @"\s*")));
    private static readonly string ReferencePattern = @"\b(?<book>" + BookNames + @")\.?[ \t]+\d{1,3}:\d{1,3}(?:[ \t]*[-\u2013][ \t]*\d{1,3})?\b";
    private static readonly Regex Reference = new(ReferencePattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ReferenceLine = new(@"^[ \t*_(]*" + ReferencePattern + @"[ \t*_)\-\u2013\u2014]*(?:\(?[A-Z]{2,6}\)?)?[ \t*_)]*\r?$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Quotation = new(@"[""\u201c][^""\u201c\u201d\r\n]{3,}[""\u201d]",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TranslationNames = new(
        @"\b(?:KJV|NKJV|NIV|ESV|NLT|NASB|NRSVUE|NRSV|RSV|CSB|HCSB|ASV|WEB|YLT|AMP|NET|GNT|CEV|NABRE|NAB|DRA|DARBY|ERV|MSG|BSB|LSB|RV|ISV|King James Version|New International Version)(?:[ \t]*\d{4})?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ReferenceOnlyRequest = new(
        @"\b(?:only|just)\b.{0,40}\b(?:references?|citations?|chapter|numbers?)\b|\b(?:references?|citations?)\b.{0,30}\b(?:only|no\s+(?:text|quotations?))\b|\b(?:without|do\s+not\s+include|don't\s+include)\s+(?:the\s+)?(?:verse\s+)?(?:text|quotation|wording)\b",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IReadOnlyList<ChatMessage> Configure(IReadOnlyList<ChatMessage> messages)
    {
        var configured = messages.ToList();
        if (configured.Count > 0 && configured[0].Role == "system")
            configured[0] = configured[0] with { Content = configured[0].Content + "\n\n" + Instructions };
        else
            configured.Insert(0, new ChatMessage("system", Instructions));
        return configured;
    }

    public static ChatTurn Parse(string raw)
    {
        bool flagged = Metadata.IsMatch(raw);
        string text = Metadata.Replace(raw, "").Trim();
        if (text.Length == 0) throw new InvalidOperationException("The model returned metadata without a reply.");
        // Recover commonly formatted quotations when Qwen omits its marker.
        // A bare reference, or merely mentioning the Bible, is not sufficient.
        bool quoted = Reference.IsMatch(text) && (Quotation.IsMatch(text) ||
            (ReferenceLine.IsMatch(text) && ReferenceLine.Replace(text, "").Trim().Length > 0));
        return new ChatTurn(text, text, ContainsBibleVerse: (flagged || quoted) && !IsReferenceOnly(text));
    }

    public static bool IsReferenceOnly(string text)
    {
        text = Metadata.Replace(text, "");
        if (!Reference.IsMatch(text)) return false;
        string remainder = TranslationNames.Replace(Reference.Replace(text, ""), "");
        return remainder.Trim(' ', '\t', '\r', '\n', '*', '_', '#', '>', '`',
            '(', ')', '[', ']', '"', '\'', '\u201c', '\u201d', '\u2018', '\u2019',
            ',', ';', ':', '-', '\u2013', '\u2014', '.').Length == 0;
    }

    public static bool NeedsCompletion(string raw, IReadOnlyList<ChatMessage> messages, ChatReplyStyle style)
    {
        string prompt = messages.LastOrDefault(message => message.Role == "user")?.Content ?? "";
        return !ReferenceOnlyRequest.IsMatch(prompt) && IsReferenceOnly(raw) &&
            (Metadata.IsMatch(raw) || style == ChatReplyStyle.Scripture);
    }

    public static string FormatSermon(string text)
    {
        var reference = Reference.Match(text);
        if (!reference.Success) throw new InvalidOperationException("The sermon has no Bible reference.");
        string verse = text[(reference.Index + reference.Length)..]
            .TrimStart(' ', '\t', '\r', '\n', '*', '_', '-', '\u2013', '\u2014', ':')
            .TrimEnd(' ', '\t', '\r', '\n', '*', '_');
        if (verse.Length == 0) throw new InvalidOperationException("The sermon has no verse text.");
        bool quoted = verse.Length >= 2 && (verse[0], verse[^1]) is
            ('"', '"') or ('\u201c', '\u201d') or ('\'', '\'') or ('\u2018', '\u2019');
        if (!quoted) verse = "\"" + verse + "\"";
        return reference.Value + "\n" + verse;
    }

    public static bool HasReferenceTo(string text, string book)
    {
        string[] accepted = book switch
        {
            "Psalms" => ["Psalms", "Psalm"],
            "Song of Solomon" => ["Song of Solomon", "Song of Songs"],
            _ => [book]
        };
        return Reference.Matches(text).Any(match => accepted.Any(name =>
            Normalize(match.Groups["book"].Value).Equals(Normalize(name), StringComparison.OrdinalIgnoreCase)));
    }

    private static string Normalize(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
}
