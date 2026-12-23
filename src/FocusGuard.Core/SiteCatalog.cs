namespace FocusGuard.Core;

/// <summary>A well-known website, or part of one: every domain it needs, and where it starts out.</summary>
/// <param name="GroupId">An app group ("games", "videos", "social"), or null for always allowed (or blocked).</param>
public sealed record KnownSite(string Id, string Name, string? GroupId, string[] Domains, bool Blocked = false)
{
    /// <summary>Which edition of this list it came in, so PCs that already have FocusGuard get the ones added since.</summary>
    public int Since { get; init; } = 1;
}

/// <summary>
/// The websites FocusGuard knows about. They start the parent's list, so turning website rules on doesn't stop
/// homework, and adding one of these by hand brings all the domains it needs (e.g. youtu.be with youtube.com).
/// </summary>
public static class SiteCatalog
{
    private static KnownSite Always(string id, string name, params string[] domains) => new(id, name, null, domains);
    private static KnownSite In(string group, string id, string name, params string[] domains) => new(id, name, group, domains);

    /// <summary>Raise this when adding a site here, and give the new site the same number as its <see cref="KnownSite.Since"/>.</summary>
    public const int Edition = 3;

    public static IReadOnlyList<KnownSite> All { get; } = new[]
    {
        Always("google", "Google (Search, Docs, Classroom)", "google.com", "google.co.uk", "googleusercontent.com", "gstatic.com"),
        Always("bing", "Bing", "bing.com") with { Since = 2 },
        Always("microsoft", "Microsoft 365", "microsoft.com", "microsoftonline.com", "office.com", "office365.com", "live.com", "sharepoint.com", "cloud.microsoft"),
        Always("wikipedia", "Wikipedia", "wikipedia.org", "wikimedia.org"),
        Always("bbc", "BBC (Bitesize, News)", "bbc.co.uk", "bbc.com"),
        Always("khan-academy", "Khan Academy", "khanacademy.org"),
        Always("seneca", "Seneca Learning", "senecalearning.com"),
        Always("sparx", "Sparx", "sparxmaths.uk", "sparxmaths.com", "sparx-learning.com", "sparxhomework.uk"),
        Always("quizlet", "Quizlet", "quizlet.com"),
        Always("duolingo", "Duolingo", "duolingo.com"),
        Always("satchel", "Satchel One (Show My Homework)", "satchelone.com", "teamsatchel.com"),
        Always("kahoot", "Kahoot!", "kahoot.it", "kahoot.com"),
        Always("dr-frost", "Dr Frost Maths", "drfrost.org", "drfrostmaths.com"),
        Always("mathswatch", "MathsWatch", "mathswatch.co.uk", "mathswatch.com"),
        Always("tt-rock-stars", "Times Tables Rock Stars", "ttrockstars.com", "mathscircle.com"),
        Always("gov-uk", "GOV.UK", "gov.uk"),
        Always("focusguard", "FocusCollie updates", "focusguard.uk"),
        Always("focuscollie", "FocusCollie", "focuscollie.uk", "focuscollie.co.uk", "focuscollie.com") with { Since = 3 },

        // Schools use Google Sites too, but it is best known to children for "unblocked games".
        new KnownSite("google-sites", "Google Sites (often used for games)", null, new[] { "sites.google.com" }, Blocked: true),

        In("videos", "youtube", "YouTube", "youtube.com", "youtu.be", "youtubekids.com", "youtube-nocookie.com"),
        In("videos", "bbc-iplayer", "BBC iPlayer and Sounds", "bbc.co.uk/iplayer", "bbc.co.uk/sounds", "bbc.com/iplayer", "bbc.com/sounds", "bbc.com/audio"),
        In("videos", "bing-videos", "Bing videos", "bing.com/videos") with { Since = 2 },
        In("videos", "netflix", "Netflix", "netflix.com"),
        In("videos", "disney-plus", "Disney+", "disneyplus.com"),
        In("videos", "prime-video", "Prime Video", "primevideo.com"),
        In("videos", "twitch", "Twitch", "twitch.tv"),
        In("videos", "itvx", "ITVX", "itv.com"),
        In("videos", "channel-4", "Channel 4", "channel4.com"),

        In("games", "cbbc", "CBBC and CBeebies", "bbc.co.uk/cbbc", "bbc.co.uk/cbeebies", "bbc.com/cbbc", "bbc.com/cbeebies"),
        In("games", "google-games", "Google's own games", "google.com/logos", "google.co.uk/logos", "google.com/fbx", "google.co.uk/fbx", "doodles.google"),
        In("games", "roblox", "Roblox", "roblox.com"),
        In("games", "minecraft", "Minecraft", "minecraft.net"),
        In("games", "poki", "Poki", "poki.com"),
        In("games", "crazygames", "CrazyGames", "crazygames.com"),
        In("games", "coolmath", "Coolmath Games", "coolmathgames.com"),
        In("games", "friv", "Friv", "friv.com"),
        In("games", "itch", "itch.io", "itch.io", "itch.zone"),
        In("games", "xbox", "Xbox", "xbox.com"),

        In("social", "discord", "Discord", "discord.com", "discord.gg", "discordapp.com"),
        In("social", "whatsapp", "WhatsApp", "whatsapp.com"),
        In("social", "instagram", "Instagram", "instagram.com", "threads.net", "threads.com"),
        In("social", "tiktok", "TikTok", "tiktok.com"),
        In("social", "snapchat", "Snapchat", "snapchat.com"),
        In("social", "facebook", "Facebook", "facebook.com", "messenger.com"),
        In("social", "x", "X (Twitter)", "x.com", "twitter.com"),
        In("social", "reddit", "Reddit", "reddit.com", "redd.it"),
    };

    /// <summary>
    /// Sites that show other sites inside themselves. They stay blocked even when unlisted sites are allowed, unless
    /// a parent lists them, because one of these would open everything else.
    /// </summary>
    public static IReadOnlyList<string> WaysRound { get; } = new[]
    {
        "translate.goog", "croxyproxy.com", "croxyproxy.rocks", "croxy.network", "proxysite.com", "proxyium.com", "blockaway.net",
        "hidester.com", "kproxy.com", "4everproxy.com", "hide.me", "proxfree.com", "filterbypass.me", "unblockit.pro", "genmirror.com",
        "browserling.com", "rammerhead.org", "web.archive.org",
    };

    public static KnownSite? Find(string host) => All.FirstOrDefault(s => s.Domains.Contains(host));
}
