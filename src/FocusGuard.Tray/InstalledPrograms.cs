using System.ComponentModel;
using System.Diagnostics;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Tray;

/// <summary>
/// Windows' own list of installed apps, and starting what removes one. Read and run as the person signed in, never by
/// the service, as when it is done from Windows Settings.
/// </summary>
internal static class InstalledPrograms
{
    private const string Entries = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Packages = @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static readonly (string Name, RegistryHive Hive, RegistryView View)[] Places =
    {
        ("PC", RegistryHive.LocalMachine, RegistryView.Registry64), ("PC32", RegistryHive.LocalMachine, RegistryView.Registry32), ("User", RegistryHive.CurrentUser, RegistryView.Registry64),
    };

    /// <summary>Every app that can be uninstalled. What can't be read is left out.</summary>
    public static List<InstalledProgram> Read()
    {
        string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var windows = Folder(Environment.SpecialFolder.Windows);
        var shared = new[]
        {
            windows, Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86), Folder(Environment.SpecialFolder.CommonApplicationData),
            Folder(Environment.SpecialFolder.LocalApplicationData), Folder(Environment.SpecialFolder.ApplicationData), Folder(Environment.SpecialFolder.UserProfile), Folder(Environment.SpecialFolder.Desktop),
        }.Where(f => f.Length > 0).ToList();
        var found = new List<InstalledProgram>();
        foreach (var (place, hive, view) in Places)
            Try(() =>
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var entries = root.OpenSubKey(Entries);
                foreach (var name in entries?.GetSubKeyNames() ?? Array.Empty<string>())
                    Try(() =>
                    {
                        using var entry = entries!.OpenSubKey(name);
                        if (entry is not null && FromEntry(entry, name, windows, shared) is { } program) found.Add(program with { Key = place + "|" + name });
                    });
            });
        Try(() =>
        {
            using var packages = Registry.CurrentUser.OpenSubKey(Packages);
            foreach (var name in packages?.GetSubKeyNames() ?? Array.Empty<string>())
                if (Uninstall.IsPackage(name)) found.Add(new(name.Split('_')[0], null, Array.Empty<string>(), "", "", name));
        });
        return found.DistinctBy(p => p.Package ?? p.Name + "|" + p.File + "|" + p.Arguments, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static InstalledProgram? FromEntry(RegistryKey entry, string key, string windows, List<string> shared)
    {
        string? Text(string value) => entry.GetValue(value) as string;
        bool On(string value) => entry.GetValue(value) is int and not 0;
        // FocusGuard has its own way, which asks for the PIN. An update or a part of another app has a parent.
        if (Text("DisplayName")?.Trim() is not { Length: > 0 } name || key.Equals("FocusGuard", StringComparison.OrdinalIgnoreCase) || On("SystemComponent") || On("NoRemove") || Text("ParentKeyName") is not null) return null;
        if (Uninstall.Command(Text("UninstallString"), On("WindowsInstaller"), key, Path.Combine(windows, "System32"), File.Exists) is not var (file, arguments)) return null;
        var icon = Text("DisplayIcon")?.Trim().Trim('"').Split(',')[0].Trim('"');
        // A launcher's own folder isn't the folder of the games it removes.
        var folders = (arguments.Contains("://", StringComparison.Ordinal) ? new[] { Text("InstallLocation") } : new[] { Text("InstallLocation"), FolderOf(icon), FolderOf(file) }).Select(f => Uninstall.OwnFolder(f, shared))
            .Where(f => f is not null && !(f + "\\").StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)).Select(f => f!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new(name, Text("Publisher")?.Trim(), folders, file, arguments);
    }

    private static string? FolderOf(string? file)
    {
        try { return Path.GetDirectoryName(file); }
        catch (ArgumentException) { return null; }
    }

    private static void Try(Action read)
    {
        try { read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
    }

    /// <summary>Whether it has gone from Windows' list. False when that can't be read.</summary>
    public static bool HasGone(InstalledProgram program)
    {
        try
        {
            if (program.Package is { } package)
            {
                using var packages = Registry.CurrentUser.OpenSubKey(Packages);
                if (packages is null) return false;
                using var one = packages.OpenSubKey(package);
                return one is null;
            }
            if (program.Key?.Split('|', 2) is not [var place, var name]) return false;
            var (_, hive, view) = Places.First(p => p.Name == place);
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var entries = root.OpenSubKey(Entries);
            if (entries is null) return false;
            using var entry = entries.OpenSubKey(name);
            // Some leave an empty entry behind.
            return entry?.GetValue("UninstallString") is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>Starts the uninstaller. Null when the parent said no to Windows' question about changes to the PC.</summary>
    public static Process? Start(InstalledProgram program)
    {
        ProcessStartInfo start;
        if (program.Package is { } package)
        {
            if (!Uninstall.IsPackage(package)) throw new InvalidOperationException("That isn’t the name of a Store app.");
            start = new(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var part in new[] { "-NoProfile", "-NonInteractive", "-Command", $"$ProgressPreference = 'SilentlyContinue'; Remove-AppxPackage -Package '{package}'" }) start.ArgumentList.Add(part);
        }
        // Through the shell, so that Windows asks when it needs an administrator.
        else if (program.OneAccount)
        {
            // For this account alone, so it never needs an administrator.
            start = new(program.File, program.Arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program.File) };
            start.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
        }
        else start = new(program.File, program.Arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(program.File) };
        try { return Process.Start(start) ?? throw new InvalidOperationException("It didn’t start."); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; }
    }
}
