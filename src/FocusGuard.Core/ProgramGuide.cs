using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>What FocusGuard suggests a parent does with a program.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Advice
{
    LeaveOpen,
    SetTimes,
    Block,
    /// <summary>FocusGuard doesn't know it, or it depends on the family.</summary>
    YouChoose,
}

/// <summary>
/// What a program is, in plain words, from known-programs.json. It is matched by the company that signed the program (or
/// the Store package Windows installed) together with a name inside the file or its folder, never by a file name alone.
/// </summary>
public sealed record GuideEntry
{
    /// <summary>The name to show. Without one, the program's own name is used.</summary>
    [JsonPropertyName("name")] public string? Name { get; init; }
    /// <summary>One line for a parent.</summary>
    [JsonPropertyName("what")] public string What { get; init; } = "";
    /// <summary>"open", "times", "block" or "choose".</summary>
    [JsonPropertyName("suggest")] public string Suggest { get; init; } = "";
    /// <summary>For "times": the app group, e.g. "games".</summary>
    [JsonPropertyName("group")] public string? Group { get; init; }
    /// <summary>The whole name of the company that signed it is one of these.</summary>
    [JsonPropertyName("companies")] public List<string> Companies { get; init; } = new();
    /// <summary>With a company: the program's details contain one of these.</summary>
    [JsonPropertyName("details")] public List<string> Details { get; init; } = new();
    /// <summary>With a company: the folder it is in, below either Program Files folder.</summary>
    [JsonPropertyName("folder")] public string? Folder { get; init; }
    /// <summary>Store packages, as "Name_PublisherId".</summary>
    [JsonPropertyName("packages")] public List<string> Packages { get; init; } = new();

    public const string NotNeeded = "no", Depends = "depends";
    /// <summary>Whether a family needs it: "no" for one that can probably be uninstalled, "depends", or null when nothing is said. Added in version 8.</summary>
    [JsonPropertyName("need")] public string? Need { get; init; }
    /// <summary>With <see cref="Need"/>: why, in one line.</summary>
    [JsonPropertyName("why")] public string? Why { get; init; }
    /// <summary>What uninstalling it does, when there is something to know first.</summary>
    [JsonPropertyName("after")] public string? After { get; init; }
    /// <summary>The start of the name on Windows' list of installed apps. Only for the advice about uninstalling, never for what may be open.</summary>
    [JsonPropertyName("installed")] public List<string> Installed { get; init; } = new();

    private static bool IsLine(string? s) => s is { Length: >= 10 and <= 200 } && s == s.Trim() && !s.Any(char.IsControl);

    internal bool IsSound() =>
        What is { Length: >= 10 and <= 200 } && What == What.Trim() && !What.Any(char.IsControl) &&
        (Name is null || Name.Trim().Length is >= 2 and <= 60) &&
        Suggest is "open" or "times" or "block" or "choose" && (Suggest == "times") == (Group is { Length: > 0 }) &&
        Companies is not null && Details is not null && Packages is not null && (Companies.Count > 0 || Packages.Count > 0) &&
        Companies.All(c => c is not null && c.Count(char.IsLetterOrDigit) >= 2) &&
        (Companies.Count == 0 || Details.Count > 0 || Folder is not null) &&
        Details.All(d => d is not null && d.Trim().Length >= 3) &&
        (Folder is null || (Folder.Length >= 3 && Folder[^1] == '\\' && !Folder.Contains(':') && !Folder.Contains(".."))) &&
        Packages.All(StartupApps.IsPackageFamily) &&
        Need is null or NotNeeded or Depends && (Need is null ? Why is null && After is null : IsLine(Why)) && (After is null || IsLine(After)) &&
        Installed is not null && Installed.All(n => n is not null && n.Trim().Length >= 5) && (Installed.Count == 0 || (Need is not null && Companies.Count > 0));
}

/// <summary>A program to explain.</summary>
/// <param name="Package">The full name of the Store package it is in, only when Windows itself says so.</param>
/// <param name="StoreCategory">What the Store calls it: "" when the Store doesn't know it, null when that hasn't been asked yet.</param>
/// <param name="IsHelper">Part of Windows or the PC's hardware (see <see cref="PcHelpers"/>).</param>
/// <param name="IsSecurity">Antivirus or other security software (see <see cref="SecuritySoftware"/>).</param>
public sealed record ProgramToExplain(string Path, string? DisplayName, ProgramFacts Facts, string? Package = null, string? StoreCategory = null,
    bool IsHelper = false, bool IsSecurity = false, string? Sha256 = null);

/// <param name="Known">False when nothing is known about it but what its own file says.</param>
/// <param name="AlwaysOpen">FocusGuard never closes it, so there is nothing to decide.</param>
public sealed record Explained(string Name, string What, Advice Advice, string? GroupId = null, bool Known = true, bool AlwaysOpen = false);

/// <summary>What FocusGuard knows about one program, for the Apps page.</summary>
public sealed record FoundItem
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string What { get; init; } = "";
    /// <summary>The company that signed it, if any.</summary>
    public string? Company { get; init; }
    /// <summary>That company when it also made this PC, in short, such as "HP" (see <see cref="Core.PcMaker"/>).</summary>
    public string? PcMaker { get; init; }
    public Advice Advice { get; init; }
    public string? GroupId { get; init; }
    public bool Known { get; init; }
    public bool AlwaysOpen { get; init; }
    /// <summary>A parent, or FocusGuard's list, has already put it somewhere.</summary>
    public bool Decided { get; init; }
    /// <summary>For one that is decided: where it is now.</summary>
    public Group? Group { get; init; }
    public string? InGroupId { get; init; }
    /// <summary>Blocking apps on no list would close it.</summary>
    public bool WouldClose { get; init; }
    /// <summary>Running when the programs were checked, and open until a parent chooses.</summary>
    public bool LeftOpen { get; init; }
    /// <summary>What FocusGuard would be told about it, when it is one that can be sent. Null when it never is.</summary>
    public UnknownProgram? Send { get; init; }
    /// <summary>Nobody could explain it when only its name was sent, so it goes once more with the rest of <see cref="Send"/>.</summary>
    public bool Again { get; init; }
    /// <summary>When it came onto the list.</summary>
    public DateTimeOffset? ListedAt { get; init; }
    /// <summary>The parent took it off the list to send.</summary>
    public bool LeftOut { get; init; }
    public bool Sent { get; init; }
    /// <summary>Its name was sent, and it has been looked up since.</summary>
    public bool Answered { get; init; }
    /// <summary>The Store hasn't said yet whether it is a game, so it isn't decided whether its name can be sent.</summary>
    public bool StillLooking { get; init; }
    /// <summary>What FocusGuard's checked list says about needing it (see <see cref="GuideEntry.Need"/>), why, and what uninstalling it does.</summary>
    public string? Need { get; init; }
    public string? Why { get; init; }
    public string? After { get; init; }
    /// <summary>Its file couldn't be found, so nothing is known about it, not even whether a company signed it.</summary>
    public bool Missing { get; init; }
    /// <summary>Nobody could say what it is, so it stays open when blocking starts, until a parent decides.</summary>
    public bool StaysOpen { get; init; }
}

/// <summary>Where a parent wants one of the new programs.</summary>
public sealed record FoundChoice(string Path, Group Group, string? GroupId = null);

/// <summary>Says what a program does and what to do with it, for parents who don't know every program on a PC.</summary>
public static class ProgramGuide
{
    public const string MissingText = "FocusCollie can’t find its file. It may have been removed, or its drive isn’t connected.";
    public const string NotFoundOutText = "We looked this one up, but couldn’t find out what it does.";
    public const string UnknownText = "We don’t know this one yet.";

    /// <param name="answer">What was found out after its name was sent (see <see cref="ProgramAnswers"/>). Everything else FocusGuard knows comes first.</param>
    public static Explained Explain(ProgramToExplain program, CategoryList categories, SystemFolders folders, ProgramAnswer? answer = null)
    {
        var exe = program.Path.Replace('/', '\\').Split('\\').Last();
        var own = string.IsNullOrWhiteSpace(program.DisplayName) ? System.IO.Path.GetFileNameWithoutExtension(exe) : program.DisplayName.Trim();
        var entry = Find(program, folders);
        var name = entry?.Name ?? own;

        if (program.IsSecurity) return new(name, entry?.What ?? "Protects this PC against viruses and other threats.", Advice.LeaveOpen, AlwaysOpen: true);
        if (program.IsHelper) return new(name, entry?.What ?? "Part of Windows, or something this PC’s own hardware needs.", Advice.LeaveOpen, AlwaysOpen: true);

        // One the list would leave open, but that may be something else by the same company, such as a way to stream games:
        // what the list says would be wrong about it.
        var tool = entry;
        if (entry is { Suggest: "open" } && !RunningScan.MayLeaveOpen(program.Path, own, program.Facts, folders, categories, program.StoreCategory ?? "")) (entry, name) = (null, own);

        // Browsers, games and the like come before anything the list says, so a mistake in it can't suggest leaving one open.
        if (Browsers.HasRules(exe)) return new(name, "A web browser. Website rules work in it.", Advice.YouChoose);
        if (Browsers.IsUncontrolled(exe) || program.Facts.HasBrowserEngine is true) return new(name, "A web browser. FocusCollie’s website rules don’t work in it.", Advice.YouChoose);
        if (AiSites.Current.AppFor(program.Path, own, program.Package) is { } ai)
            return new(entry?.Name ?? ai.Name, entry?.What ?? "An AI assistant. It answers questions and can write text.", Advice.YouChoose);
        if (AppCategories.Suggest(categories, new AppToSort(program.Path, own, program.StoreCategory, program.Facts.Publisher, program.Sha256)) is { } sorted)
            return sorted.Source == SuggestionSource.KnownTool
                ? new(tool?.Name ?? own, tool?.What ?? "An everyday tool.", Advice.LeaveOpen, sorted.GroupId)
                : new(name, entry?.What ?? sorted.GroupId switch
                {
                    "games" => "A game, or an app that opens games.",
                    "videos" => "For watching films, programmes or videos.",
                    "social" => "For messages or social media.",
                    _ => "On FocusCollie’s list of apps to sort.",
                }, Advice.SetTimes, sorted.GroupId);

        if (entry is not null)
        {
            var advice = entry.Suggest switch { "open" => Advice.LeaveOpen, "times" => Advice.SetTimes, "block" => Advice.Block, _ => Advice.YouChoose };
            return new(name, entry.What, advice, advice == Advice.SetTimes ? entry.Group : null);
        }
        if (KindToAskAbout(program, own, exe) is { } kind) return new(name, kind, Advice.YouChoose);
        if (answer is not null)
            return answer.Suggest switch
            {
                "times" => new(own, answer.What!, Advice.SetTimes, answer.Group),
                _ => new(own, answer.What ?? NotFoundOutText, Advice.YouChoose),
            };
        return new(own, UnknownText, Advice.YouChoose, Known: false);
    }

    private static string? KindToAskAbout(ProgramToExplain program, string own, string exe)
    {
        var text = string.Join(" | ", own, exe, program.Facts.Details);
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("vpn", "wireguard", "psiphon", "tunnelbear", "windscribe", "tailscale", "zerotier"))
            return "Looks like a VPN, which can hide which websites are opened.";
        if (Has("emulator", "bluestacks", "ldplayer", "noxplayer", "virtualbox", "vmware", "retroarch", "virtual machine"))
            return "Looks like an emulator or a virtual PC, which can run other games and apps inside itself.";
        if (Has("anydesk", "teamviewer", "rustdesk", "remote desktop", "splashtop", "parsec"))
            return "Looks like a remote control app, which lets someone use this PC from another one.";
        return KnownPrograms.Current.AskFirst.Names.Contains(RunningScan.Stem(exe), StringComparer.OrdinalIgnoreCase)
            ? "Runs other programs or scripts, so what it does depends on who is using it." : null;
    }

    /// <summary>The entry for a program, going by who signed it or the Store package Windows installed.</summary>
    internal static GuideEntry? Find(ProgramToExplain program, SystemFolders folders)
    {
        var parts = program.Package?.Split('_');
        var family = parts is { Length: >= 5 } ? $"{parts[0]}_{parts[^1]}" : null;
        var path = program.Path.Replace('/', '\\');
        bool Below(string folder) => new[] { folders.ProgramFiles, folders.ProgramFilesX86 }.Any(root =>
            !string.IsNullOrWhiteSpace(root) && path.StartsWith(root.TrimEnd('\\') + "\\" + folder, StringComparison.OrdinalIgnoreCase));
        return KnownPrograms.Current.Guide.FirstOrDefault(e =>
            (family is not null && e.Packages.Contains(family, StringComparer.OrdinalIgnoreCase)) ||
            (program.Facts.Publisher is { } publisher && e.Companies.Any(c => Signers.IsBy(publisher, c)) &&
             (e.Folder is null || Below(e.Folder)) &&
             (e.Details.Count == 0 || e.Details.Any(d => program.Facts.Details.Contains(d, StringComparison.OrdinalIgnoreCase)))));
    }

    /// <summary>What the list says about needing a program, or null.</summary>
    public static GuideEntry? NeedFor(ProgramToExplain program, SystemFolders folders) => Find(program, folders) is { Need: not null } entry ? entry : null;

    /// <summary>
    /// Puts programs where the parent chose, all in one go. One that is left open is tied to the company that signed it,
    /// so another program put in its place isn't left open too. A tool that comes with helpers is tied to the companies on
    /// <paramref name="list"/>, as when FocusGuard first sorted it.
    /// </summary>
    /// <param name="printOf">A file's fingerprint. A program by an individual developer whose certificate doesn't name them is tied to it instead.</param>
    public static LimiterConfig Accept(LimiterConfig config, IEnumerable<FoundChoice> choices, Func<string, string?> nameOf, Func<string, string?> publisherOf, CategoryList list,
        Func<string, string?>? printOf = null)
    {
        foreach (var choice in choices)
        {
            config = RuleEditor.SetAppGroup(config, choice.Path, choice.Group, nameOf(choice.Path), choice.GroupId);
            if (!AppGroups.IsAlways(config, choice.Group, choice.GroupId)) continue;
            if (RuleEditor.OwnRule(config.Rules, choice.Path) is not { SignedBy.Count: 0, Sha256: null } rule) continue;
            var signers = rule.WithHelpers ? AppCategories.ToolSigners(list, rule) : null;
            if (signers is null && Signers.Organisation(publisherOf(choice.Path)) is { } company) signers = new() { "O=" + company };
            var print = signers is null && Signers.IsDeveloper(publisherOf(choice.Path)) ? printOf?.Invoke(choice.Path) : null;
            if (signers is null && print is null) continue;
            config = config with { Rules = config.Rules.Select(r => r.Id == rule.Id ? r with { SignedBy = signers ?? new(), Sha256 = print } : r).ToList() };
        }
        return config;
    }

    /// <summary>What "Not right?" sends, before the parent adds why.</summary>
    public static string Feedback(FoundItem item, string version, string windows) =>
        string.Join("\n",
            $"FocusCollie {version}, {windows}",
            "Not right? A parent thinks a suggestion is wrong.",
            "",
            $"Program: {item.Name}",
            $"Signed by: {item.Company ?? "nobody, or not valid"}",
            $"What FocusCollie said: {item.What}",
            $"What it suggested: {Text(item.Advice)}") + "\n";

    /// <summary>Where FocusGuard would put it. Null when that is up to the parent, also because its group was deleted.</summary>
    public static (Group Group, string? GroupId)? Suggested(FoundItem? item, IReadOnlyList<AppGroup> groups)
    {
        var group = groups.FirstOrDefault(g => g.Id == item?.GroupId);
        return item?.Advice switch
        {
            Advice.LeaveOpen => group is { AlwaysAllowed: true } ? (Group.Scheduled, group.Id) : (Group.Always, null),
            Advice.SetTimes when group is not null => (Group.Scheduled, group.Id),
            Advice.Block => (Group.Blocked, null),
            _ => null,
        };
    }

    /// <summary>How many suggestions a parent hasn't accepted yet. Ones that are up to them don't count, as they can be left.</summary>
    public static int Waiting(IEnumerable<FoundItem> items, IReadOnlyList<AppGroup> groups) => items.Count(i => !i.Decided && !i.AlwaysOpen && Suggested(i, groups) is not null);

    /// <summary>
    /// How many have no suggestion and don't stay open for being unknown, so blocking apps on no list closes them. Any that are
    /// running when it starts can still be left open, so a parent is told that they may close.
    /// </summary>
    public static int ToChoose(IEnumerable<FoundItem> items, IReadOnlyList<AppGroup> groups) =>
        items.Count(i => i is { Decided: false, AlwaysOpen: false, StaysOpen: false, WouldClose: true } && Suggested(i, groups) is null);

    public static string Text(Advice advice) => advice switch
    {
        Advice.LeaveOpen => "Leave open",
        Advice.SetTimes => "Set times",
        Advice.Block => "Block",
        _ => "You choose",
    };
}
