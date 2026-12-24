using Discord;
using Discord.Net;
using Discord.WebSocket;

namespace NuttyBot;

internal static class SummonCasinoCatFeature
{
    internal const string CommandName = "summoncasinocat";

    public static SlashCommandBuilder CreateCommand() => new SlashCommandBuilder()
        .WithName(CommandName)
        .WithDescription("Send a Casino Cat message or image")
        // Discord requires mandatory options before optional options.
        .AddOption("image", ApplicationCommandOptionType.Integer, "Image/message number for this server", isRequired: true)
        .AddOption("user", ApplicationCommandOptionType.User, "Optional person to tag", isRequired: false);

    public static async Task HandleAsync(SocketSlashCommand command)
    {
        if (command.GuildId is not { } guildId)
        {
            await command.RespondAsync("Use this command in a server channel.", ephemeral: true);
            return;
        }
        var target = command.Data.Options.FirstOrDefault(option => option.Name == "user")?.Value as IUser;
        if (command.Data.Options.FirstOrDefault(option => option.Name == "image")?.Value is not long number)
        {
            await command.RespondAsync("Choose an image/message number.", ephemeral: true);
            return;
        }

        // Acknowledge privately within Discord's three-second deadline. Send
        // the public result as a regular bot message so it has no command-user header.
        await command.DeferAsync(ephemeral: true);
        try
        {
            // Use the invoking guild even if Discord still shows an old command registration.
            var assets = SummonCasinoCatAssets.ForGuild(guildId);
            using var asset = assets.Open(number);
            // If neither an image nor nonempty text exists, do nothing publicly.
            if (asset is not null)
            {
                string text = SummonCasinoCatAssets.BuildMessage(target?.Id, asset.Caption);
                var mentions = target is null
                    ? AllowedMentions.None
                    : new AllowedMentions(null) { UserIds = [target.Id], MentionRepliedUser = false };
                if (asset.Image is { } image)
                    await command.Channel.SendFileAsync(image, asset.FileName, text: text, allowedMentions: mentions);
                else
                    await command.Channel.SendMessageAsync(text, allowedMentions: mentions);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Casino Cat summon failed: {ex.GetType().Name}: {ex.Message}");
            string error = ex is HttpException { DiscordCode: DiscordErrorCode.MissingPermissions }
                ? "I need Send Messages and Attach Files permissions in this channel to summon Casino Cat."
                : "I couldn't send Casino Cat. Check the bot log and try again.";
            await command.ModifyOriginalResponseAsync(properties =>
            {
                properties.Content = error;
                properties.AllowedMentions = AllowedMentions.None;
            });
            return;
        }

        // The summon is posted, or no content existed. Failure to remove
        // the private acknowledgement must not turn either case into a public error.
        try
        {
            await command.DeleteOriginalResponseAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Could not remove private summon acknowledgement: {ex.Message}");
        }
    }
}
