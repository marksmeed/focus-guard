using FocusGuard.Core;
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] char[] name, ref int size);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    // ---------- File details ----------

    /// <summary>Only what is in the file itself.</summary>
    private const uint OwnFileOnly = 0x02; // FILE_VER_GET_NEUTRAL

    [DllImport("version.dll", EntryPoint = "GetFileVersionInfoSizeExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFileVersionInfoSizeEx(uint flags, string file, out uint handle);

    [DllImport("version.dll", EntryPoint = "GetFileVersionInfoExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetFileVersionInfoEx(uint flags, string file, uint handle, uint size, byte[] data);

    [DllImport("version.dll", EntryPoint = "VerQueryValueW", CharSet = CharSet.Unicode)]
    private static extern bool VerQueryValue(IntPtr data, string name, out IntPtr value, out uint length);

    /// <summary>What is written in a program's own file, which its signature covers. Null when there is nothing.</summary>
    public static OwnWords? OwnWords(string path)
    {
        var size = GetFileVersionInfoSizeEx(OwnFileOnly, path, out _);
        if (size is 0 or > 1024 * 1024) return null;
        var data = new byte[size];
        if (!GetFileVersionInfoEx(OwnFileOnly, path, 0, size, data)) return null;
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var block = pin.AddrOfPinnedObject();
            // The languages the file says it has, then the usual ones, for files that say it wrongly.
            var languages = new List<string>();
            if (VerQueryValue(block, @"\VarFileInfo\Translation", out var list, out var bytes))
                for (var i = 0; i + 4 <= bytes; i += 4)
                    languages.Add($"{(ushort)Marshal.ReadInt16(list, i):X4}{(ushort)Marshal.ReadInt16(list, i + 2):X4}");
            languages.AddRange(new[] { "040904B0", "040904E4", "04090000", "000004B0" });
            foreach (var language in languages.Take(20))
            {
                string Read(string name) => VerQueryValue(block, $@"\StringFileInfo\{language}\{name}", out var text, out var length) && length > 0
                    ? (Marshal.PtrToStringUni(text, (int)length) ?? "").Split('\0')[0] : "";
                var words = new OwnWords(Read("FileDescription"), Read("ProductName"), Read("OriginalFilename"), Read("InternalName"), Read("FileVersion"));
                if (words.Details.Length > 0) return words;
            }
            return null;
        }
        finally
        {
            pin.Free();
        }
    }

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

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr providerData, uint signer, bool counterSigner, uint counterSignerIndex);

    [DllImport("wintrust.dll")]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);

    /// <summary>
    /// The subject of a file's code-signing certificate. Only when the signature is valid, Windows trusts it, and the
    /// authority at the top of its chain is one Microsoft lists (see <see cref="FocusGuard.Core.SigningRoots"/>).
    /// </summary>
    public static string? TrustedPublisher(string path)
    {
        const uint verify = 1, close = 2;
        var file = new WinTrustFileInfo { StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(), FilePath = path };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var data = new WinTrustData
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
            UiChoice = 2, RevocationChecks = 0, UnionChoice = 1, FileInfo = filePtr, StateAction = verify,
            // WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000) | WTD_REVOCATION_CHECK_NONE (0x10): never go online, so a
            // scan never waits on the network and works the same offline.
            ProvFlags = 0x00001000 | 0x00000010,
        };
        Marshal.StructureToPtr(file, filePtr, false);
        try
        {
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data) == 0 ? SignerFrom(data.StateData) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            data.StateAction = close;
            WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
            Marshal.DestroyStructure<WinTrustFileInfo>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }

    /// <summary>Reads the signer from the chain Windows has just checked, so both answers are about the same signature.</summary>
    private static string? SignerFrom(IntPtr state)
    {
        const int chainLengthOffset = 12; // CRYPT_PROVIDER_SGNR: its size (4 bytes), a FILETIME (8), then the chain's length
        var provider = WTHelperProvDataFromStateData(state);
        if (provider == IntPtr.Zero) return null;
        var signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
        if (signer == IntPtr.Zero) return null;
        var length = Marshal.ReadInt32(signer, chainLengthOffset);
        if (length < 1) return null;
        using var top = CertificateAt(signer, (uint)length - 1);
        if (top is null || !FocusGuard.Core.SigningRoots.IsKnown(top.RawData)) return null;
        using var own = CertificateAt(signer, 0);
        return own?.Subject;
    }

    private static System.Security.Cryptography.X509Certificates.X509Certificate2? CertificateAt(IntPtr signer, uint index)
    {
        var entry = WTHelperGetProvCertFromChain(signer, index);
        if (entry == IntPtr.Zero) return null;
        var context = Marshal.ReadIntPtr(entry, IntPtr.Size); // CRYPT_PROVIDER_CERT: its size, then the certificate
        return context == IntPtr.Zero ? null : new(context);
    }

    // ---------- Telling when a file has changed ----------

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    /// <summary>
    /// The file's number on its disk and the number of its last change in the disk's own journal. Windows gives every
    /// change a new number. Null when the disk keeps no journal (a USB stick, for example).
    /// </summary>
    public static string? FileStamp(string path)
    {
        const uint readAttributes = 0x80, shareAll = 7, openExisting = 3;
        try
        {
            using var file = CreateFile(path, readAttributes, shareAll, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
            return file.IsInvalid ? null : FileStamp(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? FileStamp(Microsoft.Win32.SafeHandles.SafeFileHandle file)
    {
        const uint readFileUsnData = 0x000900EB;
        var record = new byte[1024];
        if (!DeviceIoControl(file, readFileUsnData, IntPtr.Zero, 0, record, record.Length, out var size, IntPtr.Zero) || size < 48) return null;
        // USN_RECORD_V2 has 8-byte file numbers and USN_RECORD_V3 has 16-byte ones; the file's, its folder's, then the change.
        var idSize = BitConverter.ToUInt16(record, 4) switch { 2 => 8, 3 => 16, _ => 0 };
        if (idSize == 0) return null;
        var change = BitConverter.ToInt64(record, 8 + 2 * idSize);
        return change == 0 ? null : Convert.ToHexString(record, 8, idSize) + "|" + change;
    }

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

    // ---------- When someone signed in ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SessionTimes // WTSINFOW
    {
        public int State;
        public int SessionId;
        public uint IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressedBytes, OutgoingCompressedBytes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string StationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string UserName;
        public long Connected, Disconnected, LastInput, SignedIn, Current;
    }

    /// <summary>When the person in a session signed in. Unlocking or waking the PC doesn't change it. Null when Windows doesn't say.</summary>
    public static DateTime? GetSignInTime(int sessionId)
    {
        const int sessionInfo = 24; // WTSSessionInfo
        if (!WTSQuerySessionInformation(WtsCurrentServer, sessionId, sessionInfo, out var buffer, out var bytes)) return null;
        try
        {
            if (bytes < Marshal.SizeOf<SessionTimes>()) return null;
            var signedIn = Marshal.PtrToStructure<SessionTimes>(buffer).SignedIn;
            return signedIn > 0 ? DateTime.FromFileTimeUtc(signedIn) : null;
        }
        finally
        {
            WTSFreeMemory(buffer);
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

    [ThreadStatic] private static char[]? _path; // Kept, because every program is asked for its path each second.

    /// <summary>Full path of a process's program, or null if it cannot be read (it exited, or it is protected).</summary>
    public static string? GetProcessPath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var name = _path ??= new char[32768];
            var size = name.Length;
            return QueryFullProcessImageName(handle, 0, name, ref size) ? new string(name, 0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, ref IntPtr value, int size, IntPtr returned);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr value, int size, out int needed);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string line, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    /// <summary>The parts of the command line a program was started with, or null when Windows doesn't say.</summary>
    public static List<string>? CommandLineParts(int processId)
    {
        if (CommandLine(processId) is not { Length: > 0 } line) return null; // An empty one would give this program's own.
        var parts = CommandLineToArgvW(line, out var count);
        if (parts == IntPtr.Zero) return null;
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(parts, i * IntPtr.Size)) ?? "").ToList(); }
        finally { LocalFree(parts); }
    }

    private static string? CommandLine(int processId)
    {
        const int commandLine = 60;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        var buffer = IntPtr.Zero;
        try
        {
            NtQueryInformationProcess(process, commandLine, IntPtr.Zero, 0, out var size);
            if (size is <= 0 or > 1024 * 1024) return null;
            buffer = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(process, commandLine, buffer, size, out _) != 0) return null;
            // A UNICODE_STRING: its length in bytes, then a pointer to the text, which follows in the same buffer.
            return Marshal.ReadIntPtr(buffer, IntPtr.Size) is var text && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, (ushort)Marshal.ReadInt16(buffer) / 2) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    /// <summary>
    /// Whether the file at this path is the one the process was started from. Windows can keep giving the old path after a
    /// folder is renamed, so the path alone doesn't say. Also yes for a program that has closed and for one that
    /// Windows itself protects.
    /// </summary>
    public static OwnFile RunsFrom(int processId, string path) => RunsFrom(processId, path, out _);

    /// <param name="stamp">The <see cref="FileStamp(string)"/> of the very file that was compared, or null when there is none.</param>
    public static OwnFile RunsFrom(int processId, string path, out string? stamp)
    {
        stamp = null;
        const uint queryInformation = 0x400, execute = 0x1000A0, shareAll = 7, openExisting = 3; // execute = SYNCHRONIZE | FILE_EXECUTE | FILE_READ_ATTRIBUTES
        const int imageFileMapping = 44, notTheSame = unchecked((int)0xC0000001), noSuchProcess = 87;
        var process = OpenProcess(queryInformation, false, processId);
        if (process == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == noSuchProcess || IsProtected(processId) ? OwnFile.Yes : OwnFile.NotConfirmed;
        try
        {
            using var file = CreateFile(path, execute, shareAll, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
            if (file.IsInvalid) return OwnFile.NotConfirmed;
            stamp = FileStamp(file);
            var handle = file.DangerousGetHandle();
            return NtQueryInformationProcess(process, imageFileMapping, ref handle, IntPtr.Size, IntPtr.Zero) switch
            {
                // One that is just closing may already have let go of its file, which could look the same. Not seen for certain.
                0 => OwnFile.Yes, notTheSame when !HasEnded(process) => OwnFile.No, _ => OwnFile.NotConfirmed,
            };
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool HasEnded(IntPtr process)
    {
        const uint stillActive = 259;
        return GetExitCodeProcess(process, out var code) && code != stillActive;
    }

    /// <summary>True for a program that Windows protects from every other, which it only does for ones Microsoft approved.</summary>
    private static bool IsProtected(int processId)
    {
        const int protectionLevelInfo = 7;
        const uint none = 0xFFFFFFFE;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return false;
        try
        {
            return GetProcessInformation(handle, protectionLevelInfo, out var level, sizeof(uint)) && level != none;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessExtendedBasicInformation
    {
        public IntPtr Size;
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
        public uint Flags;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, ref ProcessExtendedBasicInformation value, int size, out int needed);

    /// <summary>True when Windows already has the process part-way through ending. A hung driver can leave it stuck like this until a restart.</summary>
    private static bool IsEnding(int processId)
    {
        const int basicInformation = 0;
        const uint isDeleting = 0x4; // PROCESS_EXTENDED_BASIC_INFORMATION Flags: IsProcessDeleting is the third bit.
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return false;
        try
        {
            var size = Marshal.SizeOf<ProcessExtendedBasicInformation>();
            var info = new ProcessExtendedBasicInformation { Size = (IntPtr)size };
            return NtQueryInformationProcess(handle, basicInformation, ref info, size, out _) == 0 && (info.Flags & isDeleting) != 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// True when no program could close this one: Windows protects it (some copy protection and security software), or it is
    /// already ending. A close being refused for one of these isn't anyone getting round FocusGuard, so it shouldn't alert a parent.
    /// </summary>
    public static bool CannotBeClosedByAnyone(int processId) => IsProtected(processId) || IsEnding(processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    /// <summary>The Windows session of the program at the other end of a pipe.</summary>
    public static int? GetPipeClientSession(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) =>
        GetNamedPipeClientSessionId(pipe, out var id) ? (int)id : null;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    public static int? GetPipeClientProcess(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) =>
        GetNamedPipeClientProcessId(pipe, out var id) ? (int)id : null;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    /// <summary>The Windows session of the program that made a pipe.</summary>
    public static int? GetPipeServerSession(Microsoft.Win32.SafeHandles.SafePipeHandle pipe) =>
        GetNamedPipeServerSessionId(pipe, out var id) ? (int)id : null;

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

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSDisconnectSession(IntPtr server, int sessionId, bool wait);

    private static Task<bool>? _disconnecting;

    /// <summary>
    /// Puts Windows' sign-in screen in front of a session, and waits up to 3 seconds for it. Its programs keep running.
    /// Call from one thread at a time.
    /// </summary>
    public static bool DisconnectSession(int sessionId)
    {
        // One that never returns must not hold up the caller, nor leave more and more threads waiting.
        if (_disconnecting is { IsCompleted: false }) return WTSDisconnectSession(WtsCurrentServer, sessionId, false);
        _disconnecting = Task.Run(() => WTSDisconnectSession(WtsCurrentServer, sessionId, true));
        return _disconnecting.Wait(TimeSpan.FromSeconds(3)) && _disconnecting.Result;
    }

    /// <summary>True only when Windows says the session's screen is locked.</summary>
    public static bool IsSessionLocked(int sessionId)
    {
        const int sessionInfoEx = 25, flagsOffset = 16, locked = 0; // WTSINFOEX: its level, then the session's id, state and flags
        if (!WTSQuerySessionInformation(WtsCurrentServer, sessionId, sessionInfoEx, out var buffer, out var bytes)) return false;
        try
        {
            return bytes >= flagsOffset + sizeof(int) && Marshal.ReadInt32(buffer) == 1 && Marshal.ReadInt32(buffer, flagsOffset) == locked;
        }
        finally
        {
            WTSFreeMemory(buffer);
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
