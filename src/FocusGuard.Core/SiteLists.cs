using System.Buffers.Binary;
using System.Text;

namespace FocusGuard.Core;

/// <summary>A ready-made group of websites, such as "Porn" or "Social media", taken from public lists.</summary>
/// <param name="Sources">The lists it is made from, by their name on the list's website.</param>
/// <param name="GroupId">The app group whose times it follows to begin with, or null when it starts blocked.</param>
/// <param name="Serious">While blocked, it stays blocked in free time too. Only a parent allowing the site itself opens it.</param>
public sealed record SiteListGroup(string Id, string Name, string[] Sources, string? GroupId = null, bool Serious = false)
{
    /// <summary>What applies until a parent changes it.</summary>
    public Group StartsAs { get; init; } = GroupId is null ? Group.Blocked : Group.Scheduled;

    /// <summary>One website in it, e.g. "a gambling website".</summary>
    public string OneOf => Id switch
    {
        "porn" => "a porn website", "gambling" => "a gambling website", "dating" => "a dating website", "violence" => "a violent website", "piracy" => "a website for pirated films or games",
        "vpn" => "a VPN or proxy", "games" => "a games website", "streaming" => "a website for video or music", "social" => "a social website", _ => $"in {Name}",
    };
}

/// <summary>What a parent chose for a ready-made group. One that isn't here is still as it started.</summary>
public sealed record SiteListChoice(string Id, Group Group, string? GroupId = null)
{
    /// <summary>See <see cref="Rule.AllowInHomework"/>.</summary>
    public bool? AllowInHomework { get; init; }
}

/// <summary>A ready-made group in the parent's list of websites.</summary>
/// <param name="Id">What to send back as the site when its setting changes, e.g. "group:porn".</param>
/// <param name="Count">How many websites are in it, or 0 before the first download.</param>
public sealed record SiteListSummary(string Id, string Name, Group Group, string? GroupId, string? GroupName, int Count)
{
    /// <summary>It works in homework mode (see <see cref="HomeworkRules"/>).</summary>
    public bool InHomework { get; init; }
}

/// <summary>
/// The ready-made groups. The lists are from the IPFire Domain Blocklist project (https://www.ipfire.org/dbl/,
/// CC BY-SA 4.0) and are downloaded by each PC, which then checks websites itself: no website's name leaves the PC.
/// </summary>
public static class SiteListGroups
{
    /// <summary>Allowed to begin with, and not from the public lists but from FocusGuard's own (<see cref="SchoolSites"/>).</summary>
    public static readonly SiteListGroup School = new("school", "School and homework", Array.Empty<string>()) { StartsAs = Group.Always };

    /// <summary>
    /// ChatGPT, Gemini and the like, from FocusGuard's own list (<see cref="AiSites"/>). Off in homework mode until a parent
    /// allows it. At other times it starts as websites on no list do, so it never opens anything by itself.
    /// </summary>
    public static readonly SiteListGroup Ai = new("ai", "AI helpers", Array.Empty<string>());

    /// <summary>In this order, so a site on two lists belongs to the first.</summary>
    public static IReadOnlyList<SiteListGroup> All { get; } = new[]
    {
        School,
        Ai,
        new SiteListGroup("porn", "Porn", new[] { "porn" }, Serious: true),
        new SiteListGroup("gambling", "Gambling", new[] { "gambling" }, Serious: true),
        new SiteListGroup("dating", "Dating", new[] { "dating" }, Serious: true),
        new SiteListGroup("violence", "Violence", new[] { "violence" }, Serious: true),
        new SiteListGroup("piracy", "Pirated films and games", new[] { "piracy" }, Serious: true),
        new SiteListGroup("vpn", "VPNs and proxies", new[] { "vpn-proxies", "doh" }, Serious: true),
        new SiteListGroup("games", "Online games", new[] { "games" }, "games"),
        new SiteListGroup("streaming", "Video and music", new[] { "streaming" }, "videos"),
        new SiteListGroup("social", "Social media", new[] { "social" }, "social"),
    };

    public static string SourceUrl(string source) => $"https://dbl.ipfire.org/lists/{source}/domains.txt";

    /// <summary>Well-known sites that the lists put somewhere surprising. An empty group means it doesn't belong in any.</summary>
    private static readonly Dictionary<string, string> Corrections = new()
    {
        ["curseforge.com"] = "games", ["poki.com"] = "games", ["wordle.com"] = "games", ["bet365.com"] = "gambling",
        ["nationalgeographic.com"] = "", ["goodreads.com"] = "", ["tynker.com"] = "", ["ictgames.com"] = "",
        ["educationquizzes.com"] = "", ["mathplayground.com"] = "", ["abcya.com"] = "", ["prodigygame.com"] = "", ["disqus.com"] = "",
    };

    /// <summary>
    /// Addresses that hold another site's pictures and videos. They are on the lists as well, so without this a site
    /// that a parent has allowed would open with pieces missing.
    /// </summary>
    private static readonly Dictionary<string, string[]> PartsOf = new()
    {
        ["googlevideo.com"] = new[] { "youtube.com" },
        ["nflxvideo.net"] = new[] { "netflix.com" }, ["nflxext.com"] = new[] { "netflix.com" },
        ["cdninstagram.com"] = new[] { "instagram.com" },
        ["fbcdn.net"] = new[] { "facebook.com", "instagram.com", "whatsapp.com" }, ["fbcdn.com"] = new[] { "facebook.com" },
        ["redditmedia.com"] = new[] { "reddit.com" }, ["redditstatic.com"] = new[] { "reddit.com" },
        ["tiktokcdn.com"] = new[] { "tiktok.com" }, ["tiktokv.com"] = new[] { "tiktok.com" }, ["tiktokv.us"] = new[] { "tiktok.com" },
        ["ttvnw.net"] = new[] { "twitch.tv" }, ["jtvnw.net"] = new[] { "twitch.tv" },
        ["discordapp.net"] = new[] { "discord.com" }, ["t.co"] = new[] { "x.com" },
        ["rbxcdn.com"] = new[] { "roblox.com" }, ["steamstatic.com"] = new[] { "steampowered.com" },
        ["mojang.com"] = new[] { "minecraft.net" }, ["vimeocdn.com"] = new[] { "vimeo.com" },
    };

    public static SiteListGroup? Find(string? id) => All.FirstOrDefault(g => g.Id == id);

    public static string? Corrected(string host) => Corrections.FirstOrDefault(c => SiteNames.IsUnder(host, c.Key)).Value;

    /// <summary>The sites this address belongs to, or none.</summary>
    public static IReadOnlyList<string> OwnersOf(string host) =>
        PartsOf.FirstOrDefault(p => SiteNames.IsUnder(host, p.Key)).Value ?? Array.Empty<string>();

    private const string Prefix = "group:";

    public static string IdFor(SiteListGroup group) => Prefix + group.Id;

    /// <summary>The group in an id such as "group:porn", or null for anything else.</summary>
    public static SiteListGroup? FromId(string? id) =>
        id is not null && id.StartsWith(Prefix, StringComparison.Ordinal) ? Find(id[Prefix.Length..]) : null;

    /// <summary>What applies to a ready-made group now. A group whose times no longer exist is blocked.</summary>
    public static SiteListChoice ChoiceFor(LimiterConfig config, SiteListGroup group)
    {
        var choice = config.SiteLists.FirstOrDefault(c => c.Id == group.Id)
            ?? (group == Ai && config.SiteDefaultGroup == Group.Always ? new SiteListChoice(Ai.Id, Group.Always) { AllowInHomework = false }
                : new SiteListChoice(group.Id, group.StartsAs, group.GroupId));
        return choice.Group == Group.Scheduled && config.Groups.All(g => g.Id != choice.GroupId)
            ? new SiteListChoice(group.Id, Group.Blocked) : choice;
    }

    public static LimiterConfig Set(LimiterConfig config, SiteListGroup listGroup, Group group, string? groupId)
    {
        config = AppGroups.Ensure(config);
        if (group == Group.Scheduled)
        {
            groupId ??= listGroup.GroupId ?? AppGroups.DefaultFor(config)?.Id;
            if (config.Groups.All(g => g.Id != groupId)) throw new ArgumentException("That group no longer exists.");
        }
        groupId = group == Group.Scheduled ? groupId : null;
        var was = ChoiceFor(config, listGroup);
        var homework = was.Group == group && was.GroupId == groupId ? was.AllowInHomework : null;
        // The point of this group is homework: allowing it at other times doesn't let it into homework mode as well.
        if (listGroup == Ai && group != Group.Blocked) homework = HomeworkRules.Works(config, was.AllowInHomework, was.Group, was.GroupId);
        return config with
        {
            SiteLists = config.SiteLists.Where(c => c.Id != listGroup.Id)
                .Append(new SiteListChoice(listGroup.Id, group, groupId) { AllowInHomework = homework }).ToList(),
        };
    }

    public static List<SiteListSummary> Summarise(LimiterConfig config, SiteLists? lists) => All.Select(g =>
    {
        var choice = ChoiceFor(config, g);
        return new SiteListSummary(IdFor(g), g.Name, choice.Group, choice.GroupId,
            config.Groups.FirstOrDefault(a => a.Id == choice.GroupId)?.Name, g == School ? SchoolSites.Current.Sites.Count : g == Ai ? AiSites.Current.Sites.Count() : lists?.CountOf(g) ?? 0) { InHomework = HomeworkRules.Works(config, choice.AllowInHomework, choice.Group, choice.GroupId) };
    }).ToList();
}

/// <summary>
/// The downloaded lists, held as numbers worked out from each name (eight bytes a site, so about 3.5 MB for all of them).
/// Never changed once made, so it can be read from any thread.
/// </summary>
public sealed class SiteLists
{
    /// <summary>Fewer than this isn't a real list, e.g. an error page.</summary>
    private const int FewestSites = 50;

    private readonly Dictionary<string, ulong[]> _sources;

    /// <summary>Changes whenever the lists do.</summary>
    public string Version { get; }

    /// <summary>Websites found some other way, by the id of their group (see <see cref="FoundSites"/>).</summary>
    private readonly Dictionary<string, ulong[]> _found;

    public SiteLists(IReadOnlyDictionary<string, ulong[]> sources, IReadOnlyDictionary<string, ulong[]>? found = null)
    {
        _sources = new(sources);
        _found = new(found ?? new Dictionary<string, ulong[]>());
        var sum = _sources.Concat(_found.Select(f => new KeyValuePair<string, ulong[]>("found-" + f.Key, f.Value))).OrderBy(s => s.Key, StringComparer.Ordinal).Aggregate(17UL, (n, s) =>
            s.Value.Aggregate(n * 31 + (ulong)s.Value.Length, (a, b) => unchecked(a * 31 + b)));
        Version = sum.ToString("x");
    }

    public IReadOnlyDictionary<string, ulong[]> Sources => _sources;

    public SiteLists WithFound(IReadOnlyDictionary<string, ulong[]> found) => new(_sources, found);

    private IEnumerable<ulong[]> Everything => _sources.Values.Concat(_found.Values);

    public bool IsEmpty => Everything.All(s => s.Length == 0);

    public int CountOf(SiteListGroup group) => group.Sources.Sum(s => _sources.TryGetValue(s, out var keys) ? keys.Length : 0);

    /// <summary>The ready-made group a site is in, or null. A listed site covers everything under it.</summary>
    public SiteListGroup? Find(string host)
    {
        if (SiteListGroups.Corrected(host) is { } corrected) return SiteListGroups.Find(corrected);
        var keys = Endings(host).Select(KeyOf).ToList();
        return InLists(keys) ?? SiteListGroups.All.FirstOrDefault(g => IsIn(_found, g.Id, keys));
    }

    /// <summary>In a group only because of what was found out about it, not because a list has it. See <see cref="RuleEngine"/> for what that changes.</summary>
    public bool IsOnlyFound(string host) => _found.Count > 0 && SiteListGroups.Corrected(host) is null && InLists(Endings(host).Select(KeyOf).ToList()) is null && Find(host) is not null;

    private SiteListGroup? InLists(List<ulong> keys) => SiteListGroups.All.FirstOrDefault(g => g.Sources.Any(s => IsIn(_sources, s, keys)));

    private static bool IsIn(Dictionary<string, ulong[]> lists, string name, List<ulong> keys) =>
        lists.TryGetValue(name, out var list) && keys.Any(k => Array.BinarySearch(list, k) >= 0);

    /// <summary>What to call the site an address is on, whether or not the lists have been downloaded.</summary>
    public static string NameFor(string host, SiteLists? lists)
    {
        var main = SiteNames.MainSite(host);
        if (AiSites.Current.Find(host) is var (_, entry)) return SiteNames.HostOf(entry).Length > main.Length ? entry : main;
        if (SchoolSites.Current.EntryFor(host) is { } school) return school.Length > main.Length ? school : main;
        return lists?.SiteFor(host) ?? main;
    }

    /// <summary>What to call the site an address is on: the whole site, or just the part of it that is listed.</summary>
    public string SiteFor(string host)
    {
        var main = SiteNames.MainSite(host);
        if (Find(main) is not null || Find(host) is null) return main;
        return Endings(host).Last(e => e.Length > main.Length && Find(e) is not null);
    }

    /// <summary>The whole endings that belong on a list. Any other, such as "com" or "co.uk", would be a mistake in it.</summary>
    private static readonly HashSet<string> ListedEndings = new() { "adult", "porn", "sex", "sexy", "xxx", "dating", "casino", "bet", "poker" };

    /// <summary>Sites that are never taken from a list, because a mistake there would do too much harm.</summary>
    private static readonly HashSet<string> NeverListed = new()
    {
        "focusguard.uk", "focuscollie.uk", "focuscollie.co.uk", "focuscollie.com", "google.com", "google.co.uk", "googleapis.com", "gstatic.com", "microsoft.com", "microsoftonline.com", "office.com",
        "live.com", "windows.com", "windowsupdate.com", "bbc.co.uk", "bbc.com", "gov.uk", "nhs.uk", "wikipedia.org", "apple.com",
        "cloudfront.net", "amazonaws.com", "cloudflare.com", "github.com",
    };

    internal static bool CanBeListed(string name) => !NeverListed.Contains(name) &&
        (name.Contains('.') ? !SiteNames.IsEnding(name.Split('.')) : ListedEndings.Contains(name));

    /// <summary>"a.example.com" gives itself, "example.com" and "com": the lists name some whole endings, such as "xxx".</summary>
    public static IEnumerable<string> Endings(string host)
    {
        for (var from = 0; from >= 0 && from < host.Length;)
        {
            yield return host[from..];
            var dot = host.IndexOf('.', from);
            from = dot < 0 ? -1 : dot + 1;
        }
    }

    /// <summary>Reads a downloaded list: one site a line, with # for notes. Throws when it doesn't look like one.</summary>
    public static ulong[] Parse(TextReader reader)
    {
        var keys = new List<ulong>();
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim().ToLowerInvariant();
            if (line.Length is 0 or > 253 || line[0] == '#') continue;
            if (!line.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) throw new InvalidDataException("That isn't a list of websites.");
            if (line.StartsWith("www.", StringComparison.Ordinal)) line = line[4..];
            if (CanBeListed(line)) keys.Add(KeyOf(line));
        }
        if (keys.Count < FewestSites) throw new InvalidDataException("The list is too short to be right.");
        return keys.Distinct().Order().ToArray();
    }

    public static byte[] ToBytes(ulong[] keys)
    {
        var bytes = new byte[keys.Length * 8];
        for (var i = 0; i < keys.Length; i++) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), keys[i]);
        return bytes;
    }

    public static ulong[] FromBytes(byte[] bytes)
    {
        if (bytes.Length % 8 != 0) throw new InvalidDataException("The saved list is damaged.");
        var keys = new ulong[bytes.Length / 8];
        for (var i = 0; i < keys.Length; i++) keys[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i * 8));
        Array.Sort(keys);
        return keys;
    }

    /// <summary>Two different 32-bit numbers from a name. The browser's script works out the same ones.</summary>
    public static ulong KeyOf(string name) => (ulong)Hash(name, 2166136261) << 32 | Hash(name, 84696351);

    private static uint Hash(string name, uint x)
    {
        unchecked
        {
            foreach (var c in name) x = (x ^ c) * 16777619;
            x ^= x >> 15;
            x *= 2246822507;
            return x ^ x >> 13;
        }
    }

    // ---------- The script the browsers run ----------

    private const int Looks = 6, BitsPerSite = 12, MostBits = 5_600_000;
    private byte[]? _marks;

    /// <summary>
    /// Every listed site as a few marks in a table small enough to go inside the browser's script (it takes at most
    /// 1 MB). A listed site always matches. About 1 in 200 others do too, so a match is always checked again here.
    /// </summary>
    private byte[] Marks()
    {
        if (_marks is { } made) return made;
        var bits = (int)Math.Clamp(Everything.Sum(s => (long)s.Length) * BitsPerSite, 2400, MostBits) / 24 * 24;
        var marks = new byte[bits / 8];
        foreach (var key in Everything.SelectMany(s => s))
            foreach (var place in Places(key, bits)) marks[place >> 3] |= (byte)(1 << (place & 7));
        return _marks = marks;
    }

    private static IEnumerable<int> Places(ulong key, int bits)
    {
        uint a = (uint)(key >> 32), b = (uint)key | 1;
        for (uint i = 0; i < Looks; i++) yield return (int)(unchecked(a + i * b) % (uint)bits);
    }

    /// <summary>True when the browser's script would send this site to be checked.</summary>
    public bool MightHave(string host)
    {
        var marks = Marks();
        return Endings(host).Any(e => Places(KeyOf(e), marks.Length * 8).All(p => (marks[p >> 3] >> (p & 7) & 1) == 1));
    }

    /// <summary>
    /// The proxy script for the browsers: sites that may be on a list go through the checker on this PC, and everything
    /// else connects as usual. Sites a parent has a rule for never need checking, only sending to their safe results.
    /// </summary>
    public string Script(IEnumerable<string> ruled, int port, bool safeSearch = false)
    {
        var marks = Marks();
        var own = string.Join(",", ruled.Where(d => d.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')).Distinct().Order(StringComparer.Ordinal).Select(d => $"\"{d}\":1"));
        return new StringBuilder("var D=\"").Append(Convert.ToBase64String(marks)).Append("\",O={").Append(own).Append("},M=").Append(marks.Length * 8).Append(";\n").Append("""
            var A="ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/",I={};
            for(var i=0;i<64;i++)I[A.charAt(i)]=i;
            function bit(p){var c=Math.floor(p/8),q=Math.floor(c/3)*4,n=(I[D.charAt(q)]<<18)|(I[D.charAt(q+1)]<<12)|(I[D.charAt(q+2)]<<6)|I[D.charAt(q+3)];return((n>>(16-8*(c%3)))>>(p&7))&1}
            function hash(s,x){for(var i=0;i<s.length;i++)x=Math.imul(x^s.charCodeAt(i),16777619)>>>0;x^=x>>>15;x=Math.imul(x,2246822507)>>>0;return(x^(x>>>13))>>>0}
            function listed(s){var a=hash(s,2166136261),b=(hash(s,84696351)|1)>>>0;for(var i=0;i<LOOKS;i++)if(!bit(((a+Math.imul(i,b))>>>0)%M))return false;return true}
            function FindProxyForURL(url,host){
              var p=host.toLowerCase().replace(/\.+$/,"").split("."),i;
              SAFE
              for(i=0;i<p.length;i++)if(Object.prototype.hasOwnProperty.call(O,p.slice(i).join(".")))return"DIRECT";
              for(i=0;i<p.length;i++)if(listed(p.slice(i).join(".")))return"PROXY 127.0.0.1:PORT";
              return"DIRECT"}
            """.Replace("LOOKS", Looks.ToString()).Replace("PORT", port.ToString()).Replace("SAFE", safeSearch ? SafeSearch.ScriptLine(port) : "")).ToString();
    }
}
