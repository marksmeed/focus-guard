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

    // ---------- Signature checks (WinVerifyTrust) ----------

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;          // 2 = no UI
        public uint RevocationChecks;  // 0 = none (works offline)
        public uint UnionChoice;       // 1 = file
        public IntPtr FileInfo;
        public uint StateAction;       // 0 = ignore
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr window, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WinTrustData data);

    /// <summary>True when the file carries a valid code signature that Windows trusts (not just a certificate).</summary>
    public static bool HasTrustedSignature(string path)
    {
        var file = new WinTrustFileInfo { StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(), FilePath = path };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2, RevocationChecks = 0, UnionChoice = 1, FileInfo = filePtr, StateAction = 0,
                // WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000) | WTD_REVOCATION_CHECK_NONE (0x10): never go online, so a
                // scan never waits on the network and works the same offline.
                ProvFlags = 0x00001000 | 0x00000010,
            };
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }

    /// <summary>The subject of a file's code-signing certificate, only if the signature is valid and trusted.</summary>
    public static string? TrustedPublisher(string path)
    {
        if (!HasTrustedSignature(path)) return null;
        try { return System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path).Subject; }
        catch { return null; }
    }

    /// <summary>True for a program validly signed by Microsoft.</summary>
    public static bool IsSignedByMicrosoft(string path) =>
        FocusGuard.Core.Signers.IsBy(TrustedPublisher(path), "Microsoft Corporation");

    // ---------- Store packages ----------

    [DllImport("kernelbase.dll", CharSet = CharSet.Unicode)] // kernel32 doesn't have this one
    private static extern int GetStagedPackageOrigin(string packageFullName, out int origin);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetStagedPackagePathByFullName(string packageFullName, ref uint length, StringBuilder? path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder? name);

    /// <summary>
    /// The folder a Store package is installed in, by its full name. Null when Windows doesn't have that package, or it
    /// neither came with Windows nor from the Store (for example one a person signed themselves).
    /// </summary>
    public static string? TrustedPackageFolder(string packageFullName)
    {
        const int inbox = 2, store = 3;
        try
        {
            if (GetStagedPackageOrigin(packageFullName, out var origin) != 0 || origin is not (inbox or store)) return null;
            uint length = 0;
            GetStagedPackagePathByFullName(packageFullName, ref length, null);
            if (length == 0) return null;
            var path = new StringBuilder((int)length);
            return GetStagedPackagePathByFullName(packageFullName, ref length, path) == 0 ? path.ToString() : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>What Windows says about a package, for check-app.</summary>
    public static string DescribePackage(string packageFullName)
    {
        try
        {
            var result = GetStagedPackageOrigin(packageFullName, out var origin);
            uint length = 0;
            var pathResult = GetStagedPackagePathByFullName(packageFullName, ref length, null);
            return $"origin={origin} (result {result}), path length={length} (result {pathResult}), folder={TrustedPackageFolder(packageFullName) ?? "(none)"}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return ex.Message;
        }
    }

    /// <summary>The full name of the package a process runs as part of, or null when it isn't part of one.</summary>
    public static string? PackageOfProcess(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            uint length = 0;
            GetPackageFullName(handle, ref length, null);
            if (length == 0) return null;
            var name = new StringBuilder((int)length);
            return GetPackageFullName(handle, ref length, name) == 0 ? name.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---------- Protected antivirus ----------

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr process, int informationClass, out uint information, uint size);

    /// <summary>
    /// True when Windows runs this process as protected antivirus, which it only does for programs signed with a
    /// certificate Microsoft gives to antivirus makers.
    /// </summary>
    public static bool IsProtectedAntivirus(int processId)
    {
        const int protectionLevelInfo = 7;
        const uint antimalwareLight = 3;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return false;
        try
        {
            return GetProcessInformation(handle, protectionLevelInfo, out var level, sizeof(uint)) && level == antimalwareLight;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---------- What started a process ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

    /// <summary>Every running process and the one that started it.</summary>
    public static Dictionary<int, int> ParentIds()
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == new IntPtr(-1)) return parents;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return parents;
    }

    public static DateTime? GetProcessStart(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            return GetProcessTimes(handle, out var created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Full path of a process's program, or null if it cannot be read (it exited, or it is protected).</summary>
    public static string? GetProcessPath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = 32768;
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    public static int? GetPipeClientProcess(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) =>
        GetNamedPipeClientProcessId(pipe, out var id) ? (int)id : null;

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool RefreshPolicyEx(bool machine, uint options);

    [DllImport("ntdll.dll")]
    private static extern int NtUpdateWnfStateData(in ulong name, byte[] data, uint length, IntPtr type, IntPtr scope, uint matchingStamp, uint checkStamp);

    /// <summary>
    /// Tells programs that this PC's policies changed. Chrome and Edge listen for this and read theirs again within a
    /// second or two; without it they only look every 15 minutes. Returns false if Windows refused.
    /// </summary>
    /// <remarks>
    /// The documented way is to refresh Group Policy, but on a PC with no Group Policy of its own (nearly every home
    /// PC) Windows then finds nothing to do and tells nobody, even when forced. So this publishes the notice that
    /// Group Policy itself sends when it is done (the one behind RegisterGPNotification). The forced refresh stays as
    /// a second way, in case a version of Windows changes the first.
    /// </remarks>
    public static bool AnnouncePolicyChange()
    {
        var told = false;
        try { told = NtUpdateWnfStateData(MachinePolicyChanged, Array.Empty<byte>(), 0, IntPtr.Zero, IntPtr.Zero, 0, 0) == 0; }
        catch (EntryPointNotFoundException) { }
        return RefreshPolicyEx(true, ForceRefresh) && told;
    }

    private const uint ForceRefresh = 1; // RP_FORCE
    private const ulong MachinePolicyChanged = 0x0D891E2AA3BC0875; // WNF_GPOL_SYSTEM_CHANGES

    [DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong time);

    /// <summary>Time since Windows started, not counting sleep, in 100 ns units (0 if unavailable).</summary>
    public static ulong AwakeTime() => QueryUnbiasedInterruptTime(out var t) ? t : 0;

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int sessionId, out IntPtr token);

    /// <summary>The SID of the user signed in to a session (stays the same if the account is renamed), or null.</summary>
    public static string? GetSessionUserSid(int sessionId)
    {
        if (!WTSQueryUserToken(sessionId, out var token)) return null;
        try
        {
            using var identity = new System.Security.Principal.WindowsIdentity(token);
            return identity.User?.Value;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(token);
        }
    }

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
