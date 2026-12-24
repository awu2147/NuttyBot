using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NuttyBot;

// Called under MentionChat's shared gate. A Discord account has the same limits across channels and guilds.
internal sealed class OpenAIUserGuard(ChatModelSettings settings)
{
    private readonly Dictionary<ulong, Activity> _users = new();
    private const int RequestsPerMinute = 10;
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FlagWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);

    public static string Identifier(ulong id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"NuttyBot:{id}"))));

    public string? TryStart(ulong id, DateTimeOffset now, bool hasUploads = false)
    {
        if (settings.BlockedDiscordUserIds.Contains(id) ||
            (settings.AllowedDiscordUserIds is { } allowed && !allowed.Contains(id)))
            return "AI access is restricted for this account.";
        if (hasUploads && !settings.AllowImageUploads)
            return "Image uploads are disabled for this bot.";

        foreach (var key in _users.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
            _users.Remove(key);
        if (!_users.TryGetValue(id, out var user))
        {
            if (_users.Count >= 4096) return "AI chat is busy. Please try later.";
            _users[id] = user = new();
        }
        if (user.PausedUntil > now) return "AI access is temporarily paused for this account. Try again later.";
        user.Starts.RemoveAll(t => t <= now - RequestWindow);
        if (user.Starts.Count >= RequestsPerMinute)
            return $"You've reached {RequestsPerMinute} AI requests in a minute. Give it a moment.";
        user.Starts.Add(now);
        user.Expires = now + FlagWindow;
        return null;
    }

    public void RecordBlock(ulong id, DateTimeOffset now)
    {
        var user = _users[id];
        user.Blocks.RemoveAll(t => t <= now - FlagWindow);
        user.Blocks.Add(now);
        user.Expires = now + FlagWindow;
        if (user.Blocks.Count >= 3)
        {
            user.Expires = user.PausedUntil = now + Pause;
            user.Blocks.Clear();
            Console.WriteLine($"AI access paused for 30 minutes for Discord user {id}.");
        }
    }

    // A narrow local stop before downloading attachments or contacting even the moderation service.
    // This cannot classify pixels or catch all wording. Never submit known or suspected abuse imagery.
    public static bool RejectLocally(string text)
    {
        string normalized = Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"[\p{Cf}]", "")
            .Replace('_', ' ').Replace('-', ' ');
        return Regex.IsMatch(normalized,
            @"\b(csam|child\s*porn(?:ography)?|child sexual abuse (?:material|images?))\b|" +
            @"\b(?:nude|naked|sexualized|sexualised|explicit)\s+(?:images? of |photos? of )?(?:a |an )?(?:children|child|kids?|minors?|underage|(?:[1-9]|1[0-7])\s*years?\s*old)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    private sealed class Activity
    {
        public List<DateTimeOffset> Starts { get; } = [];
        public List<DateTimeOffset> Blocks { get; } = [];
        public DateTimeOffset PausedUntil { get; set; }
        public DateTimeOffset Expires { get; set; }
    }
}
