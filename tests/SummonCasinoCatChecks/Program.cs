using NuttyBot;
using System.Globalization;

var checks = new (string Name, Action Run)[]
{
    ("Each guild sees only its own numbered images and messages", CheckGuildIsolation),
    ("Missing images and missing/blank text do nothing", CheckMissingImage),
    ("A text entry without an image can be sent with or without a target", CheckTextOnly),
    ("An omitted target adds no tag or extra whitespace", CheckOptionalTarget),
    ("Image numbers map to files and captions preserve Unicode and colons", CheckNumberedAssets),
    ("Captions and image files are re-read on the next summon", CheckLiveEdits),
    ("Missing or blank captions produce just the target mention", CheckMissingCaption),
    ("Messages fit Discord without splitting an emoji", CheckMessageLimit),
    ("Development assets and deployed assets resolve independently of the working directory", CheckDirectories)
};
foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"All {checks.Length} summon checks passed. No Discord connection or notifications were sent.");

static void CheckGuildIsolation()
{
    using var fixture = new Fixture();
    var other = new SummonCasinoCatAssets(fixture.AssetsRoot, 901550346785128458);
    File.WriteAllText(Path.Combine(fixture.AssetsRoot, "messages.txt"), "1: Old shared text");
    File.WriteAllBytes(Path.Combine(fixture.AssetsRoot, "1.png"), [99]);
    File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"), "1: One\n2: Two\n3: Three\n4: Four");
    File.WriteAllBytes(Path.Combine(fixture.Root, "1.png"), [1]);
    File.WriteAllBytes(Path.Combine(fixture.Root, "2.png"), [2]);
    Require(fixture.Assets.IsConfigured && !other.IsConfigured, "Only configured servers register the command");
    for (int i = 1; i <= 4; i++)
    {
        using var entry = fixture.Assets.Open(i);
        Require(entry is { Caption.Length: > 0 } && (entry.Image is not null) == (i <= 2), "Nutty keeps all four entries");
        Require(other.Open(i) is null, "Unconfigured guild cannot use Nutty or legacy files");
    }
    string folder = Path.Combine(fixture.AssetsRoot, "Summons", "901550346785128458");
    Directory.CreateDirectory(folder);
    Require(other.IsConfigured && other.Open(1) is null, "An empty server folder never falls back");
    File.WriteAllText(Path.Combine(folder, "messages.txt"), "1: Other server");
    File.WriteAllBytes(Path.Combine(folder, "2.png"), [42]);
    using var first = other.Open(1);
    using var second = other.Open(2);
    Require(first is { Image: null, Caption: "Other server" }, "No cross-server image fallback");
    Require(second is { Caption: "" } && second.Image?.ReadByte() == 42, "No cross-server caption fallback");
    Require(other.Open(3) is null && other.Open(4) is null, "Missing text stays private to Nutty");
}

static void CheckMissingImage()
{
    using var fixture = new Fixture();
    Require(fixture.Assets.Open(404) is null, "No content means no post, even if a user was selected");
    File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"), "404:   \n405: Some other entry");
    Require(fixture.Assets.Open(404) is null, "Blank text without an image is also silent");
    Require(new SummonCasinoCatAssets(Path.Combine(fixture.Root, "absent"), 123).Open(1) is null, "Missing Assets directory is also silent");
}

static void CheckTextOnly()
{
    using var fixture = new Fixture();
    File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"), "7: Just a message: no image needed.");
    using var asset = fixture.Assets.Open(7);
    Require(asset is { Image: null, Caption: "Just a message: no image needed." }, "Text-only entries are available");
    Require(SummonCasinoCatAssets.BuildMessage(null, asset!.Caption) == "Just a message: no image needed.", "Text-only post with no tag");
    Require(SummonCasinoCatAssets.BuildMessage(123, asset.Caption) == "<@123> Just a message: no image needed.", "Text-only post with the chosen tag");
}

static void CheckOptionalTarget()
{
    using var fixture = new Fixture();
    File.WriteAllBytes(Path.Combine(fixture.Root, "1.png"), [1]);
    using var imageOnly = fixture.Assets.Open(1)!;
    Require(imageOnly.Image is not null && SummonCasinoCatAssets.BuildMessage(null, imageOnly.Caption) == "", "An image can have no tag or caption");
    File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"), "1: Just the caption");
    using var withCaption = fixture.Assets.Open(1)!;
    Require(withCaption.Image is not null && SummonCasinoCatAssets.BuildMessage(null, withCaption.Caption) == "Just the caption", "Image and caption without a tag");
}

static void CheckNumberedAssets()
{
    using var fixture = new Fixture();
    File.WriteAllBytes(Path.Combine(fixture.Root, "1.png"), [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(fixture.Root, "2.png"), [4, 5, 6]);
    File.WriteAllBytes(Path.Combine(fixture.Root, "-3.png"), [7]);
    File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"),
        "# Editable captions\ninvalid entry\nother: ignored\n1: Earlier entry\n2: Banana time! 🍌\n 1 : Ready: https://example.com/a:b\n-3: Negative number\n");
    using var first = fixture.Assets.Open(1)!;
    using var second = fixture.Assets.Open(2)!;
    using var negative = fixture.Assets.Open(-3)!;
    Require(first.FileName == "1.png" && first.Image!.ReadByte() == 1 && second.Image!.ReadByte() == 4, "Correct image selection");
    Require(first.Caption == "Ready: https://example.com/a:b", "Split only the first colon and use the last matching entry");
    Require(second.Caption == "Banana time! 🍌" && negative.Caption == "Negative number", "Unicode and integer keys preserved");
    Require(SummonCasinoCatAssets.BuildMessage(123, second.Caption) == "<@123> Banana time! 🍌", "Caption follows the selected user's tag");
    CultureInfo previous = CultureInfo.CurrentCulture;
    try
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
        using var invariant = fixture.Assets.Open(1)!;
        Require(invariant.FileName == "1.png", "Numeric filenames are invariant across machine locales");
    }
    finally { CultureInfo.CurrentCulture = previous; }
}

static void CheckLiveEdits()
{
    using var fixture = new Fixture();
    string image = Path.Combine(fixture.Root, "1.png");
    string captions = Path.Combine(fixture.Root, "messages.txt");
    File.WriteAllBytes(image, [10]);
    File.WriteAllText(captions, "1: Original");
    using (var first = fixture.Assets.Open(1)!) Require(first.Caption == "Original" && first.Image!.ReadByte() == 10, "Initial content");
    File.WriteAllText(captions, "1: Updated");
    File.WriteAllBytes(image, [20]);
    using var updated = fixture.Assets.Open(1)!;
    Require(updated.Caption == "Updated" && updated.Image!.ReadByte() == 20, "No stale asset or caption cache");
}

static void CheckMissingCaption()
{
    using var fixture = new Fixture();
    File.WriteAllBytes(Path.Combine(fixture.Root, "1.png"), [1]);
    foreach (string? text in new string?[] { null, "2: Some other image", "1:   " })
    {
        if (text is not null) File.WriteAllText(Path.Combine(fixture.Root, "messages.txt"), text);
        using var asset = fixture.Assets.Open(1)!;
        Require(asset.Caption == "" && SummonCasinoCatAssets.BuildMessage(456, asset.Caption) == "<@456>", "Missing/blank caption still sends the selected image and tag");
    }
}

static void CheckMessageLimit()
{
    string caption = string.Concat(Enumerable.Repeat("🍌", 1200));
    foreach (ulong? id in new ulong?[] { null, 1UL, 12UL, ulong.MaxValue })
    {
        string message = SummonCasinoCatAssets.BuildMessage(id, caption);
        Require((id is null || message.StartsWith($"<@{id}> ")) && message.Length <= 2000 && message.EndsWith("..."), "Respect Discord's message limit with and without a tag");
        for (int i = 0; i < message.Length; i++)
        {
            if (char.IsHighSurrogate(message[i]))
                Require(++i < message.Length && char.IsLowSurrogate(message[i]), "Emoji must remain intact");
            else Require(!char.IsLowSurrogate(message[i]), "No unpaired low surrogate");
        }
    }
}

static void CheckDirectories()
{
    using var fixture = new Fixture();
    string project = Path.Combine(fixture.Root, "Project");
    string debug = Path.Combine(project, "bin", "Debug", "net10.0");
    Directory.CreateDirectory(debug);
    File.WriteAllText(Path.Combine(project, "NuttyBot.csproj"), "<Project />");
    Require(SummonCasinoCatAssets.FindDirectory(debug) == Path.Combine(project, "Assets"), "Development build uses editable source assets");
    string deployed = Path.Combine(fixture.Root, "Deployed");
    Require(SummonCasinoCatAssets.FindDirectory(deployed) == Path.Combine(deployed, "Assets"), "Deployment uses assets beside its executable");
}

static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class Fixture : IDisposable
{
    private readonly string _parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NuttyBotSummonChecks"));
    public string AssetsRoot { get; }
    public string Root { get; }
    public SummonCasinoCatAssets Assets { get; }
    public Fixture()
    {
        AssetsRoot = Path.Combine(_parent, Guid.NewGuid().ToString("N"));
        Root = Path.Combine(AssetsRoot, "Summons", "472949270857777152");
        Directory.CreateDirectory(Root);
        Assets = new SummonCasinoCatAssets(AssetsRoot, 472949270857777152);
    }
    public void Dispose()
    {
        string resolved = Path.GetFullPath(AssetsRoot);
        if (Path.GetDirectoryName(resolved) != _parent || !Guid.TryParseExact(Path.GetFileName(resolved), "N", out _))
            throw new InvalidOperationException("Refusing to delete outside the owned test fixture.");
        Directory.Delete(resolved, recursive: true);
    }
}
