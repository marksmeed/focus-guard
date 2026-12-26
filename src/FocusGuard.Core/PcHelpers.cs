namespace FocusGuard.Core;

/// <summary>What a program's file says about itself. Both come from inside a file whose signature has been checked, so
/// renaming or moving the file doesn't change them.</summary>
/// <param name="Publisher">The signer's certificate subject, only when the signature is valid. Null otherwise.</param>
/// <param name="Details">The description, product name and original file name from the file's details, in one text.</param>
/// <param name="HasBrowserEngine">Chrome's or Firefox's engine is in the program's folder or one folder below. Null when the folder can't be looked in.</param>
public sealed record ProgramFacts(string? Publisher, string Details, bool? HasBrowserEngine = false)
{
    private readonly bool? _engine = HasBrowserEngine;
    /// <summary>Looks for the engine only when it is asked about: that reads the folder and every folder in it.</summary>
    public Lazy<bool?>? Engine { get; init; }
    public bool? HasBrowserEngine { get => Engine is { } look ? look.Value : _engine; init => _engine = value; }
}

/// <summary>What a program's own file says about it, empty for what it leaves out.</summary>
public sealed record OwnWords(string Description, string Product, string Original, string Internal, string Version = "")
{
    /// <summary>All but the version as one text, empty when there are none.</summary>
    public string Details => new[] { Description, Product, Original, Internal } is var all && all.Any(w => w.Length > 0) ? string.Join(" | ", all) : "";
    /// <summary>The name it gives itself.</summary>
    public string? Name => NameIn(Description, Product);

    /// <summary>The description, or else the product's name.</summary>
    public static string? NameIn(string? description, string? product) =>
        !string.IsNullOrWhiteSpace(description) ? description.Trim() : string.IsNullOrWhiteSpace(product) ? null : product.Trim();
}

/// <summary>What <see cref="PcHelpers"/> needs to ask Windows about programs.</summary>
/// <param name="Facts">Reads a file's signer and details. Slow, so only asked for programs already in a maker's folder.</param>
/// <param name="PackageFolder">
/// The folder Windows has a Store package (by full name) installed in, or null when it isn't installed or neither came
/// with Windows nor from the Store.
/// </param>
public sealed record ProgramLookup(Func<string, ProgramFacts> Facts, Func<string, string?> PackageFolder);

/// <summary>One running program, for finding what started a WebView2.</summary>
public sealed record RunningProgram(int ParentId, DateTime Started, string? Path);

/// <summary>
/// Background programs outside the Windows folder that Windows, or the PC's own hardware, needs. When apps on no list are
/// blocked they are left alone, unless a parent has put one on a list.
/// The child may be an administrator, who can put any file in any folder, so a folder or a file name alone is never
/// enough: the maker must have signed the program, or Windows itself must have installed the package.
/// The makers and packages are in known-programs.json (see <see cref="KnownPrograms"/>); what is never left open is here.
/// </summary>
public static class PcHelpers
{
    /// <summary>Never a helper, whoever made it: browsers, game streaming, phone screens, and a script runner (Node.js).</summary>
    private static readonly string[] OrdinaryApps =
    {
        "browser", "chrome.exe", "GeForce NOW", "GeForceNOW", "NVIDIA Web Helper", "Node.js", "Cortex", "OMEN", "GlideX", "Unison", "Mobile Connect",
    };

    /// <summary>
    /// True for a program Windows or the hardware needs. A program in a Store package must also be running as part of that
    /// package, which only a running program can show, so the enforcer checks that as well.
    /// </summary>
    public static bool IsHelper(string fullPath, SystemFolders folders, ProgramLookup lookup)
    {
        if (PackageOf(fullPath, folders) is { } package)
            return lookup.PackageFolder(package) is { } folder &&
                   fullPath.Replace('/', '\\').StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        return IsBy(KnownPrograms.Current.Makers, fullPath, folders, lookup);
    }

    /// <summary>
    /// True for an app on FocusGuard's list that may stay open though the PC doesn't need it. Unlike a helper, the web pages
    /// it shows are only left open when a parent's own rule allows it.
    /// </summary>
    public static bool IsOpenApp(string fullPath, SystemFolders folders, ProgramLookup lookup) => IsBy(KnownPrograms.Current.Apps, fullPath, folders, lookup);

    private static bool IsBy(List<KnownMaker> list, string fullPath, SystemFolders folders, ProgramLookup lookup)
    {
        if (BelowProgramFiles(fullPath, folders) is not { } below) return false;
        var makers = list.Where(m => below.StartsWith(m.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (makers.Count == 0) return false;
        var facts = lookup.Facts(fullPath);
        if (facts is not { Publisher: { } publisher, Details: var details }) return false;
        var file = below[(below.LastIndexOf('\\') + 1)..];
        if (OrdinaryApps.Any(a => IsIn(details, a) || IsIn(file, a))) return false;
        return makers.Any(m => m.Companies.Any(c => Signers.IsBy(publisher, c)) && (m.Details is null || m.Details.Any(d => Has(details, d)))) &&
               facts.HasBrowserEngine is false;
    }

    /// <summary>
    /// True for a part of a driver, wherever its installer put it: signed by a hardware maker or by Microsoft's driver testing,
    /// and saying it is a part we know. Only used to decide if a file in the Windows folder is worth a parent's attention.
    /// </summary>
    public static bool IsDriverPart(ProgramFacts facts) =>
        facts is { Publisher: { } publisher, HasBrowserEngine: false } && !OrdinaryApps.Any(a => Has(facts.Details, a)) && KnownPrograms.Current.Makers.Any(m =>
            m.Driver && m.Details is { Count: > 0 } known && known.Any(d => Has(facts.Details, d)) &&
            (m.Companies.Any(c => Signers.IsBy(publisher, c)) ||
             (Signers.IsBy(publisher, "Microsoft Corporation") && Has(publisher, "CN=Microsoft Windows Hardware Compatibility Publisher"))));

    /// <summary>The full name of the Store package a program is in, when it is one <see cref="KnownPrograms"/> lists.</summary>
    public static string? PackageOf(string fullPath, SystemFolders folders)
    {
        const string store = @"WindowsApps\";
        if (BelowProgramFiles(fullPath, folders) is not { } below || !below.StartsWith(store, StringComparison.OrdinalIgnoreCase)) return null;
        // Name_Version_Architecture_Resource_PublisherId\program.exe
        var end = below.IndexOf('\\', store.Length);
        if (end < 0) return null;
        var name = below[store.Length..end];
        var parts = name.Split('_');
        return parts.Length == 5 && Listed(parts[0], parts[4]) is not null ? name : null;
    }

    private static KnownPackage? Listed(string name, string publisherId) => KnownPrograms.Current.Packages.FirstOrDefault(p =>
        string.Equals(publisherId, p.PublisherId, StringComparison.OrdinalIgnoreCase) &&
        (p.Name.EndsWith('.') ? name.StartsWith(p.Name, StringComparison.OrdinalIgnoreCase)
                              : string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>True for one left open that people open themselves, such as Snipping Tool or Microsoft Access. Those stay on the apps list.</summary>
    public static bool IsShown(string fullPath, SystemFolders folders, ProgramLookup lookup) =>
        PackageOf(fullPath, folders)?.Split('_') is { } parts ? Listed(parts[0], parts[4])?.Show == true : IsOpenApp(fullPath, folders, lookup);

    // ---------- WebView2 ----------

    /// <summary>
    /// Windows' own programs that show web content with WebView2. Not Explorer, PowerShell and the like: a child can use
    /// those to start it, or to run a script that shows any website in it.
    /// </summary>
    private static readonly HashSet<string> WindowsWebViewHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "SearchHost.exe", "SearchApp.exe", "StartMenuExperienceHost.exe", "SystemSettings.exe",
    };

    public static bool IsWebView(string fullPath) =>
        fullPath.Replace('/', '\\').EndsWith(@"\msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WebView2 is a whole web browser that other programs show inside themselves, and the website rules don't reach it.
    /// So it is judged by the program it belongs to. This finds that program, or null when it has gone.
    /// </summary>
    public static RunningProgram? WebViewHost(int processId, Func<int, RunningProgram?> look) => StarterOf(processId, look, IsWebView);

    /// <summary>
    /// Adobe Acrobat's own web pages come from these. They are part of Acrobat, so they go by its rule while Acrobat started
    /// them, and count as an app on no list otherwise.
    /// </summary>
    /// <param name="details">The file's own details (see <see cref="ProgramFacts"/>).</param>
    public static bool IsWebPart(string fullPath, string details)
    {
        var file = fullPath[(fullPath.Replace('/', '\\').LastIndexOf('\\') + 1)..];
        return new[] { "AcroCEF", "RdrCEF" }.Any(p => file.Equals(p + ".exe", StringComparison.OrdinalIgnoreCase) || details.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first program up the line that isn't a part (<paramref name="isPart"/>) itself, or null when it has gone.</summary>
    public static RunningProgram? StarterOf(int processId, Func<int, RunningProgram?> look, Func<string, bool> isPart)
    {
        var current = look(processId);
        for (var depth = 0; current is not null && depth < 10; depth++)
        {
            // Windows reuses process numbers: a "parent" that started later is some other program.
            if (look(current.ParentId) is not { Path: { } path } parent || parent.Started > current.Started) return null;
            if (!isPart(path)) return parent;
            current = parent;
        }
        return null;
    }

    /// <summary>True for one of Windows' own programs, in the Windows folder, that may show web content.</summary>
    public static bool IsWindowsWebViewHost(string hostPath, SystemFolders folders)
    {
        var path = hostPath.Replace('/', '\\');
        return WindowsWebViewHosts.Contains(path[(path.LastIndexOf('\\') + 1)..]) &&
               (path.StartsWith(Path.Combine(folders.Windows, "SystemApps").Replace('/', '\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(Path.Combine(folders.Windows, "ImmersiveControlPanel").Replace('/', '\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True for FocusGuard's own tray program, directly in its install folder.</summary>
    public static bool IsOwnWebViewHost(string hostPath, SystemFolders folders) =>
        string.Equals(hostPath.Replace('/', '\\'), folders.InstallDir.Replace('/', '\\').TrimEnd('\\') + @"\FocusGuard.Tray.exe", StringComparison.OrdinalIgnoreCase);

    private static string? BelowProgramFiles(string fullPath, SystemFolders folders)
    {
        var path = (fullPath ?? "").Replace('/', '\\');
        foreach (var root in new[] { folders.ProgramFiles, folders.ProgramFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var prefix = root.TrimEnd('\\') + "\\";
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return path[prefix.Length..];
        }
        return null;
    }

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>A short name only where a word starts, so "OMEN" isn't found inside "ChromeNative" but is in "OMENCommandCenter"; longer ones anywhere.</summary>
    private static bool IsIn(string text, string part) => part.Length > 5 ? Has(text, part) :
        System.Text.RegularExpressions.Regex.IsMatch(text, $@"(?<![A-Za-z]){System.Text.RegularExpressions.Regex.Escape(part)}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
