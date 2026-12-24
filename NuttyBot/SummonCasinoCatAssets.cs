using System.Globalization;

namespace NuttyBot;

internal sealed record SummonCasinoCatAsset(FileStream? Image, string FileName, string Caption) : IDisposable
{
    public void Dispose() => Image?.Dispose();
}

internal sealed class SummonCasinoCatAssets(string assetsDirectory, ulong guildId)
{
    public const string MessagesFileName = "messages.txt";
    private readonly string _directory = Path.Combine(assetsDirectory, "Summons", guildId.ToString(CultureInfo.InvariantCulture));
    public bool IsConfigured => Directory.Exists(_directory);

    public static SummonCasinoCatAssets ForGuild(ulong guildId) =>
        new(FindDirectory(AppContext.BaseDirectory), guildId);

    public static string FindDirectory(string applicationDirectory)
    {
        // Prefer the editable project Assets while running a development build.
        // A deployed bot uses the Assets copied beside its executable instead.
        DirectoryInfo? current = new(applicationDirectory);
        for (int depth = 0; current is not null && depth <= 3; depth++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "NuttyBot.csproj")))
                return Path.Combine(current.FullName, "Assets");
        }
        return Path.Combine(applicationDirectory, "Assets");
    }

    public SummonCasinoCatAsset? Open(long number)
    {
        string name = number.ToString(CultureInfo.InvariantCulture) + ".png";
        FileStream? image = null;
        try
        {
            image = new FileStream(Path.Combine(_directory, name), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        try
        {
            string caption = ReadCaption(number);
            return image is null && caption.Length == 0 ? null : new SummonCasinoCatAsset(image, name, caption);
        }
        catch { image?.Dispose(); throw; }
    }

    private string ReadCaption(long number)
    {
        string[] lines;
        try { lines = File.ReadAllLines(Path.Combine(_directory, MessagesFileName)); }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }

        string caption = "";
        foreach (string line in lines)
        {
            int colon = line.IndexOf(':');
            if (colon >= 0 && long.TryParse(line.AsSpan(0, colon).Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out long key) && key == number)
                caption = line[(colon + 1)..].Trim();
        }
        return caption;
    }

    public static string BuildMessage(ulong? userId, string caption)
    {
        string text = caption;
        if (userId is { } id)
            text = caption.Length == 0 ? $"<@{id}>" : $"<@{id}> {caption}";
        if (text.Length <= 2000) return text;
        int end = char.IsHighSurrogate(text[1996]) ? 1996 : 1997;
        return text[..end] + "...";
    }
}
