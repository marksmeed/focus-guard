namespace FocusGuard.Core;

/// <summary>What a program's file says about itself. Both come from inside a file whose signature has been checked, so
/// renaming or moving the file doesn't change them.</summary>
/// <param name="Publisher">The signer's certificate subject, only when the signature is valid. Null otherwise.</param>
/// <param name="Details">The description, product name and original file name from the file's details, in one text.</param>
public sealed record ProgramFacts(string? Publisher, string Details);

/// <summary>
/// Background programs outside the Windows folder that Windows, or the PC's own hardware, needs: graphics, sound and
/// touchpad helpers, Windows' own Store packages and the browser updaters. When apps on no list are blocked they are left
/// alone, unless a parent has put one on a list.
/// A program counts only in its maker's own folder in Program Files (which needs administrator rights to change) and
/// signed by that maker, so putting a game in the folder, or a renamed copy anywhere, doesn't make it one.
/// </summary>
public static class PcHelpers
{
    /// <param name="Folder">Below either Program Files folder, ending in a backslash.</param>
    /// <param name="Signer">Must be in the signer's certificate subject.</param>
    /// <param name="Details">When set, the file's details must contain one of these.</param>
    private sealed record Maker(string Folder, string Signer, params string[] Details);

    private static readonly Maker[] Makers =
    {
        // Parts of Windows that live in Program Files.
        new(@"Microsoft\EdgeWebView\Application\", "O=Microsoft Corporation", "WebView2"),
        new(@"Microsoft\EdgeUpdate\", "O=Microsoft Corporation", "Edge Update"),
        new(@"Google\Update\", "O=Google LLC", "Google Update"),
        new(@"Google\GoogleUpdater\", "O=Google LLC", "GoogleUpdater", "Google Updater"),

        // Graphics.
        new(@"NVIDIA Corporation\", "O=NVIDIA Corporation"),
        new(@"AMD\", "O=Advanced Micro Devices"),
        new(@"Intel\", "O=Intel"),

        // Sound, touchpads and other parts.
        new(@"Realtek\", "O=Realtek Semiconductor"),
        new(@"Synaptics\", "O=Synaptics"),
        new(@"Elantech\", "O=ELAN"),
        new(@"Dolby\", "O=Dolby Laboratories"),
        new(@"Waves\", "O=Waves"),

        // PC makers: hotkeys, battery, fans and driver updates.
        new(@"Dell\", "O=Dell"),
        new(@"HP\", "O=HP Inc"),
        new(@"Hewlett-Packard\", "O=HP Inc"),
        new(@"Lenovo\", "O=Lenovo"),
        new(@"ASUS\", "O=ASUSTeK"),
        new(@"Acer\", "O=Acer"),

        // Mice, keyboards and headsets.
        new(@"Logitech\", "O=Logitech"),
        new(@"LGHUB\", "O=Logitech"),
        new(@"Corsair\", "O=Corsair"),
        new(@"Razer\", "O=Razer"),
        new(@"SteelSeries\", "O=SteelSeries"),
    };

    /// <summary>
    /// Programs from those makers that open games or web pages themselves, so they stay ordinary apps: GeForce NOW
    /// streams games, AMD's main window has a web browser in it, and Cortex and Omen start games.
    /// </summary>
    private static readonly string[] OrdinaryApps =
    {
        "GeForce NOW", "GeForceNOW", "RadeonSoftware", "Radeon Software", "AMD Software", "Razer Cortex", "RazerCortex", "OMEN",
    };

    /// <summary>
    /// Store packages that are part of Windows or a driver, as "Name_PublisherId". They have no signature of their own to
    /// check (Windows checks the whole package), but only Windows can write to the WindowsApps folder.
    /// A name ending in "." stands for every package that starts with it.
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

    /// <summary>The touch keyboard and handwriting programs, which Windows keeps outside its own folder.</summary>
    private const string InkFolder = @"Common Files\microsoft shared\ink\";

    /// <summary>
    /// True for a program Windows or the hardware needs. <paramref name="facts"/> reads the file, which is slow, so it is
    /// only asked for programs already in one of the folders.
    /// </summary>
    public static bool IsHelper(string fullPath, SystemFolders folders, Func<string, ProgramFacts> facts)
    {
        if (IsInWindowsKeptFolder(fullPath, folders)) return true;
        if (BelowProgramFiles(fullPath, folders) is not { } below) return false;
        var makers = Makers.Where(m => below.StartsWith(m.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (makers.Count == 0) return false;

        var (publisher, details) = facts(fullPath);
        if (publisher is null) return false;
        if (OrdinaryApps.Any(a => Has(details, a) || Has(below[(below.LastIndexOf('\\') + 1)..], a))) return false;
        return makers.Any(m => Has(publisher, m.Signer) && (m.Details.Length == 0 || m.Details.Any(d => Has(details, d))));
    }

    /// <summary>True for helpers known by a folder that only Windows itself writes to, with no signature to check.</summary>
    public static bool IsInWindowsKeptFolder(string fullPath, SystemFolders folders)
    {
        if (BelowProgramFiles(fullPath, folders) is not { } below) return false;
        if (below.StartsWith(InkFolder, StringComparison.OrdinalIgnoreCase)) return true;
        const string store = @"WindowsApps\";
        if (!below.StartsWith(store, StringComparison.OrdinalIgnoreCase)) return false;
        // Name_Version_Architecture_Resource_PublisherId\program.exe
        var end = below.IndexOf('\\', store.Length);
        if (end < 0) return false;
        var parts = below[store.Length..end].Split('_');
        return parts.Length == 5 && Packages.Any(p =>
            string.Equals(parts[4], p.PublisherId, StringComparison.OrdinalIgnoreCase) &&
            (p.Name.EndsWith('.') ? parts[0].StartsWith(p.Name, StringComparison.OrdinalIgnoreCase)
                                  : string.Equals(parts[0], p.Name, StringComparison.OrdinalIgnoreCase)));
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
