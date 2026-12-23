namespace FocusGuard.Core;

public enum StartedBy
{
    /// <summary>Opened from the desktop, the Start menu or the taskbar.</summary>
    Person,
    /// <summary>Started by Windows, for example at a set time to look for updates.</summary>
    Windows,
    /// <summary>Started by another program, or by one that has gone.</summary>
    Program,
}

/// <summary>The app a running program belongs to, and what started that app.</summary>
/// <param name="Id">The app's main process. The program itself, unless it is a part of the app.</param>
public sealed record Origin(int Id, RunningProgram App, StartedBy By)
{
    /// <summary>
    /// Finds the app, past its own parts: a browser and many other apps start themselves several times over, and a
    /// WebView2 is the web part of the program that started it. Null when the program has gone.
    /// </summary>
    /// <param name="desktop">Windows' explorer.exe.</param>
    /// <param name="serviceHost">Windows' svchost.exe, which runs the Task Scheduler among others.</param>
    public static Origin? Of(int processId, Func<int, RunningProgram?> look, string desktop, string serviceHost)
    {
        if (look(processId) is not { Path: { } path } app) return null;
        for (var depth = 0; depth < 20; depth++)
        {
            var isWebView = PcHelpers.IsWebView(path);
            // Windows reuses process numbers: a "parent" that started later is some other program.
            if (look(app.ParentId) is not { Path: { } above } parent || parent.Started > app.Started)
                // A web part left behind by an app that has closed has nothing to tell the child about.
                return new(processId, app, isWebView ? StartedBy.Windows : IsStoreApp(path) ? StartedBy.Person : StartedBy.Program);
            if (!isWebView && !Same(above, path))
                return new(processId, app, IsStoreApp(path) || Same(above, desktop) ? StartedBy.Person : Same(above, serviceHost) ? StartedBy.Windows : StartedBy.Program);
            (processId, app, path) = (app.ParentId, parent, above);
        }
        return new(processId, app, StartedBy.Program);
    }

    /// <summary>Windows starts Store apps for the person, so there is no telling. Better one message too many.</summary>
    private static bool IsStoreApp(string path) => path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Many programs start by themselves, most of them in the first minutes after signing in. The ones the rules don't allow
/// are closed without a countdown or a pop-up each, and the child gets one short message instead. An app the child opens
/// is still explained the usual way. Everything closed is in Activity either way.
/// </summary>
public sealed class QuietStart
{
    /// <summary>How long after signing in programs may still be starting by themselves.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>What starts this soon after signing in counts as starting by itself, however it was opened.</summary>
    public static readonly TimeSpan Settling = TimeSpan.FromSeconds(90);

    /// <summary>A helper that another program starts again this soon after it was closed is still starting by itself.</summary>
    public static readonly TimeSpan ComesBack = TimeSpan.FromMinutes(10);

    private readonly HashSet<int> _wasOpen = new();
    private readonly Dictionary<string, DateTime> _closed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Notes a program that is open and allowed, or left open. If that ends, the child may be using it, so it gets the usual warning.
    /// </summary>
    public void NoteOpen(int processId) => _wasOpen.Add(processId);

    /// <summary>True when a program that isn't allowed should be closed quietly. A part of an app goes by its app.</summary>
    /// <param name="listed">Whether the parent has a rule for the app at a path, so the child probably knows it by name.</param>
    /// <param name="signedInAt">When the person signed in. Null when Windows didn't say: then nothing is quiet.</param>
    /// <param name="find">Finds the app it belongs to. Only asked when it matters.</param>
    public bool Applies(int processId, Func<string, bool> listed, DateTime? signedInAt, DateTime now, Func<Origin?> find)
    {
        if (signedInAt is not { } signedIn || _wasOpen.Contains(processId)) return false;
        if (find() is not { App: { Path: { } path } app } origin || app.Started < signedIn || _wasOpen.Contains(origin.Id)) return false;
        var startingUp = now >= signedIn && now - signedIn <= Window;
        if (!(startingUp && app.Started - signedIn <= Settling))
        {
            if (origin.By == StartedBy.Person || listed(path)) return false;
            if (origin.By == StartedBy.Program && !startingUp && !(_closed.TryGetValue(path, out var last) && now - last <= ComesBack)) return false;
        }
        if (_closed.Count > 1000) _closed.Clear();
        _closed[path] = now;
        return true;
    }

    /// <summary>Forgets programs that have closed.</summary>
    public void KeepOnly(IReadOnlySet<int> running) => _wasOpen.IntersectWith(running);

    /// <summary>The one message, e.g. "FocusGuard closed 6 programs that started by themselves."</summary>
    public static string Message(int programs) =>
        $"FocusGuard closed {(programs == 1 ? "a program that started by itself" : $"{programs} programs that started by themselves")}. You don't need to do anything.";
}

/// <summary>Decides when the tray shows that one message: once things have settled, and once each time someone signs in.</summary>
public sealed class QuietMessage
{
    /// <summary>Nothing more has been closed for this long.</summary>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(20);
    /// <summary>But don't wait longer than this after the first.</summary>
    public static readonly TimeSpan AtMost = TimeSpan.FromMinutes(2);

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _first, _last;
    private bool _told;

    /// <summary>Takes in what has just been closed quietly. Returns the message when it is time to show it.</summary>
    public string? Next(IEnumerable<BlockEvent> closed, DateTimeOffset now)
    {
        if (_told) return null;
        foreach (var e in closed)
        {
            if (_names.Count == 0) _first = now;
            if (_names.Add(e.ItemName)) _last = now;
        }
        if (_names.Count == 0 || (now - _last < Settled && now - _first < AtMost)) return null;
        _told = true;
        return QuietStart.Message(_names.Count);
    }
}
