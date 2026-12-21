using System.Runtime.InteropServices;
using System.Text;

namespace FocusGuard.Service;

internal static class NativeMethods
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int WtsUserName = 5;
    private static readonly IntPtr WtsCurrentServer = IntPtr.Zero;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    /// <summary>Full path of a process's program, or null if it cannot be read (it exited, or it is protected).</summary>
    public static string? GetProcessPath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = 1024;
            var sb = new StringBuilder(size);
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    /// <summary>The Windows session of the program at the other end of a pipe.</summary>
    public static int? GetPipeClientSession(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) =>
        GetNamedPipeClientSessionId(pipe, out var id) ? (int)id : null;

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool RefreshPolicyEx(bool machine, uint options);

    /// <summary>
    /// Asks Windows to announce a policy change. Chrome and Edge listen for this and read their policies again;
    /// without it they only look every 15 minutes.
    /// </summary>
    public static bool AnnouncePolicyChange() => RefreshPolicyEx(true, 0);

    /// <summary>The Windows user name signed in to a session, or null for sessions with no user.</summary>
    public static string? GetSessionUserName(int sessionId)
    {
        if (!WTSQuerySessionInformation(WtsCurrentServer, sessionId, WtsUserName, out var buffer, out _)) return null;
        try
        {
            var name = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrEmpty(name) ? null : name;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }
}
