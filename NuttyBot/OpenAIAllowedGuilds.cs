namespace NuttyBot;

internal static class OpenAIAllowedGuilds
{
    // Add one Discord server ID per line, including the trailing comma.
    // Rebuild and restart Nutty Bot after editing. An empty list disables OpenAI everywhere.
    private static readonly HashSet<ulong> GuildIds =
    [
        472949270857777152, // Nutty
        901550346785128458, // xo
        150436633748045824, // reign_of_prophecy
        994744535315906591, // jwdh
        215870536410988544, // dan
        // 123456789012345678, // New server
    ];

    public static bool Contains(ulong guildId) => GuildIds.Contains(guildId);
}
