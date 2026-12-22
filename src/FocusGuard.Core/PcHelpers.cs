namespace FocusGuard.Core;

/// <summary>What a program's file says about itself. Both come from inside a file whose signature has been checked, so
/// renaming or moving the file doesn't change them.</summary>
/// <param name="Publisher">The signer's certificate subject, only when the signature is valid. Null otherwise.</param>
/// <param name="Details">The description, product name and original file name from the file's details, in one text.</param>
/// <param name="HasBrowserEngine">Chrome's or Firefox's engine is in the program's folder or one folder below.</param>
public sealed record ProgramFacts(string? Publisher, string Details, bool HasBrowserEngine = false);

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
/// </summary>
public static class PcHelpers
{
    /// <param name="Folder">Below either Program Files folder, ending in a backslash.</param>
    /// <param name="Companies">The whole name of the company that signed it is one of these.</param>
    /// <param name="Details">
    /// The file's details must contain one of these. Null only for makers of nothing but parts for PCs.
    /// </param>
    private sealed record Maker(string Folder, string[] Companies, string[]? Details);

    private static readonly string[] Microsoft = { "Microsoft Corporation" }, Google = { "Google LLC" }, Hp = { "HP Inc" }, HpDetails = { "HP Hotkey", "HP System Event" };

    private static readonly Maker[] Makers =
    {
        // Parts of Windows and the browsers that live in Program Files.
        new(@"Microsoft\EdgeUpdate\", Microsoft, new[] { "Edge Update" }),
        new(@"Google\Update\", Google, new[] { "Google Update" }),
        new(@"Google\GoogleUpdater\", Google, new[] { "GoogleUpdater", "Google Updater" }),
        new(@"Common Files\microsoft shared\ink\", Microsoft, new[] { "TabTip", "InputPersonalization" }),

        // Graphics, sound and touchpads.
        new(@"NVIDIA Corporation\", new[] { "NVIDIA Corporation" }, null),
        new(@"Realtek\", new[] { "Realtek Semiconductor Corp", "Realtek Semiconductor Corporation" }, null),
        new(@"Synaptics\", new[] { "Synaptics Incorporated", "Synaptics Inc" }, null),
        new(@"Elantech\", new[] { "ELAN Microelectronics Corp", "ELAN Microelectronics Corporation" }, null),
        new(@"Dolby\", new[] { "Dolby Laboratories, Inc." }, null),
        new(@"Waves\", new[] { "Waves Inc", "Waves Audio Ltd" }, null),

        // These companies also make browsers, game launchers or phone-screen programs, so only the parts that run the
        // hardware are named here.
        new(@"AMD\", new[] { "Advanced Micro Devices, Inc." }, new[] { "Settings: Host", "External Events", "User Experience Program" }),
        new(@"Intel\", new[] { "Intel Corporation" }, new[] { "Intel(R) Graphics", "Rapid Storage", "Thunderbolt", "Management and Security" }),
        new(@"Dell\", new[] { "Dell Inc", "Dell Technologies Inc" }, new[] { "SupportAssist", "Dell Peripheral Manager", "Dell Command" }),
        new(@"HP\", Hp, HpDetails),
        new(@"Hewlett-Packard\", Hp, HpDetails),
        new(@"Lenovo\", new[] { "Lenovo" }, new[] { "Lenovo Hotkey", "Lenovo Utility" }),
        new(@"ASUS\", new[] { "ASUSTeK COMPUTER INC." }, new[] { "ASUS Optimization", "Armoury Crate" }),
        new(@"Acer\", new[] { "Acer Incorporated" }, new[] { "Quick Access", "Care Center" }),
        new(@"Logitech\", new[] { "Logitech Inc", "Logitech" }, new[] { "SetPoint", "Logitech Options" }),
        new(@"LGHUB\", new[] { "Logitech Inc", "Logitech" }, new[] { "LGHUB" }),
        new(@"Corsair\", new[] { "Corsair Memory, Inc." }, new[] { "iCUE" }),
        new(@"Razer\", new[] { "Razer USA Ltd" }, new[] { "Razer Synapse", "Razer Central" }),
        new(@"SteelSeries\", new[] { "SteelSeries ApS" }, new[] { "SteelSeries Engine", "SteelSeries GG" }),
    };

    /// <summary>Never a helper, whoever made it: browsers, game streaming, phone screens, and a script runner (Node.js).</summary>
    private static readonly string[] OrdinaryApps =
    {
        "browser", "GeForce NOW", "GeForceNOW", "NVIDIA Web Helper", "Node.js", "Cortex", "OMEN", "GlideX", "Unison", "Mobile Connect",
    };

    /// <summary>
    /// Store packages that are part of Windows or a driver. A name ending in "." stands for every package that starts with it.
    /// </summary>
    private static readonly (string Name, string PublisherId)[] Packages =
    {
        ("MicrosoftWindows.", "cw5n1h2txyewy"), // Widgets, the input and search parts, Cross Device
        ("Microsoft.Windows.", "cw5n1h2txyewy"),
        ("Microsoft.WindowsAppRuntime.", "8wekyb3d8bbwe"),
        ("Microsoft.WinAppRuntime.", "8wekyb3d8bbwe"),
        ("MicrosoftCorporationII.WinAppRuntime.", "8wekyb3d8bbwe"),
        ("Microsoft.WidgetsPlatformRuntime", "8wekyb3d8bbwe"),
        ("Microsoft.SecHealthUI", "8wekyb3d8bbwe"), // Windows Security
        ("NVIDIACorp.NVIDIAControlPanel", "56jybvy8sckqj"),
        ("RealtekSemiconductorCorp.RealtekAudioControl", "dt26b99r8h8gj"),
        ("DolbyLaboratories.DolbyAccess", "rz1tebttyb220"),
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

        if (BelowProgramFiles(fullPath, folders) is not { } below) return false;
        var makers = Makers.Where(m => below.StartsWith(m.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (makers.Count == 0) return false;
        var (publisher, details, isBrowser) = lookup.Facts(fullPath);
        if (publisher is null || isBrowser) return false;
        var file = below[(below.LastIndexOf('\\') + 1)..];
        if (OrdinaryApps.Any(a => Has(details, a) || Has(file, a))) return false;
        return makers.Any(m => m.Companies.Any(c => Signers.IsBy(publisher, c)) && (m.Details is null || m.Details.Any(d => Has(details, d))));
    }

    /// <summary>The full name of the Store package a program is in, when it is one of <see cref="Packages"/>.</summary>
    public static string? PackageOf(string fullPath, SystemFolders folders)
    {
        const string store = @"WindowsApps\";
        if (BelowProgramFiles(fullPath, folders) is not { } below || !below.StartsWith(store, StringComparison.OrdinalIgnoreCase)) return null;
        // Name_Version_Architecture_Resource_PublisherId\program.exe
        var end = below.IndexOf('\\', store.Length);
        if (end < 0) return null;
        var name = below[store.Length..end];
        var parts = name.Split('_');
        return parts.Length == 5 && Packages.Any(p =>
            string.Equals(parts[4], p.PublisherId, StringComparison.OrdinalIgnoreCase) &&
            (p.Name.EndsWith('.') ? parts[0].StartsWith(p.Name, StringComparison.OrdinalIgnoreCase)
                                  : string.Equals(parts[0], p.Name, StringComparison.OrdinalIgnoreCase))) ? name : null;
    }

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
    public static RunningProgram? WebViewHost(int processId, Func<int, RunningProgram?> look)
    {
        var current = look(processId);
        for (var depth = 0; current is not null && depth < 10; depth++)
        {
            // Windows reuses process numbers: a "parent" that started later is some other program.
            if (look(current.ParentId) is not { Path: { } path } parent || parent.Started > current.Started) return null;
            if (!IsWebView(path)) return parent;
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
}
