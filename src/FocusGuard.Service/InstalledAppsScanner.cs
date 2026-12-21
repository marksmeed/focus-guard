using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Xml.Linq;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Finds the programs installed on the PC, so the parent can sort them before they are ever opened:
/// shortcuts in the Start menu (all users and each user's own) and Store apps in Program Files\WindowsApps.
/// Runs shortly after start-up and then every 6 hours.
/// </summary>
public sealed class InstalledAppsScanner : BackgroundService
{
    private static readonly TimeSpan FirstScan = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ScanInterval = TimeSpan.FromHours(6);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<InstalledAppsScanner> _log;
    private readonly string _windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private readonly string _installDir = AppContext.BaseDirectory;

    public InstalledAppsScanner(LimiterRuntime runtime, ILogger<InstalledAppsScanner> log)
    {
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = FirstScan;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
            delay = ScanInterval;
            try
            {
                var apps = await Task.Run(Scan, stoppingToken);
                _runtime.AddInstalledApps(apps);
                _log.LogInformation("Found {Count} installed programs", apps.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Could not list installed programs");
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _runtime.FlushSeenApps();
        return base.StopAsync(cancellationToken);
    }

    private List<InstalledApp> Scan()
    {
        var found = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in StartMenuApps().Concat(StoreApps()))
        {
            if (!app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (Essentials.IsEssential(app.Path, _windowsDir, _installDir)) continue;
            if (LooksLikeUninstaller(app)) continue;
            found.TryAdd(app.Path, app);
        }
        return found.Values.ToList();
    }

    private static bool LooksLikeUninstaller(InstalledApp app)
    {
        var exe = Path.GetFileNameWithoutExtension(app.Path);
        return exe.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
            || exe.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
            || app.DisplayName.Contains("uninstall", StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<InstalledApp> StartMenuApps()
    {
        var folders = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
        };
        var usersRoot = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments)) is { } publicDir
            ? Path.GetDirectoryName(publicDir)
            : null;
        if (usersRoot is not null && Directory.Exists(usersRoot))
        {
            foreach (var profile in SafeDirectories(usersRoot))
                folders.Add(Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));
        }

        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var lnk in SafeFiles(folder, "*.lnk"))
            {
                var target = ResolveShortcut(lnk);
                if (target is null || !File.Exists(target)) continue;
                yield return new InstalledApp(target, Path.GetFileNameWithoutExtension(lnk));
            }
        }
    }

    /// <summary>Store apps: one entry per app in the newest version of each package (frameworks and resources skipped).</summary>
    private IEnumerable<InstalledApp> StoreApps()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        if (!Directory.Exists(root)) yield break;

        var newest = new Dictionary<string, (Version Version, string Dir)>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in SafeDirectories(root))
        {
            var parts = Path.GetFileName(dir).Split('_');
            if (parts.Length < 5 || !Version.TryParse(parts[1], out var version)) continue;
            if (!File.Exists(Path.Combine(dir, "AppxManifest.xml"))) continue;
            if (!newest.TryGetValue(parts[0], out var known) || version > known.Version) newest[parts[0]] = (version, dir);
        }

        foreach (var (_, dir) in newest.Values)
        {
            List<InstalledApp> apps;
            try
            {
                apps = ReadManifest(dir);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not read the manifest in {Dir}", dir);
                continue;
            }
            foreach (var app in apps) yield return app;
        }
    }

    private static List<InstalledApp> ReadManifest(string dir)
    {
        var doc = XDocument.Load(Path.Combine(dir, "AppxManifest.xml"));
        var root = doc.Root!;
        var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
        if (props?.Elements().Any(e => e.Name.LocalName is "Framework" or "ResourcePackage" && e.Value.Trim() == "true") == true)
            return new();
        var packageName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;

        var result = new List<InstalledApp>();
        foreach (var app in root.Descendants().Where(e => e.Name.LocalName == "Application"))
        {
            var exe = app.Attribute("Executable")?.Value;
            if (string.IsNullOrWhiteSpace(exe)) continue;
            var path = Path.Combine(dir, exe.Replace('/', '\\'));
            if (!File.Exists(path)) continue;
            var visual = app.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            if (visual?.Attribute("AppListEntry")?.Value == "none") continue; // Hidden from the Start menu.
            var name = Readable(visual?.Attribute("DisplayName")?.Value) ?? Readable(packageName) ?? FileDescription(path)
                ?? Path.GetFileNameWithoutExtension(path);
            result.Add(new InstalledApp(path, name));
        }
        return result;
    }

    /// <summary>Names like "ms-resource:AppName" point into a resource file; treat them as missing.</summary>
    private static string? Readable(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : name.Trim();

    private static string? FileDescription(string path)
    {
        try
        {
            var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
            return string.IsNullOrWhiteSpace(d) ? null : d.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeDirectories(string root)
    {
        try { return Directory.GetDirectories(root); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string root, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(root, pattern, new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string? ResolveShortcut(string lnkPath)
    {
        object? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            var target = sb.ToString();
            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);
    }
}
