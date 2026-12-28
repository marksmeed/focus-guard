using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>An antivirus whose own settings a parent can put a password on.</summary>
/// <param name="Folder">How its folder's name starts, below Program Files or ProgramData.</param>
/// <param name="Steps">Where to set the password, from its maker's help pages. Empty when no such setting is known.</param>
/// <param name="Note">Something to know before choosing the password.</param>
public sealed record AntivirusProduct(string Id, string Name, string Folder, string[] Companies, string[] Steps, string? Note = null);

/// <summary>One on this PC.</summary>
/// <param name="Missed">It wasn't there at the last look. Only gone after the next one too, because an update takes it away for a moment.</param>
/// <param name="Unsure">How many looks in a row couldn't tell, up to a little over an hour's worth.</param>
/// <param name="Confirmed">False for one the first look on this PC couldn't tell about. It isn't shown until it is found.</param>
public sealed record FoundAntivirus(string Id, bool Missed = false, int Unsure = 0, bool Confirmed = true);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AntivirusChange { New, Gone, CantTell }

/// <summary>Something that happened to one, until a parent has seen it.</summary>
public sealed record AntivirusNews(string Id, AntivirusChange Change, DateTimeOffset At);

/// <summary>What the Parent panel shows about antivirus. Only given with the PIN.</summary>
/// <param name="Found">Ids of the ones on this PC.</param>
/// <param name="WithPassword">Those a parent said have a password. FocusGuard can't check that.</param>
public sealed record AntivirusInfo(List<string> Found, List<string> WithPassword, List<AntivirusNews> News);

/// <summary>
/// Which antivirus is on the PC, so a parent can be shown how to put a password on its settings and told when it goes.
/// FocusGuard only looks: it never changes or closes antivirus (see <see cref="SecuritySoftware"/>).
/// </summary>
public static class Antivirus
{
    private const int MostNews = 10;

    /// <summary>Looks in a row that couldn't tell before a parent is asked to check: an hour's worth.</summary>
    public const int UnsureLooks = 6;

    private static readonly string[] Gen = { "Avast Software s.r.o.", "AVG Technologies USA, LLC", "AVG Technologies USA, Inc.", "Gen Digital Inc.", "NortonLifeLock Inc.", "Symantec Corporation" };

    /// <summary>
    /// The ones FocusGuard knows the steps for, and McAfee, which has no such setting we could find. Microsoft Defender
    /// isn't here, because it has no password of its own.
    /// </summary>
    public static readonly IReadOnlyList<AntivirusProduct> Products = new AntivirusProduct[]
    {
        // Setup → Advanced setup → User interface → Access setup → Set. Same route on home ESET and ESET Endpoint; F5 is only a shortcut.
        // https://support.eset.com/en/kb2782-password-protect-program-settings-in-eset-windows-home-products
        new("eset", "ESET", "ESET", new[] { "ESET, spol. s r.o." },
            new[] { "Open ESET. In the menu on the left, choose “Setup”.", "At the bottom right, press “Advanced setup” (or press F5).", "In the list on the left, choose “User interface”, then open “Access setup”.", "Next to “Password protect settings”, press “Set”. Type the password twice, press “OK”, then “OK” again." },
            "ESET can email a code to reset it, so keep that email account to yourself."),
        // https://support.avast.com/en-us/article/133/
        new("avast", "Avast", "Avast", Gen,
            new[] { "Open Avast. Choose “Menu”, then “Settings”. In Avast One, choose “Account”, then “Settings”.", "On the “General” tab, find “Password” or “Protect application and settings”.", "Press “Create password”, then choose what it protects." },
            "If you forget it, Avast has to be removed and installed again."),
        // https://support.avg.com/SupportArticleView?l=en&urlname=password-protect-avg-antivirus
        new("avg", "AVG", "AVG", Gen,
            new[] { "Open AVG. Choose “Menu”, then “Settings”.", "On the “General” tab, choose “Password”.", "Press “Create password”, then choose what it protects." },
            "If you forget it, AVG has to be removed and installed again."),
        // https://support.norton.com/sp/en/us/home/current/solutions/v44151491
        new("norton", "Norton", "Norton", Gen,
            new[] { "Open Norton and choose “Settings”.", "Choose the “General” tab.", "Under “Protect Norton settings with a password”, press “Create Password”." },
            "Write it down. If you forget it, Norton has to be removed and installed again."),
        // https://bitdefender.com/consumer/support/answer/2076
        new("bitdefender", "Bitdefender", "Bitdefender", new[] { "Bitdefender SRL" },
            new[] { "Open Bitdefender and choose “Settings”.", "On the “General” tab, turn on “Password protection”.", "Type a password of 8 characters or more twice, then press “OK”." },
            "It may not stop someone uninstalling Bitdefender. FocusCollie tells you if it goes."),
        // https://support.kaspersky.com/kaspersky-for-windows/21.21/70756
        new("kaspersky", "Kaspersky", "Kaspersky", new[] { "Kaspersky Lab JSC", "AO Kaspersky Lab", "Kaspersky Lab" },
            new[] { "Open Kaspersky and choose “Settings”.", "Choose “Interface settings”, then turn on “Password protection”.", "Fill in the boxes, then press “Save”. Leave the user name as “KLAdmin”." }),
        // https://help.malwarebytes.com/hc/en-us/articles/31589614820891
        new("malwarebytes", "Malwarebytes", "Malwarebytes", new[] { "Malwarebytes Inc.", "Malwarebytes Corporation" },
            new[] { "Open Malwarebytes and choose “Settings”, then “Protection”.", "Turn on “Tamper Protection”, choose what it protects, then press “Next”.", "Create a password, then press “Save”." },
            "If you forget it, Malwarebytes has to be removed and installed again."),
        new("mcafee", "McAfee", "McAfee", new[] { "McAfee, LLC", "McAfee, Inc.", "Musarubra US LLC" }, Array.Empty<string>()),
    };

    /// <summary>Extras from the same companies, some of which stay behind when the antivirus is removed.</summary>
    private static readonly Regex Extras = new(
        @"\\Browser\\|WebAdvisor|VPN|SecureLine|TuneUp|Clean|Driver Updater|Password Manager|Safe Kids|Safe Connect|True Key|Browser Guard|Bitdefender Agent|Installer|AntiTrack|BreachGuard|Battery Saver|Norton Utilities|Norton Family",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AntivirusProduct? Find(string? id) => Products.FirstOrDefault(p => p.Id == id);

    // ---------- Looking ----------

    /// <summary>
    /// The antivirus on this PC, going by the programs behind Windows services: every antivirus has one, and it stays listed
    /// while it isn't running.
    /// </summary>
    /// <param name="services">Paths of those programs that are there.</param>
    /// <returns>The ones found, and those that may be there but whose signature couldn't be read just now.</returns>
    public static (HashSet<string> Found, HashSet<string> Unsure) Look(IEnumerable<string> services, SystemFolders folders, Func<string, string?> publisher)
    {
        var found = new HashSet<string>();
        var unsure = new HashSet<string>();
        foreach (var path in services.Select(s => s.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (BelowRoot(path, folders) is not { } rest || Extras.IsMatch(rest)) continue;
            if (Products.FirstOrDefault(p => rest.StartsWith(p.Folder, StringComparison.OrdinalIgnoreCase)) is not { } product || found.Contains(product.Id)) continue;
            // Read last, because it is slow.
            if (publisher(path) is not { } signer) unsure.Add(product.Id);
            else if (product.Companies.Any(c => Signers.IsBy(signer, c))) found.Add(product.Id);
        }
        unsure.ExceptWith(found);
        return (found, unsure);
    }

    /// <summary>The part of the path after Program Files or ProgramData. Null when it is anywhere else.</summary>
    private static string? BelowRoot(string path, SystemFolders folders)
    {
        foreach (var root in new[] { folders.ProgramFiles, folders.ProgramFilesX86, folders.ProgramData })
            if (!string.IsNullOrWhiteSpace(root) && path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return path[(root.TrimEnd('\\').Length + 1)..];
        return null;
    }

    /// <summary>Compares a look with what was there before. The first look on a PC makes no news.</summary>
    /// <param name="before">Null when nobody has looked yet.</param>
    public static (List<FoundAntivirus> Now, List<AntivirusNews> News) Compare(IReadOnlyList<FoundAntivirus>? before, IReadOnlySet<string> found, IReadOnlySet<string> unsure, DateTimeOffset at)
    {
        var now = new List<FoundAntivirus>();
        var news = new List<AntivirusNews>();
        foreach (var known in before ?? Array.Empty<FoundAntivirus>())
        {
            if (found.Contains(known.Id)) now.Add(new(known.Id));
            else if (unsure.Contains(known.Id))
            {
                // Stops counting once it has been said, so it is said once.
                now.Add(known with { Unsure = Math.Min(known.Unsure + 1, UnsureLooks) });
                if (known.Confirmed && known.Unsure == UnsureLooks - 1) news.Add(new(known.Id, AntivirusChange.CantTell, at));
            }
            else if (!known.Missed) now.Add(known with { Missed = true, Unsure = 0 });
            else if (known.Confirmed) news.Add(new(known.Id, AntivirusChange.Gone, at));
        }
        foreach (var id in Products.Select(p => p.Id).Where(found.Contains))
        {
            if (now.Any(k => k.Id == id)) continue;
            now.Add(new(id));
            if (before is not null) news.Add(new(id, AntivirusChange.New, at));
        }
        // It was there before FocusGuard first looked, so finding it later is no news.
        if (before is null) now.AddRange(Products.Where(p => unsure.Contains(p.Id)).Select(p => new FoundAntivirus(p.Id, Unsure: 1, Confirmed: false)));
        return (now, news);
    }

    /// <summary>What a parent hasn't seen yet, with the newest last. Only the last thing that happened to each one matters.</summary>
    public static List<AntivirusNews> Add(IEnumerable<AntivirusNews> unseen, IReadOnlyList<AntivirusNews> more) =>
        unseen.Where(n => more.All(m => m.Id != n.Id)).Concat(more).TakeLast(MostNews).ToList();

    // ---------- Words ----------

    public static string NameOf(string id) => Find(id)?.Name ?? id;

    /// <summary>What may be stopping FocusGuard, to begin a sentence with: the antivirus on this PC when it is known.</summary>
    public static string MayBlock(IReadOnlyList<string> found) =>
        found.Count == 0 ? "Security software" : string.Join(" or ", found.Select(NameOf));

    public static string NewsTitle(AntivirusNews news) => news.Change switch
    {
        AntivirusChange.Gone => $"{NameOf(news.Id)} is no longer on this PC",
        AntivirusChange.CantTell => $"Is {NameOf(news.Id)} still on this PC?",
        _ => $"{NameOf(news.Id)} is now on this PC",
    };

    /// <summary>What a parent can do about it.</summary>
    public static string WhatToDo(AntivirusNews news) => news.Change switch
    {
        AntivirusChange.Gone => "If you didn’t remove it, ask who did.",
        AntivirusChange.CantTell => $"FocusCollie can’t tell whether {NameOf(news.Id)} is still on this PC. Open it to check.",
        _ => "If you didn’t install it, ask who did.",
    };

    /// <summary>For Activity and the phones, under the antivirus's name.</summary>
    public static ActivityEntry Entry(AntivirusNews news) => new(news.At, ActivityType.Alert, NameOf(news.Id), news.Change switch
    {
        AntivirusChange.Gone => "It’s no longer on this PC. ",
        AntivirusChange.CantTell => "",
        _ => "This antivirus is now on this PC. ",
    } + WhatToDo(news));

    /// <summary>The one the card on the Settings page is about: the first without a password, or else the first. Null when there is none.</summary>
    public static AntivirusProduct? ForCard(AntivirusInfo info)
    {
        var here = info.Found.Select(Find).OfType<AntivirusProduct>().ToList();
        return here.FirstOrDefault(p => p.Steps.Length > 0 && !info.WithPassword.Contains(p.Id)) ?? here.FirstOrDefault();
    }

    public static string CardTitle(AntivirusInfo info) => $"Antivirus: {string.Join(" and ", info.Found.Select(NameOf))}";

    /// <param name="Todo">Shown in red, in front of the rest.</param>
    public static (string? Todo, string Text) CardText(AntivirusProduct product, bool hasPassword) =>
        product.Steps.Length == 0 ? (null, $"FocusCollie doesn’t know a way to put a password on {product.Name}’s settings. It tells you if {product.Name} is removed.")
        : hasPassword ? (null, $"You said {product.Name} has a password. FocusCollie can’t check that, but it tells you if {product.Name} is removed.")
        : ("No password noted yet.", $"Without one, someone using this PC could use {product.Name}’s settings to stop FocusCollie working.");
}
