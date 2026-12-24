using System.Text.RegularExpressions;

namespace NuttyBot;

internal sealed class SermonChat(IChatClient model, Random? random = null)
{
    internal const string CommandName = "sermon";
    private static readonly Regex TranslationLabel = new(
        @"^[ \t]*\([ \t]*KJV[ \t]*\)[ \t]*(?:\r?\n|$)|[ \t]*\([ \t]*KJV[ \t]*\)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));
    private readonly Random _random = random ?? Random.Shared;
    private int _lastBook = -1;

    public async Task<ChatTurn> ReplyAsync(CancellationToken ct, string? safetyIdentifier = null)
    {
        // Select a book in code for variety across all 66 books. The model supplies
        // the verse itself; no verse text or stock responses are stored here.
        int selected = _random.Next(BibleVerseReply.Books.Length - (_lastBook >= 0 ? 1 : 0));
        if (_lastBook >= 0 && selected >= _lastBook) selected++;
        string book = BibleVerseReply.Books[selected];
        string text = await model.ReplyAsync(
        [
            new("system", BibleVerseReply.Instructions + "\n\n" +
                "You are providing a single authentic Bible verse. Choose a verse you can recall accurately " +
                "from the requested book, using the King James Version. Output its full book/chapter/verse reference " +
                "on one line, then the verse text on the next line. For this sermon, do not display the translation " +
                "name or a (KJV) label. No introduction, sermon, commentary, cat persona or gambling references. " +
                "If you cannot recall a genuine verse, say so without inventing one."),
            new("user", $"Book: {book}\nGive one genuine verse from this book. Choose a fresh selection.",
                SafetyIdentifier: safetyIdentifier)
        ], ct, new ChatReplyStyle(512, 0.8));
        var turn = BibleVerseReply.Parse(TranslationLabel.Replace(text, ""));
        if (!turn.ContainsBibleVerse || !BibleVerseReply.HasReferenceTo(turn.Text, book))
            throw new InvalidOperationException("The model did not return a Bible verse with the requested book reference.");
        string formatted = BibleVerseReply.FormatSermon(turn.Text);
        _lastBook = selected;
        return turn with { Text = formatted, HistoryText = formatted };
    }
}
