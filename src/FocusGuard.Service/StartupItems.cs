using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>One entry that opens a program when someone signs in.</summary>
/// <param name="Place">The account's SID, or <see cref="StartupItems.Machine"/> for one shared by every account.</param>
/// <param name="Kind">Where Windows keeps it: "Run", "Run32", "StartupFolder", "Store" or "Task".</param>
/// <param name="Name">Its name there. For "Store", the package family and the task, with a backslash between. For "Task", its path in Task Scheduler.</param>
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

    /// <summary>The entries shared by every account.</summary>
    /// <param name="failed">Told about each list or entry that couldn't be read. The others are still returned.</param>
    public static List<StartupItem> ForMachine(Action<Exception> failed)
    {
        var items = new List<StartupItem>();
        Try(() => AddRun(items, Machine, "Run", Registry.LocalMachine, RunPath, Expand, failed), failed);
        Try(() => AddRun(items, Machine, "Run32", Registry.LocalMachine, Run32Path, Expand, failed), failed);
        Try(() => AddFolder(items, Machine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), failed), failed);
        Try(() => StartupTasks.Add(items, Machine, Expand, RealProgram, failed), failed);
        return items;
    }

    /// <summary>One entry, list or account that can't be read or changed mustn't stop the rest.</summary>
    private static void Try(Action action, Action<Exception> failed)
    {
        try { action(); }
        catch (Exception ex) { failed(ex); }
    }

    /// <summary>One account's own entries. Empty when the account isn't signed in, because its settings aren't loaded.</summary>
    public static List<StartupItem> ForUser(string sid, Action<Exception> failed)
    {
        var items = new List<StartupItem>();
        if (ProfileFolder(sid) is not { } profile) return items;
        string ExpandForUser(string text) => Expand(text
            .Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase)
            .Replace("%APPDATA%", profile + @"\AppData\Roaming", StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", profile + @"\AppData\Local", StringComparison.OrdinalIgnoreCase));

        Try(() => AddRun(items, sid, "Run", Registry.Users, $@"{sid}\{RunPath}", ExpandForUser, failed), failed);
        Try(() =>
        {
            using var folders = Registry.Users.OpenSubKey($@"{sid}\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (folders?.GetValue("Startup", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string startup)
                AddFolder(items, sid, ExpandForUser(startup), failed);
        }, failed);
        Try(() => AddStore(items, sid, failed), failed);
        Try(() => StartupTasks.Add(items, sid, ExpandForUser, RealProgram, failed), failed);
        return items;
    }

    private static string Expand(string text) => Environment.ExpandEnvironmentVariables(text);

    private static void AddRun(List<StartupItem> items, string place, string kind, RegistryKey root, string path, Func<string, string> expand, Action<Exception> failed)
    {
        using var key = root.OpenSubKey(path);
        if (key is null) return;
        foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
            Try(() =>
            {
                if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command &&
                    StartupApps.Read(expand(command), File.Exists) is { } found) items.Add(new StartupItem(place, kind, name, RealProgram(found)));
            }, failed);
    }

    private static void AddFolder(List<StartupItem> items, string place, string folder, Action<Exception> failed)
    {
        if (folder.Length < 3 || folder[1] != ':' || !Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
            Try(() =>
            {
                var target = Path.GetExtension(file).ToLowerInvariant() switch
                {
                    ".lnk" => InstalledAppsScanner.ResolveShortcut(file),
                    ".exe" => file,
                    _ => null,
                };
                if (target is not null && StartupApps.Read($"\"{target}\"", File.Exists) is { } found)
                    items.Add(new StartupItem(place, "StartupFolder", Path.GetFileName(file), RealProgram(found)));
            }, failed);
    }

    /// <summary>The app itself, when the entry opens its updater: the newest "app-1.2.3" folder next to it has the program.</summary>
    private static string RealProgram(StartupCommand command)
    {
        var program = Path.GetFullPath(command.Program);
        if (command.Starts is not { } starts || Path.GetDirectoryName(program) is not { } folder) return program;
        return Directory.EnumerateDirectories(folder, "app-*").Select(d => Path.Combine(d, starts)).Append(Path.Combine(folder, starts))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? program;
    }

    private static void AddStore(List<StartupItem> items, string sid, Action<Exception> failed)
    {
        using var packages = Registry.Users.OpenSubKey($@"{sid}_Classes\{StorePath}");
        if (packages is null) return;
        foreach (var family in packages.GetSubKeyNames().Where(StartupApps.IsPackageFamily))
            Try(() => AddPackage(items, sid, packages, family), failed);
    }

    private static void AddPackage(List<StartupItem> items, string sid, RegistryKey packages, string family)
    {
        using var package = packages.OpenSubKey(family);
        var tasks = new List<string>();
        foreach (var task in package?.GetSubKeyNames() ?? Array.Empty<string>())
            using (var key = package!.OpenSubKey(task))
                if (key?.GetValue("State") is int) tasks.Add(task);
        if (tasks.Count == 0) return;
        foreach (var startup in InPackage(family).Where(s => tasks.Contains(s.TaskId, StringComparer.OrdinalIgnoreCase) && File.Exists(s.Program)))
            items.Add(new StartupItem(sid, "Store", $@"{family}\{startup.TaskId}", startup.Program));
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

    /// <summary>The folder of an account on this PC, such as C:\Users\Sam.</summary>
    internal static string? ProfileFolder(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        return key?.GetValue("ProfileImagePath") as string;
    }

    // ---------- Turning them off and on ----------

    /// <summary>Whether Windows has it turned off, and whether that looks like FocusGuard's doing.</summary>
    public static (bool Off, bool Ours) State(string id)
    {
        var (place, kind, name) = Split(id);
        // Task Scheduler doesn't say who turned a task off. FocusGuard's note does: without one, it is left alone.
        if (kind == StartupTasks.Kind) return StartupTasks.IsOff(name) ? (true, true) : (false, false);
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
    public static void Stop(string id, string shownName, string program)
    {
        var (place, kind, name) = Split(id);
        if (kind == StartupTasks.Kind)
        {
            if (!StartupTasks.Exists(name)) return;
            Note(id, new StartupNote(Array.Empty<byte>(), shownName, program));
            StartupTasks.SetOn(name, false);
            return;
        }
        if (kind == "Store")
        {
            using var task = OpenStore(place, name, writable: true);
            if (task is null) return;
            Note(id, new StartupNote(Array.Empty<byte>(), shownName, program));
            task.SetValue("State", StoreOffByUser, RegistryValueKind.DWord);
            return;
        }
        using var key = OpenApproved(place, kind, writable: true);
        if (key is null) return;
        Note(id, new StartupNote(key.GetValue(name) as byte[] ?? Array.Empty<byte>(), shownName, program));
        key.SetValue(name, Off, RegistryValueKind.Binary);
    }

    /// <summary>Puts it back as it was. The note stays until <see cref="Forget"/>.</summary>
    public static void TurnBackOn(string id)
    {
        var (place, kind, name) = Split(id);
        if (kind == StartupTasks.Kind)
        {
            StartupTasks.SetOn(name, true);
            return;
        }
        if (kind == "Store")
        {
            using var task = OpenStore(place, name, writable: true);
            task?.SetValue("State", StoreOn, RegistryValueKind.DWord);
            return;
        }
        using var key = OpenApproved(place, kind, writable: true);
        var before = Notes().GetValueOrDefault(id)?.Before;
        if (before is { Length: > 0 }) key?.SetValue(name, before, RegistryValueKind.Binary);
        else key?.DeleteValue(name, throwOnMissingValue: false);
    }

    /// <summary>
    /// Puts back everything FocusGuard turned off in this place, unless someone has chosen for themselves since. What
    /// can't be reached now, such as an account that isn't signed in, keeps its note for later.
    /// </summary>
    public static void PutBackAll(string place, Action<Exception> failed)
    {
        foreach (var id in Notes().Keys.Where(id => Split(id).Place == place)) Try(() => PutBack(id), failed);
    }

    public static void PutBack(string id)
    {
        var (place, kind, _) = Split(id);
        if (!IsLoaded(place, kind)) return;
        var (off, ours) = State(id);
        if (StartupApps.Decide(stop: false, parentHere: false, noted: true, off, ours) == StartupStep.PutBack) TurnBackOn(id);
        Forget(id);
    }

    /// <summary>True when the settings can be changed now. An account's are only loaded while it is signed in.</summary>
    private static bool IsLoaded(string place, string kind)
    {
        if (place == Machine || kind == StartupTasks.Kind) return true;
        using var key = Registry.Users.OpenSubKey(kind == "Store" ? place + "_Classes" : place);
        return key is not null;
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

    /// <summary>Everything FocusGuard has turned off: how it was, its name and its program.</summary>
    public static Dictionary<string, StartupNote> Notes()
    {
        var notes = new Dictionary<string, StartupNote>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.LocalMachine.OpenSubKey(NotesKey);
        foreach (var id in key?.GetValueNames() ?? Array.Empty<string>())
        {
            if (id.Split('|').Length >= 3 && key!.GetValue(id) is string text && StartupNote.Read(text) is { } note) notes[id] = note;
        }
        return notes;
    }

    private static void Note(string id, StartupNote note)
    {
        using var key = Registry.LocalMachine.CreateSubKey(NotesKey);
        if (key.GetValue(id) is null) key.SetValue(id, note.Write(), RegistryValueKind.String);
    }

    /// <summary>Keeps the program in a note up to date: an app's folder can change with its version.</summary>
    public static void NoteProgram(string id, string program)
    {
        if (Notes().GetValueOrDefault(id) is not { } note || note.Program == program) return;
        using var key = Registry.LocalMachine.OpenSubKey(NotesKey, writable: true);
        key?.SetValue(id, (note with { Program = program }).Write(), RegistryValueKind.String);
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
    /// loaded for a moment. Each account, and each of its two settings files, is tried on its own.
    /// </summary>
    public static void PutBackEverything(Action<Exception> failed)
    {
        Try(() =>
        {
            RegistryAccess.EnablePrivilege("SeBackupPrivilege");
            RegistryAccess.EnablePrivilege("SeRestorePrivilege");
        }, failed);
        foreach (var place in Notes().Keys.Select(id => Split(id).Place).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var loaded = new List<string>();
            try
            {
                if (place != Machine && Regex.IsMatch(place, @"^S-1-[0-9-]+$") && ProfileFolder(place) is { } profile)
                {
                    Try(() => Load(place, Path.Combine(profile, "NTUSER.DAT"), loaded), failed);
                    Try(() => Load(place + "_Classes", Path.Combine(profile, @"AppData\Local\Microsoft\Windows\UsrClass.dat"), loaded), failed);
                }
                PutBackAll(place, failed);
            }
            finally
            {
                foreach (var name in loaded) Try(() => Unload(name), failed);
            }
        }
    }

    private static void Load(string name, string file, List<string> loaded)
    {
        using (var there = Registry.Users.OpenSubKey(name))
            if (there is not null) return; // Signed in.
        var error = RegLoadKey(HKeyUsers, name, file);
        if (error != 0) throw new System.ComponentModel.Win32Exception(error);
        loaded.Add(name);
    }

    /// <summary>A file left loaded could stop the account signing in properly, so this tries for a few seconds.</summary>
    private static void Unload(string name)
    {
        var error = 0;
        for (var i = 0; i < 20; i++)
        {
            if ((error = RegUnLoadKey(HKeyUsers, name)) == 0) return;
            Thread.Sleep(250);
        }
        throw new System.ComponentModel.Win32Exception(error);
    }

    private static readonly IntPtr HKeyUsers = new(unchecked((int)0x80000003));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegLoadKey(IntPtr key, string subKey, string file);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegUnLoadKey(IntPtr key, string subKey);
}
