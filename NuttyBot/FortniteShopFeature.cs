using Discord;
using Discord.Net;
using Discord.WebSocket;
using System.Globalization;

namespace NuttyBot;

internal sealed class FortniteShopFeature : IDisposable
{
    // Still routed so buttons on messages sent by older versions can be retired.
    internal const string ButtonPrefix = "fortniteshop:";
    internal FortniteShopClient Client { get; } = new();

    public Task SendAsync(SocketMessage request, string intro, FortniteShopListing listing, CancellationToken ct)
        => request.Channel.SendMessageAsync(intro,
            embed: BuildEmbed(listing), components: BuildLink(),
            allowedMentions: AllowedMentions.None,
            messageReference: new MessageReference(request.Id, failIfNotExists: false),
            options: new RequestOptions { CancelToken = ct });

    public async Task HandleButtonAsync(SocketMessageComponent component)
    {
        // Acknowledge legacy buttons immediately. New widgets have only a URL
        // button, which never creates a component interaction with the bot.
        try
        {
            await component.DeferAsync();
        }
        catch (TimeoutException)
        {
            await component.Message.ModifyAsync(RetireWidget);
            return;
        }
        catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.UnknownInteraction)
        {
            await component.Message.ModifyAsync(RetireWidget);
            return;
        }
        await component.ModifyOriginalResponseAsync(RetireWidget);
    }

    private static void RetireWidget(MessageProperties properties)
    {
        properties.Content = "This older shop widget has been replaced. Tag me for the latest shop additions.";
        properties.Embeds = Array.Empty<Embed>();
        properties.Components = BuildLink();
        properties.AllowedMentions = AllowedMentions.None;
    }

    private static Embed BuildEmbed(FortniteShopListing listing)
    {
        string description = listing.Description;
        if (listing.Snapshot.Date.UtcDateTime.Date < listing.Snapshot.FetchedAt.UtcDateTime.Date)
            description = "**The API is reporting an older shop snapshot; availability may have changed.**\n\n" + description;
        var embed = new EmbedBuilder()
            .WithTitle(listing.LatestBatchDate is not null ? "Fortnite - latest shop additions" : "Fortnite item shop")
            .WithUrl("https://www.fortnite.com/item-shop")
            .WithColor(new Color(0x7B68EE))
            .WithDescription(description)
            .AddField("API shop date (UTC)", FormatDate(listing.Snapshot.Date), true)
            .AddField("Checked (UTC)", FormatDate(listing.Snapshot.FetchedAt), true)
            .WithFooter($"Fortnite-API | Showing {listing.DisplayedOffers} of {listing.Offers.Count} offers");
        if (listing.LatestBatchDate is { } addedAt)
            embed.AddField("Added to shop (UTC)", FormatDate(addedAt), true);
        if (listing.Query.Length > 0)
            embed.AddField("Search", FortniteShopListing.Escape(listing.Query));
        return embed.Build();
    }

    private static string FormatDate(DateTimeOffset date)
        => date.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static MessageComponent BuildLink()
        => new ComponentBuilder().WithButton("Open shop", style: ButtonStyle.Link,
            url: "https://www.fortnite.com/item-shop").Build();

    public void Dispose() => Client.Dispose();
}
