using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// Asks a blocked app that FocusGuard was stopped from closing to close itself the normal way: its main window gets
/// closing its window, as clicking its X would. That can work even while something else is stopping FocusGuard from
/// closing the program. The app is matched by id AND start time, so a reused id can't close the wrong program, and each
/// app is asked at most once per step, so a "save your work?" prompt isn't re-shown endlessly. A window of a program run
/// as administrator can't be closed this way (Windows stops it); the lock still comes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class StuckClose
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr handle, out long created, out long exit, out long kernel, out long user);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);
    private const uint QueryLimited = 0x1000;
    private const uint Logoff = 0x00000000, ForceIfHung = 0x00000010;

    /// <summary>The highest step already asked for each app (by id and start), so it isn't asked again at the same step.</summary>
    private readonly Dictionary<(int Id, long Start), int> _asked = new();

    public void Ask(IReadOnlyList<CloseNormally>? apps)
    {
        apps ??= Array.Empty<CloseNormally>();
        foreach (var gone in _asked.Keys.Where(k => apps.All(a => a.Pid != k.Id || a.StartTicks != k.Start)).ToList()) _asked.Remove(gone);
        foreach (var app in apps)
        {
            var key = (app.Pid, app.StartTicks);
            if (_asked.TryGetValue(key, out var done) && done >= app.Attempt) continue;
            if (StartOf(app.Pid) != app.StartTicks) continue; // The id now belongs to a different program.
            _asked[key] = app.Attempt;
            try
            {
                using var p = Process.GetProcessById(app.Pid);
                p.CloseMainWindow(); // WM_CLOSE to its main window; returns false and does nothing if it has none.
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { } // Already gone.
        }
    }

    /// <summary>The child pressed "Close the app": ask every window of the listed apps to close, now, matching id and start.</summary>
    public void Force(IReadOnlyList<CloseNormally>? apps)
    {
        foreach (var app in apps ?? Array.Empty<CloseNormally>())
        {
            if (StartOf(app.Pid) != app.StartTicks) continue;
            try
            {
                using var p = Process.GetProcessById(app.Pid);
                p.CloseMainWindow();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        }
    }

    /// <summary>The child chose to sign out instead (unsaved work in the stuck app is lost).</summary>
    public static void SignOut() => ExitWindowsEx(Logoff | ForceIfHung, 0);

    /// <summary>The process's creation time as a FILETIME, the same value the service sent, or -1 if it can't be read.</summary>
    private static long StartOf(int id)
    {
        var handle = OpenProcess(QueryLimited, false, id);
        if (handle == IntPtr.Zero) return -1;
        try { return GetProcessTimes(handle, out var created, out _, out _, out _) ? created : -1; }
        finally { CloseHandle(handle); }
    }
}
