using Discord;
using Discord.Net;

namespace NuttyBot;

internal static class BibleVerseFeature
{
    public static SlashCommandBuilder CreateCommand() => new SlashCommandBuilder()
        .WithName(SermonChat.CommandName)
        .WithDescription("Share a random Bible verse from Qwen");

    public static async Task SendAsync(IMessageChannel channel, ChatTurn turn, MessageReference? reference, CancellationToken ct, Stream? audio = null)
    {
        using var image = turn.ContainsBibleVerse ? OpenImage() : null;
        var attachments = new List<FileAttachment>();
        if (image is not null) attachments.Add(new FileAttachment(image, "sermon.gif"));
        if (audio is not null) attachments.Add(new FileAttachment(audio, "sermon.wav"));
        bool first = true;
        foreach (string part in ChatReplyText.SplitForDiscord(turn.Text))
        {
            if (first && attachments.Count > 0)
            {
                try
                {
                    await channel.SendFilesAsync(attachments, text: part,
                        allowedMentions: AllowedMentions.None, messageReference: reference,
                        options: new RequestOptions { CancelToken = ct });
                    first = false;
                    continue;
                }
                catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.MissingPermissions)
                {
                    Console.WriteLine("Could not attach sermon media; sending the reply as text. Check Attach Files permission.");
                }
            }
            await channel.SendMessageAsync(part, allowedMentions: AllowedMentions.None,
                messageReference: reference, options: new RequestOptions { CancelToken = ct });
            first = false;
        }
    }

    public static async Task SendResponseAsync(IDiscordInteraction interaction, ChatTurn turn, CancellationToken ct, Stream? audio = null)
    {
        using var image = turn.ContainsBibleVerse ? OpenImage() : null;
        var parts = ChatReplyText.SplitForDiscord(turn.Text).ToArray();
        var options = new RequestOptions { CancelToken = ct };

        Task UpdateAsync(bool attachMedia) => interaction.ModifyOriginalResponseAsync(properties =>
        {
            properties.Content = parts[0];
            properties.AllowedMentions = AllowedMentions.None;
            if (attachMedia)
            {
                var attachments = new List<FileAttachment>();
                if (image is not null) attachments.Add(new FileAttachment(image, "sermon.gif"));
                if (audio is not null) attachments.Add(new FileAttachment(audio, "sermon.wav"));
                properties.Attachments = attachments;
            }
        }, options);

        try
        {
            // Editing the deferred response retains Discord's command attribution.
            await UpdateAsync(attachMedia: image is not null || audio is not null);
        }
        catch (HttpException ex) when ((image is not null || audio is not null) && ex.DiscordCode == DiscordErrorCode.MissingPermissions)
        {
            Console.WriteLine("Could not attach sermon media; sending the verse as text. Check Attach Files permission.");
            await UpdateAsync(attachMedia: false);
        }

        foreach (string part in parts.Skip(1))
            await interaction.FollowupAsync(part, ephemeral: false,
                allowedMentions: AllowedMentions.None, options: options);
    }

    private static FileStream? OpenImage()
    {
        string path = Path.Combine(SummonCasinoCatAssets.FindDirectory(AppContext.BaseDirectory), "sermon.gif");
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not load sermon.gif; sending the verse as text: {ex.Message}");
            return null;
        }
    }
}
