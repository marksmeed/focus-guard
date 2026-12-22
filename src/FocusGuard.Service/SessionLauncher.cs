using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FocusGuard.Service;

/// <summary>
/// Starts a program as the signed-in user in each active Windows session. Used after an update to bring the tray
/// icon back, because the updater runs as SYSTEM and a plain Process.Start would put it on an invisible desktop.
/// </summary>
internal static class SessionLauncher
{
    public static void StartInEverySession(string exePath, Action<string> log)
    {
        if (!File.Exists(exePath)) return;
        foreach (var session in ActiveSessions(log)) Start(exePath, session, log);
    }

    /// <summary>Starts a program as the user of one session.</summary>
    public static void Start(string exePath, int sessionId, Action<string> log, string? argument = null)
    {
        try
        {
            StartAsSessionUser(exePath, sessionId, argument);
            log($"Started {(argument is null ? "the tray icon" : "FocusGuard.Tray " + argument)} in session {sessionId}");
        }
        catch (Exception ex)
        {
            log($"Could not start the tray icon in session {sessionId}: {ex.Message}");
        }
    }

    /// <summary>Sessions someone is using now (not ones left signed in behind another user).</summary>
    public static List<int> ActiveSessions(Action<string> log) => Sessions(log, onlyActive: true);

    /// <summary>Every session, including ones left signed in behind another user.</summary>
    public static List<int> AllSessions() => Sessions(_ => { }, onlyActive: false);

    private static List<int> Sessions(Action<string> log, bool onlyActive)
    {
        var active = new List<int>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var sessions, out var count))
        {
            log($"Could not list sessions ({new Win32Exception().Message})");
            return active;
        }
        try
        {
            var size = Marshal.SizeOf<WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WtsSessionInfo>(sessions + i * size);
                if (!onlyActive || info.State == WtsActive) active.Add(info.SessionId);
            }
        }
        finally
        {
            WTSFreeMemory(sessions);
        }
        return active;
    }

    private static void StartAsSessionUser(string exePath, int sessionId, string? argument)
    {
        if (!WTSQueryUserToken(sessionId, out var token)) throw new Win32Exception();
        var environment = IntPtr.Zero;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, false)) throw new Win32Exception();
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = @"winsta0\default" };
            var commandLine = $"\"{exePath}\"" + (argument is null ? "" : " " + argument);
            if (!CreateProcessAsUser(token, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                    CreateUnicodeEnvironment, environment, Path.GetDirectoryName(exePath), ref startup, out var process))
                throw new Win32Exception();
            CloseHandle(process.hProcess);
            CloseHandle(process.hThread);
        }
        finally
        {
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            CloseHandle(token);
        }
    }

    private const int WtsActive = 0;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public string? WinStationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int sessionId, out IntPtr token);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, string commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string? currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
