using System.Diagnostics;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>Finds the programs running now for the people FocusGuard limits, and the ones set to start for everyone.</summary>
internal static class RunningPrograms
{
    private static readonly string[] RunKeys =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
    };

    /// <summary>The ones FocusGuard doesn't know and may leave open (see <see cref="RunningScan"/>).</summary>
    /// <param name="also">Programs to look at even when they aren't running.</param>
    public static List<FoundProgram> Unknown(Func<int, bool> isLimited, CategoryList categories, Func<string, string?> storeCategory, IReadOnlyList<string>? also = null)
    {
        var found = new Dictionary<string, FoundProgram>(StringComparer.OrdinalIgnoreCase);
        void Look(string path, Func<bool> isHelper)
        {
            if (found.ContainsKey(path)) return;
            var name = Name(path);
            if (!RunningScan.MayLeaveOpen(path, name, ProgramFiles.FactsFor(path), ProgramFiles.Folders, categories, storeCategory(path))) return;
            if (Essentials.IsEssential(path, ProgramFiles.Folders, ProgramFiles.IsOneDrive) || ProgramFiles.IsSecuritySoftware(path) ||
                ProgramFiles.IsOwnSetup(path) || isHelper()) return;
            var publisher = ProgramFiles.Publisher(path);
            found[path] = new FoundProgram(path, name, publisher, Signers.Organisation(publisher) is null ? ProgramFiles.Sha256(path) : null);
        }

        var sessions = new Dictionary<int, bool>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (process.SessionId == 0 || process.Id == Environment.ProcessId) continue;
                if (!sessions.TryGetValue(process.SessionId, out var limited)) sessions[process.SessionId] = limited = isLimited(process.SessionId);
                if (!limited || NativeMethods.GetProcessPath(process.Id) is not { } path || NativeMethods.RunsFrom(process.Id, path) != OwnFile.Yes) continue;
                var id = process.Id;
                var stamp = ProgramFiles.KeyFor(path);
                if (found.ContainsKey(path)) continue;
                Look(path, () => ProgramFiles.StaysOpen(id, path));
                // What was read only counts if the program's own file was there the whole time.
                if (NativeMethods.RunsFrom(id, path) != OwnFile.Yes || ProgramFiles.KeyFor(path) != stamp) found.Remove(path);
            }
        foreach (var path in StartingWithWindows().Concat((also ?? Array.Empty<string>()).Where(File.Exists))) Look(path, () => ProgramFiles.StaysOpen(path));
        return found.Values.ToList();
    }

    /// <summary>The ones that start for everyone. A person's own list counts for nothing here: they can add to it themselves.</summary>
    private static List<string> StartingWithWindows()
    {
        var commands = new List<string?>();
        void Read(RegistryKey root, string name)
        {
            try
            {
                using var key = root.OpenSubKey(name);
                foreach (var value in key?.GetValueNames() ?? Array.Empty<string>()) commands.Add(key!.GetValue(value) as string);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Not readable: carry on with the rest.
            }
        }
        foreach (var key in RunKeys) Read(Registry.LocalMachine, key);
        var paths = commands.Select(c => RunningScan.ProgramIn(c is null ? null : Environment.ExpandEnvironmentVariables(c)));
        return paths.Concat(InstalledAppsScanner.ShortcutsIn(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)))
            .OfType<string>().Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Name(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription.Trim() : string.IsNullOrWhiteSpace(info.ProductName) ? null : info.ProductName.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
