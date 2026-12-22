using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>One entry that opens a program when someone signs in.</summary>
/// <param name="Place">The account's SID, or <see cref="StartupItems.Machine"/> for one shared by every account.</param>
/// <param name="Kind">Where Windows keeps it: "Run", "Run32", "StartupFolder" or "Store".</param>
/// <param name="Name">Its name there. For "Store", the package family and the task, with a backslash between.</param>
internal sealed record StartupItem(string Place, string Kind, string Name, string Program)
{
    public string Id => $"{Place}|{Kind}|{Name}";
}

/// <summary>
/// Reads the programs that start with the PC and turns them off and on with the same switches as Task Manager's Startup
/// page, so nothing is deleted and the app itself isn't changed. How each one was before is noted in FocusGuard's own key.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StartupItems
{
    public const string Machine = "machine";
    private const string RunPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private const string StorePath = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    private const string NotesKey = @"SOFTWARE\FocusGuard\StartupApps";
    private const int StoreOffByUser = 1, StoreOn = 2;

    /// <summary>"Off", with no time in it. Task Manager writes the time, which is how someone's own choice is told apart.</summary>
    private static readonly byte[] Off = { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    // ---------- Finding them ----------

    public static List<StartupItem> ForMachine()
    {
        var items = new List<StartupItem>();
        AddRun(items, Machine, "Run", Registry.LocalMachine, RunPath, Expand);
        AddRun(items, Machine, "Run32", Registry.LocalMachine, Run32Path, Expand);
        AddFolder(items, Machine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
        return items;
    }

    /// <summary>One account's own entries. Empty when the account isn't signed in, because its settings aren't loaded.</summary>
    public static List<StartupItem> ForUser(string sid)
    {
        var items = new List<StartupItem>();
        if (ProfileFolder(sid) is not { } profile) return items;
        string ExpandForUser(string text) => Expand(text
            .Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase)
            .Replace("%APPDATA%", profile + @"\AppData\Roaming", StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", profile + @"\AppData\Local", StringComparison.OrdinalIgnoreCase));

        AddRun(items, sid, "Run", Registry.Users, $@"{sid}\{RunPath}", ExpandForUser);
        using (var folders = Registry.Users.OpenSubKey($@"{sid}\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
            if (folders?.GetValue("Startup", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string startup)
                AddFolder(items, sid, ExpandForUser(startup));
        AddStore(items, sid);
        return items;
    }

    private static string Expand(string text) => Environment.ExpandEnvironmentVariables(text);

    private static void AddRun(List<StartupItem> items, string place, string kind, RegistryKey root, string path, Func<string, string> expand)
    {
        using var key = root.OpenSubKey(path);
        if (key is null) return;
        foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
        {
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command) continue;
            if (StartupApps.Read(expand(command), File.Exists) is { } found) items.Add(new StartupItem(place, kind, name, RealProgram(found)));
        }
    }

    private static void AddFolder(List<StartupItem> items, string place, string folder)
    {
        if (folder.Length < 3 || folder[1] != ':' || !Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var target = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".lnk" => InstalledAppsScanner.ResolveShortcut(file),
                ".exe" => file,
                _ => null,
            };
            if (target is not null && StartupApps.Read($"\"{target}\"", File.Exists) is { } found)
                items.Add(new StartupItem(place, "StartupFolder", Path.GetFileName(file), RealProgram(found)));
        }
    }

    /// <summary>The app itself, when the entry opens its updater: the newest "app-1.2.3" folder next to it has the program.</summary>
    private static string RealProgram(StartupCommand command)
    {
        var program = Path.GetFullPath(command.Program);
        if (command.Starts is not { } starts || Path.GetDirectoryName(program) is not { } folder) return program;
        return Directory.EnumerateDirectories(folder, "app-*").Select(d => Path.Combine(d, starts)).Append(Path.Combine(folder, starts))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? program;
    }

    private static void AddStore(List<StartupItem> items, string sid)
    {
        using var packages = Registry.Users.OpenSubKey($@"{sid}_Classes\{StorePath}");
        if (packages is null) return;
        foreach (var family in packages.GetSubKeyNames())
        {
            using var package = packages.OpenSubKey(family);
            var tasks = new List<string>();
            foreach (var task in package?.GetSubKeyNames() ?? Array.Empty<string>())
                using (var key = package!.OpenSubKey(task))
                    if (key?.GetValue("State") is int) tasks.Add(task);
            if (tasks.Count == 0) continue;
            foreach (var startup in InPackage(family).Where(s => tasks.Contains(s.TaskId, StringComparer.OrdinalIgnoreCase) && File.Exists(s.Program)))
                items.Add(new StartupItem(sid, "Store", $@"{family}\{startup.TaskId}", startup.Program));
        }
    }

    /// <summary>The start-up tasks of the newest version of a Store package.</summary>
    private static List<StorePackageStartup> InPackage(string family)
    {
        var cut = family.LastIndexOf('_');
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        if (cut <= 0 || !Directory.Exists(root)) return new();
        try
        {
            var newest = Directory.EnumerateDirectories(root, family[..cut] + "_*_" + family[(cut + 1)..])
                .Where(d => File.Exists(Path.Combine(d, "AppxManifest.xml")))
                .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('_')[1], out var v) ? v : new Version(0, 0)).FirstOrDefault();
            return newest is null ? new() : StartupApps.InManifest(XDocument.Load(Path.Combine(newest, "AppxManifest.xml")), newest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return new();
        }
    }

    private static string? ProfileFolder(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        return key?.GetValue("ProfileImagePath") as string;
    }

    // ---------- Turning them off and on ----------

    /// <summary>Whether Windows has it turned off, and whether that looks like FocusGuard's doing.</summary>
    public static (bool Off, bool Ours) State(string id)
    {
        var (place, kind, name) = Split(id);
        if (kind == "Store")
        {
            using var task = OpenStore(place, name, writable: false);
            var state = task?.GetValue("State") as int?;
            // Anything but "on" is left alone, including on and off set by a work or school policy.
            return (state != StoreOn, state == StoreOffByUser);
        }
        using var key = OpenApproved(place, kind, writable: false);
        var value = key?.GetValue(name) as byte[];
        return (value is { Length: > 0 } && value[0] % 2 == 1, value is not null && value.SequenceEqual(Off));
    }

    /// <summary>Turns it off. How it was is noted first, so being stopped halfway loses nothing.</summary>
    public static void Stop(string id, string shownName)
    {
        var (place, kind, name) = Split(id);
        if (kind == "Store")
        {
            using var task = OpenStore(place, name, writable: true);
            if (task is null) return;
            Note(id, Array.Empty<byte>(), shownName);
            task.SetValue("State", StoreOffByUser, RegistryValueKind.DWord);
            return;
        }
        using var key = OpenApproved(place, kind, writable: true);
        if (key is null) return;
        Note(id, key.GetValue(name) as byte[] ?? Array.Empty<byte>(), shownName);
        key.SetValue(name, Off, RegistryValueKind.Binary);
    }

    /// <summary>Puts it back as it was. The note stays until <see cref="Forget"/>.</summary>
    public static void TurnBackOn(string id)
    {
        var (place, kind, name) = Split(id);
        if (kind == "Store")
        {
            using var task = OpenStore(place, name, writable: true);
            task?.SetValue("State", StoreOn, RegistryValueKind.DWord);
            return;
        }
        using var key = OpenApproved(place, kind, writable: true);
        var before = Notes().GetValueOrDefault(id).Before;
        if (before is { Length: > 0 }) key?.SetValue(name, before, RegistryValueKind.Binary);
        else key?.DeleteValue(name, throwOnMissingValue: false);
    }

    /// <summary>Puts back everything FocusGuard turned off in this place, unless someone has chosen for themselves since.</summary>
    public static void PutBackAll(string place)
    {
        foreach (var id in Notes().Keys.Where(id => Split(id).Place == place))
        {
            var (off, ours) = State(id);
            if (StartupApps.Decide(stop: false, parentHere: false, noted: true, off, ours) == StartupStep.PutBack) TurnBackOn(id);
            Forget(id);
        }
    }

    /// <summary>True when the account's settings can be changed now. They are only loaded while it is signed in.</summary>
    public static bool IsLoaded(string place)
    {
        if (place == Machine) return true;
        using var user = Registry.Users.OpenSubKey(place);
        using var classes = Registry.Users.OpenSubKey(place + "_Classes");
        return user is not null && classes is not null;
    }

    private static RegistryKey? OpenApproved(string place, string kind, bool writable)
    {
        var root = place == Machine ? Registry.LocalMachine : Registry.Users;
        var path = (place == Machine ? "" : place + "\\") + $@"{ApprovedPath}\{kind}";
        return writable ? root.CreateSubKey(path) : root.OpenSubKey(path);
    }

    private static RegistryKey? OpenStore(string sid, string name, bool writable) =>
        Registry.Users.OpenSubKey($@"{sid}_Classes\{StorePath}\{name}", writable);

    // ---------- Notes ----------

    /// <summary>Everything FocusGuard has turned off: how it was, and the name to show a parent.</summary>
    public static Dictionary<string, (byte[] Before, string ShownName)> Notes()
    {
        var notes = new Dictionary<string, (byte[], string)>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.LocalMachine.OpenSubKey(NotesKey);
        foreach (var id in key?.GetValueNames() ?? Array.Empty<string>())
        {
            if (id.Split('|').Length < 3 || key!.GetValue(id) is not string text || text.IndexOf(';') is var cut && cut < 0) continue;
            byte[] before;
            try { before = Convert.FromHexString(text[..cut]); }
            catch (FormatException) { before = Array.Empty<byte>(); }
            notes[id] = (before, text[(cut + 1)..]);
        }
        return notes;
    }

    private static void Note(string id, byte[] before, string shownName)
    {
        using var key = Registry.LocalMachine.CreateSubKey(NotesKey);
        if (key.GetValue(id) is null) key.SetValue(id, Convert.ToHexString(before) + ";" + shownName, RegistryValueKind.String);
    }

    public static void Forget(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(NotesKey, writable: true);
        key?.DeleteValue(id, throwOnMissingValue: false);
    }

    public static (string Place, string Kind, string Name) Split(string id)
    {
        var parts = id.Split('|', 3);
        return (parts[0], parts[1], parts[2]);
    }

    // ---------- Removing FocusGuard ----------

    /// <summary>
    /// Puts everything back when FocusGuard is removed. The child usually isn't signed in then, so their settings are
    /// loaded for a moment.
    /// </summary>
    public static void PutBackEverything()
    {
        foreach (var place in Notes().Keys.Select(id => Split(id).Place).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (IsLoaded(place)) { PutBackAll(place); continue; }
            if (!Regex.IsMatch(place, @"^S-1-[0-9-]+$") || ProfileFolder(place) is not { } profile) continue;
            RegistryAccess.EnablePrivilege("SeBackupPrivilege");
            RegistryAccess.EnablePrivilege("SeRestorePrivilege");
            var loaded = new List<string>();
            try
            {
                foreach (var (name, file) in new[] { (place, @"NTUSER.DAT"), (place + "_Classes", @"AppData\Local\Microsoft\Windows\UsrClass.dat") })
                {
                    var error = RegLoadKey(HKeyUsers, name, Path.Combine(profile, file));
                    if (error != 0) throw new System.ComponentModel.Win32Exception(error);
                    loaded.Add(name);
                }
                PutBackAll(place);
            }
            finally
            {
                foreach (var name in loaded) RegUnLoadKey(HKeyUsers, name);
            }
        }
    }

    private static readonly IntPtr HKeyUsers = new(unchecked((int)0x80000003));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegLoadKey(IntPtr key, string subKey, string file);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegUnLoadKey(IntPtr key, string subKey);
}
