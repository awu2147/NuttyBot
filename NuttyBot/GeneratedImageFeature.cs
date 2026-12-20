using Discord;
using Discord.Net;
using System.Net;

namespace NuttyBot;

internal static class GeneratedImageFeature
{
    public static async Task SendAsync(IMessageChannel channel, ChatTurn turn, MessageReference reference, CancellationToken ct)
    {
        var image = turn.GeneratedImage ?? throw new InvalidOperationException("Missing generated image.");
        using var stream = new MemoryStream(image.Data, writable: false);
        var parts = ChatReplyText.SplitForDiscord(turn.Text).ToArray();
        try
        {
            await channel.SendFileAsync(stream, GeneratedChatImage.FileName, text: parts[0],
                allowedMentions: AllowedMentions.None, messageReference: reference,
                options: new RequestOptions { CancelToken = ct });
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.MissingPermissions || ex.HttpCode == HttpStatusCode.RequestEntityTooLarge)
        {
            // Never regenerate an already paid-for image because Discord rejected its upload.
            await channel.SendMessageAsync("I made the image, but Discord couldn't attach it. Check the bot's Attach Files permission and the server upload limit.",
                allowedMentions: AllowedMentions.None, messageReference: reference,
                options: new RequestOptions { CancelToken = ct });
            return;
        }
        foreach (string part in parts.Skip(1))
            await channel.SendMessageAsync(part, allowedMentions: AllowedMentions.None, messageReference: reference,
                options: new RequestOptions { CancelToken = ct });
    }
}
