using System.Globalization;
using System.Text.Json;

namespace NuttyBot;

internal sealed record FortniteShopOffer(
    string Name, int? Price, string Section, IReadOnlyList<string> Items, IReadOnlyList<string> Types,
    DateTimeOffset? InDate = null);

internal sealed record FortniteShopSnapshot(
    DateTimeOffset Date, DateTimeOffset FetchedAt, IReadOnlyList<FortniteShopOffer> Offers);

internal sealed class FortniteShopClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FortniteShopSnapshot? _cached;

    public FortniteShopClient(HttpClient? httpClient = null, TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("https://fortnite-api.com/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 32 * 1024 * 1024
        };
    }

    public async Task<FortniteShopSnapshot> GetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_cached is not null && now - _cached.FetchedAt < TimeSpan.FromMinutes(1) &&
                _cached.FetchedAt.UtcDateTime.Date == now.UtcDateTime.Date)
                return _cached;

            using var response = await _http.GetAsync("v2/shop?language=en", ct);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            _cached = Parse(json.RootElement, _timeProvider.GetUtcNow());
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static FortniteShopSnapshot Parse(JsonElement root, DateTimeOffset fetchedAt)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
            !status.TryGetInt32(out int code) || code != 200 ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String ||
            !dateElement.TryGetDateTimeOffset(out var date) ||
            !data.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Fortnite-API returned an invalid shop snapshot.");
        }

        var offers = new List<FortniteShopOffer>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Fortnite-API returned an invalid shop entry.");

            var names = new List<string>();
            var ids = new List<string>();
            var types = new List<string>();
            foreach (string field in new[] { "brItems", "tracks", "instruments", "cars", "legoKits", "beans" })
            {
                if (!entry.TryGetProperty(field, out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var item in items.EnumerateArray())
                {
                    string? name = Text(item, "name") ?? Text(item, "title");
                    if (name is not null)
                        names.Add(name);
                    if (Text(item, "id") is { } id)
                        ids.Add(id);
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("type", out var type))
                    {
                        if (type.ValueKind == JsonValueKind.String)
                            types.Add(type.GetString()!);
                        else if (Text(type, "value") is { } typeName)
                            types.Add(typeName);
                    }
                }
            }

            names = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string? bundleName = entry.TryGetProperty("bundle", out var bundle) ? Text(bundle, "name") : null;
            string nameText = bundleName ?? (names.Count > 0 ? string.Join(" + ", names) : Text(entry, "devName") ?? "Unnamed offer");
            int? price = entry.TryGetProperty("finalPrice", out var priceElement) &&
                         priceElement.ValueKind == JsonValueKind.Number && priceElement.TryGetInt32(out int value) && value >= 0
                ? value : null;
            string section = entry.TryGetProperty("layout", out var layout)
                ? Text(layout, "name") ?? Text(layout, "category") ?? "Other offers"
                : "Other offers";

            // The API can repeat the same purchasable offer in different shop tiles.
            string key = Text(entry, "offerId") ?? JsonSerializer.Serialize(new
            {
                name = nameText,
                price,
                items = ids.Order(StringComparer.Ordinal).ToArray()
            });
            if (seen.Add(key))
            {
                DateTimeOffset? inDate = entry.TryGetProperty("inDate", out var addedElement) &&
                    addedElement.ValueKind == JsonValueKind.String && addedElement.TryGetDateTimeOffset(out var added)
                        ? added : null;
                offers.Add(new FortniteShopOffer(nameText, price, section, names, types, inDate));
            }
        }
        return new FortniteShopSnapshot(date, fetchedAt, offers);
    }

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim() : null;

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }
}

internal sealed record FortniteShopListing(
    FortniteShopSnapshot Snapshot, string Query, IReadOnlyList<FortniteShopOffer> Offers,
    string Description, int DisplayedOffers, DateTimeOffset? LatestBatchDate)
{
    public string ToolSummary => JsonSerializer.Serialize(new
    {
        shopDateUtc = Snapshot.Date.ToUniversalTime(),
        fetchedAtUtc = Snapshot.FetchedAt.ToUniversalTime(),
        query = Query,
        matchingOffers = Offers.Count,
        displayedOffers = DisplayedOffers,
        latestBatchDateUtc = LatestBatchDate?.ToUniversalTime(),
        totalOffers = Snapshot.Offers.Count,
        delivery = Query.Length == 0
            ? "The bot will display a compact static panel of the most recently added shop offers, with an Open shop link for any overflow."
            : "The bot will display a compact static panel of matching current shop offers, with an Open shop link for any overflow."
    });

    public static FortniteShopListing Create(FortniteShopSnapshot snapshot, string? query)
    {
        query = (query ?? "").Trim();
        if (query.Length > 100)
            throw new ArgumentException("Shop searches must be 100 characters or less.");
        string typeQuery = query.ToLowerInvariant() switch
        {
            "skin" or "skins" or "outfits" => "outfit",
            "emotes" => "emote",
            "pickaxes" => "pickaxe",
            _ => query
        };
        var matches = snapshot.Offers.Where(offer => query.Length == 0 ||
            offer.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            offer.Section.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            offer.Items.Any(name => name.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
            offer.Types.Any(type => type.Equals(typeQuery, StringComparison.OrdinalIgnoreCase))).ToArray();

        DateTimeOffset? latestBatchDate = null;
        if (query.Length == 0)
        {
            latestBatchDate = matches.Max(offer => offer.InDate);
            if (latestBatchDate is not null)
                matches = matches.Where(offer => offer.InDate == latestBatchDate).ToArray();
        }

        var description = new System.Text.StringBuilder();
        if (query.Length == 0 && matches.Length > 0 && latestBatchDate is null)
            description.AppendLine("Addition dates are unavailable; showing current shop offers instead.\n");
        int displayed = 0;
        foreach (var offer in matches.OrderByDescending(offer => offer.InDate))
        {
            if (displayed >= 12)
                break;
            string price = offer.Price is { } amount
                ? amount.ToString("N0", CultureInfo.InvariantCulture) + " V-Bucks" : "price unavailable";
            string line = $"- **{Escape(Shorten(offer.Name, 200))}** - {price}";
            if (offer.Items.Count > 0 && !offer.Name.Equals(string.Join(" + ", offer.Items), StringComparison.Ordinal))
                line += "\n  Includes: " + Escape(Shorten(string.Join(", ", offer.Items), 500));
            if (description.Length + line.Length + 2 > 3300)
                break;
            description.AppendLine(line).AppendLine();
            displayed++;
        }
        if (matches.Length == 0)
            description.Append(query.Length == 0 ? "The API returned an empty shop." : $"No offers matched **{Escape(query)}** in this API snapshot.");
        else if (displayed < matches.Length)
            description.Append($"Showing {displayed} of {matches.Length} offers. Use **Open shop** to see the rest.");
        return new FortniteShopListing(snapshot, query, matches, description.ToString().TrimEnd(), displayed, latestBatchDate);
    }

    private static string Shorten(string text, int limit)
    {
        if (text.Length <= limit)
            return text;
        int length = limit - 3;
        if (char.IsHighSurrogate(text[length - 1]))
            length--;
        return text[..length] + "...";
    }

    internal static string Escape(string text)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        foreach (string symbol in new[] { "\\", "*", "_", "`", "~", "|", "[", "]", "<", ">" })
            text = text.Replace(symbol, "\\" + symbol, StringComparison.Ordinal);
        return text;
    }
}
