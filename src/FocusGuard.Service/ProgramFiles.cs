using System.Collections.Concurrent;
using System.Diagnostics;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Reads who signed a program, what its file details say and who owns it, remembering the answers until the file changes.</summary>
internal static class ProgramFiles
{
    public static readonly SystemFolders Folders = new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

    private static readonly ProgramLookup Lookup = new(FactsFor, NativeMethods.TrustedPackageFolder);
    private static readonly ConcurrentDictionary<string, ProgramFacts> Facts = new(StringComparer.OrdinalIgnoreCase);
    [ThreadStatic] private static OneLook? _look;

    /// <summary>
    /// While this is open, each file and its folder are read once, however many programs run from it and however often they
    /// are asked about, and what started what is listed once. For one look at everything that runs, on one thread. Before
    /// an answer counts for a running program, <see cref="IsWhatWasRead"/> must say that its file is the one that was read.
    /// </summary>
    public static IDisposable StartLook() => _look = new OneLook();

    private sealed class OneLook : IDisposable
    {
        public readonly Dictionary<string, string?> Keys = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, bool?> Engines = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, int>? Parents;
        public void Dispose() => _look = null;
    }

    /// <summary>
    /// Whether the file is still the one that this look's answers are about. If not they are dropped, so the next question
    /// reads it again. Always yes outside a look, where every question reads the file.
    /// </summary>
    public static bool Unchanged(string path)
    {
        if (_look is not { } look || !look.Keys.TryGetValue(path, out var known) || KeyNow(path) == known) return true;
        Drop(look, path);
        return false;
    }

    private static void Drop(OneLook look, string path)
    {
        look.Keys.Remove(path);
        look.Engines.Remove(path);
    }

    /// <summary>
    /// <see cref="Unchanged"/>, for a program whose own file was just seen to be at its path. The stamp comes from the file
    /// that was opened for that, so the two are compared and it needn't be opened again. Without one the file is read again.
    /// </summary>
    public static bool IsWhatWasRead(string path, string? stamp)
    {
        if (stamp is null || _look is not { } look || look.Keys.GetValueOrDefault(path) is not { } known) return Unchanged(path);
        if (known.EndsWith("|" + stamp, StringComparison.Ordinal)) return true;
        Drop(look, path);
        return false;
    }

    /// <summary>Every running program and the one that started it.</summary>
    public static Dictionary<int, int> ParentIds() => _look is { } look ? look.Parents ??= NativeMethods.ParentIds() : NativeMethods.ParentIds();

    private static readonly ConcurrentDictionary<string, bool> Placed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ProgramFacts Unknown = new(null, "");

    /// <summary>True for a background program Windows or the hardware needs (see <see cref="PcHelpers"/>).</summary>
    public static bool IsHelper(string path) => PcHelpers.IsHelper(path, Folders, Lookup);

    /// <summary>True for one that is left open though no parent chose that: a helper, or an app on FocusGuard's list.</summary>
    public static bool StaysOpen(string path) => IsHelper(path) || PcHelpers.IsOpenApp(path, Folders, Lookup);

    /// <summary>The same for a running program (see <see cref="IsHelper(int, string)"/>).</summary>
    public static bool StaysOpen(int processId, string path) => IsHelper(processId, path) || PcHelpers.IsOpenApp(path, Folders, Lookup);

    /// <summary>True for one of those that people open themselves, so it stays on the apps list.</summary>
    public static bool IsShown(string path) => PcHelpers.IsShown(path, Folders, Lookup);

    private static readonly ConcurrentDictionary<string, bool> SecurityFound = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ProtectedLock = new();
    private static IReadOnlyCollection<string> _protected = Array.Empty<string>();
    private static long _protectedAt = long.MinValue / 2;

    /// <summary>True for antivirus and other security software, which is never closed (see <see cref="SecuritySoftware"/>).</summary>
    public static bool IsSecuritySoftware(string path)
    {
        if (!SecuritySoftware.IsSecuritySoftware(path, Folders, FactsFor, ProtectedAntivirus)) return false;
        SecurityFound[path] = true;
        return true;
    }

    /// <summary>
    /// True for a program already found to be security software. For the apps list, where checking every program's
    /// signature would take too long.
    /// </summary>
    public static bool IsKnownSecuritySoftware(string path) => SecurityFound.ContainsKey(path);

    /// <summary>The full name of the Store package a program is in, when Windows itself has that package installed there.</summary>
    public static string? TrustedPackage(string path)
    {
        const string store = @"\WindowsApps\";
        path = path.Replace('/', '\\');
        var start = path.IndexOf(store, StringComparison.OrdinalIgnoreCase);
        var end = start < 0 ? -1 : path.IndexOf('\\', start + store.Length);
        if (end < 0) return null;
        var name = path[(start + store.Length)..end];
        return NativeMethods.TrustedPackageFolder(name) is { } folder && path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    /// <summary>What the PC says its maker is, e.g. "HP". Null when it doesn't say. Never sent anywhere.</summary>
    public static string? PcManufacturer => Manufacturer.Value;

    private static readonly Lazy<string?> Manufacturer = new(() =>
    {
        try
        {
            using var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return bios?.GetValue("SystemManufacturer") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    });

    private static FileVersionInfo? VersionInfo(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static readonly ConcurrentDictionary<string, OwnWords?> Words = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a program's own file says about it. Doesn't check who signed it, which takes much longer for a big file.</summary>
    private static OwnWords? WordsOf(string path) => Once(Words, 5000, path, null, () => NativeMethods.OwnWords(path));

    /// <summary>
    /// The name a program's own file gives it, which every decision goes by. Never a shortcut's name, which a person may have chosen.
    /// </summary>
    public static string? OwnName(string path) => WordsOf(path)?.Name;

    private static readonly ConcurrentDictionary<string, string?> WindowsNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name to show people: the program's own, or else the one Windows shows for it. Decisions use <see cref="OwnName"/>.</summary>
    public static string? ShownName(string path) => OwnName(path) ??
        Once(WindowsNames, 5000, path, null, () => VersionInfo(path) is { } v ? OwnWords.NameIn(v.FileDescription, v.ProductName) : null);

    /// <summary>What else is sent about a program nobody knows (see <see cref="UnknownPrograms"/>).</summary>
    /// <param name="storeAnswer">What the Store calls an app.</param>
    /// <param name="mayTell">False for a program the parent blocked or gave times, which isn't named as what opens another.</param>
    public static MoreFacts MoreFacts(string path, CategoryList categories, Func<string, string?> storeAnswer, Func<string, bool> mayTell)
    {
        var words = WordsOf(path);
        var opener = Openers.TryGetValue(path, out var by) && mayTell(by)
            ? UnknownPrograms.OpenerName(new ProgramToExplain(by, OwnName(by), FactsFor(by), StoreCategory: storeAnswer(by)), OwnName(by), categories, Folders) : null;
        return new(words?.Product, words?.Original is { } o && o.EndsWith(".mui", StringComparison.OrdinalIgnoreCase) ? o[..^4] : words?.Original, opener);
    }

    private static readonly ConcurrentDictionary<string, string> Openers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Remembers which program started a running one, until FocusGuard restarts. Nothing for parts of Windows, or for what
    /// Windows itself starts, as that says nothing about a program.
    /// </summary>
    public static void NoteOpener(int processId, Dictionary<int, int> parents)
    {
        static bool OfWindows(string p) => p.StartsWith(Folders.Windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        if (NativeMethods.GetProcessPath(processId) is not { } path || OfWindows(path) || Openers.ContainsKey(path)) return;
        if (Starter(processId, _ => false, parents) is not var (_, opener) || OfWindows(opener) || string.Equals(opener, path, StringComparison.OrdinalIgnoreCase)) return;
        if (Openers.Count > 2000) Openers.Clear();
        Openers[path] = opener;
    }

    /// <summary>
    /// True for a program that was removed, or replaced by a newer version in another folder. One on a drive that isn't
    /// there now, such as a USB stick, or on another computer may come back.
    /// </summary>
    public static bool IsGone(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetPathRoot(path) is not { Length: > 0 } drive) return false;
        // Not File.Exists: that also says no for a file FocusGuard isn't allowed to look at, which is still there.
        try { File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Directory.Exists(drive); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public static string? FileVersion(string path) => WordsOf(path)?.Version;

    /// <summary>The programs Windows is running as protected antivirus, looked up at most every 10 seconds.</summary>
    public static IReadOnlyCollection<string> ProtectedAntivirus()
    {
        lock (ProtectedLock)
        {
            if (Environment.TickCount64 - _protectedAt < 10_000) return _protected;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
                using (process)
                    if (NativeMethods.IsProtectedAntivirus(process.Id) && NativeMethods.GetProcessPath(process.Id) is { } path) found.Add(path);
            _protectedAt = Environment.TickCount64;
            return _protected = found;
        }
    }

    /// <summary><see cref="IsHelper(string)"/> for a running program, which in a Store package must have been started as part of that package.</summary>
    public static bool IsHelper(int processId, string path) =>
        IsHelper(path) && (PcHelpers.PackageOf(path, Folders) is not { } package ||
                           string.Equals(NativeMethods.PackageOfProcess(processId), package, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The program a running WebView2 belongs to, when that is one whose web content may be shown: one of Windows' own, a
    /// helper (not an app that only stays open), or an app that <paramref name="isAllowed"/> says the rules allow now. Null otherwise.
    /// </summary>
    public static string? AllowedWebViewHost(int processId, Func<string, bool> isAllowed) =>
        Starter(processId, PcHelpers.IsWebView) is var (hostId, host) &&
        (PcHelpers.IsWindowsWebViewHost(host, Folders) ? !PlacedByPerson(host) : IsHelper(hostId, host) || isAllowed(host)) ? host : null;

    /// <summary>The first of a program's parts: the one that the program itself started.</summary>
    public static int FirstPart(int processId, Func<string, bool> isPart)
    {
        var parents = ParentIds();
        for (var depth = 0; depth < 10 && parents.TryGetValue(processId, out var parent) && NativeMethods.GetProcessPath(parent) is { } path && isPart(path); depth++) processId = parent;
        return processId;
    }

    /// <summary>The program that started this one, past any that are parts themselves. Null when it has gone or its file isn't its own.</summary>
    public static (int Id, string Path)? Starter(int processId, Func<string, bool> isPart, Dictionary<int, int>? parents = null)
    {
        parents ??= ParentIds();
        var hostId = 0;
        RunningProgram? Look(int id)
        {
            hostId = id;
            return parents.TryGetValue(id, out var parent) && NativeMethods.GetProcessStart(id) is { } started
                ? new RunningProgram(parent, started, NativeMethods.GetProcessPath(id)) : null;
        }
        if (PcHelpers.StarterOf(processId, Look, isPart)?.Path is not { } host || NativeMethods.RunsFrom(hostId, host, out var stamp) != OwnFile.Yes) return null;
        IsWhatWasRead(host, stamp); // What was read before it was seen to be this program's own file doesn't count.
        return (hostId, host);
    }

    /// <summary>
    /// Windows' own files belong to TrustedInstaller or SYSTEM. True for one that belongs to an administrator or a user,
    /// so was put there by a person. False when the owner can't be read. Only for the Windows folder: Store packages that
    /// an administrator installed belong to Administrators, however genuine they are.
    /// </summary>
    public static bool PlacedByPerson(string path)
    {
        return Once(Placed, 5000, path, false, () =>
        {
            var owner = new FileInfo(path).GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value;
            return owner is not null && (owner == "S-1-5-32-544" || owner.StartsWith("S-1-5-21-", StringComparison.Ordinal) ||
                                           owner.StartsWith("S-1-12-1-", StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// Reads something about a file and remembers it until the file changes. Gives <paramref name="unknown"/>, and remembers
    /// nothing, when it can't be read or when another file took its place in the meantime.
    /// </summary>
    private static T Once<T>(ConcurrentDictionary<string, T> answers, int most, string path, T unknown, Func<T> read)
    {
        if (KeyFor(path) is not { } key) return unknown;
        if (answers.TryGetValue(key, out var known)) return known;
        try
        {
            var answer = read();
            if (KeyNow(path) != key) return unknown;
            if (answers.Count > most) answers.Clear();
            return answers[key] = answer;
        }
        catch
        {
            return unknown; // Tried again next time.
        }
    }

    /// <summary>Who signed a program, when the signature counts (see <see cref="NativeMethods.TrustedPublisher"/>).</summary>
    public static string? Publisher(string path) => Signed(path).Publisher;

    /// <summary>Reads who signed a program again the next time it is asked for.</summary>
    public static void Forget(string path)
    {
        if (KeyFor(path) is { } key) Facts.TryRemove(key, out _);
    }

    /// <summary>True for a background part of an app that nobody opens themselves (see <see cref="AppParts"/>).</summary>
    public static bool IsAppPart(string path) => AppParts.MayBePart(path, WordsOf(path)?.Details ?? "") && Signed(path) is var f && AppParts.IsPart(path, f.Publisher, f.Details);

    /// <summary>The rule of the app that a crash helper or updater goes with, if any.</summary>
    public static Rule? AppRuleForPart(string path, RuleEngine engine, LimiterConfig config) => AppParts.MayBePart(path, WordsOf(path)?.Details ?? "") && Signed(path) is var f
        ? AppParts.AppRule(path, f.Publisher, f.Details, config.Rules, Publisher, p => engine.MatchApp(AppFor(p, config))) : null;

    /// <summary>What the rules need to know about a program. Its signer and fingerprint take a while to read, so only when a rule asks for them.</summary>
    public static AppInfo AppFor(string path, LimiterConfig config)
    {
        var exe = new AppInfo(path).ExeName;
        bool Named(Rule r) => r.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase);
        var signer = config.Rules.Any(r => r.Publishers.Count > 0 || (r.SignedBy.Count > 0 && Named(r)));
        var print = config.Rules.Any(r => r.Sha256 is not null && Named(r) && AppFolders.Matches(r, path));
        return new AppInfo(path, signer ? Publisher(path) : null, print ? Sha256(path) : null);
    }

    private static readonly ConcurrentDictionary<string, string?> Prints = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The file's fingerprint, or null when it can't be read.</summary>
    public static string? Sha256(string path) => Once(Prints, 1000, path, null, () =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
    });

    /// <summary>True for a part of OneDrive, going by Microsoft's signature and what the file says it is.</summary>
    public static bool IsOneDrive(string path)
    {
        var facts = FactsFor(path);
        return Signers.IsBy(facts.Publisher, "Microsoft Corporation") && facts.Details.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) && facts.HasBrowserEngine is false;
    }

    private static readonly ConcurrentDictionary<string, bool> Setups = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True for FocusGuard's own Setup, wherever it was downloaded to (see <see cref="SetupSignature"/>).</summary>
    public static bool IsOwnSetup(string path) => SetupSignature.MayBeSetup(path) && Once(Setups, 500, path, false, () =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SetupSignature.IsSetup(file);
    });

    /// <summary>True for any FocusGuard Setup, also one from before they were signed, to keep it off the apps list.</summary>
    public static bool IsAnyOwnSetup(string path) => SetupSignature.MayBeSetup(path) && (IsOwnSetup(path) || SetupSignature.IsUnsignedSetup(Sha256(path)));

    /// <summary>
    /// A program's signer and details, and whether a browser engine is beside it. That last part is looked up each time,
    /// because an engine can be put there without the program's own file changing.
    /// </summary>
    public static ProgramFacts FactsFor(string path) => Signed(path) with { Engine = new(() => BrowserEngine(path)) };

    private static bool? BrowserEngine(string path)
    {
        if (_look is not { } look) return HasBrowserEngine(path);
        return look.Engines.TryGetValue(path, out var known) ? known : look.Engines[path] = HasBrowserEngine(path);
    }

    private static ProgramFacts Signed(string path) => Once(Facts, 5000, path, Unknown, () =>
    {
        var details = NativeMethods.OwnWords(path)?.Details ?? "";
        return new ProgramFacts(NativeMethods.TrustedPublisher(path), details);
    });

    private static bool? HasBrowserEngine(string path)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            return folder is not null && Directory.EnumerateDirectories(folder).Prepend(folder)
                .Any(f => File.Exists(Path.Combine(f, "chrome.dll")) || File.Exists(Path.Combine(f, "xul.dll")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // Can't tell.
        }
    }

    /// <summary>
    /// Changes when the file is replaced or altered: its path, size, dates and <see cref="NativeMethods.FileStamp"/>.
    /// Where the disk keeps no journal, answers are only remembered for a minute. Null when there is no such file.
    /// </summary>
    public static string? KeyFor(string path)
    {
        if (_look is not { } look) return KeyNow(path);
        return look.Keys.TryGetValue(path, out var known) ? known : look.Keys[path] = KeyNow(path);
    }

    /// <summary>The same, always read from the disk.</summary>
    public static string? KeyNow(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            var stamp = NativeMethods.FileStamp(path) ?? "minute " + Environment.TickCount64 / 60_000;
            return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{info.CreationTimeUtc.Ticks}|{stamp}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
