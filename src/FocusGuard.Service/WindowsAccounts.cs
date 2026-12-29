using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// This PC's own accounts, through Windows itself and never by starting another program. Groups are found by their id,
/// because their names are in Windows' language.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsAccounts(ILogger? log = null) : IWindowsAccounts
{
    private const uint AccountDisabled = 0x2, LockedOut = 0x10, NormalAccount = 0x200, Script = 0x1, PasswordStays = 0x10000;
    /// <summary>A bit for each hour of the week.</summary>
    private const int HourBytes = 21;
    private const int AccessDenied = 5, NotMember = 1377, AlreadyMember = 1378, MoreData = 234, UserExists = 2224, UserNotFound = 2221, PasswordRefused = 2245, LogonTypeRefused = 1385;

    public List<WindowsAccount> Administrators()
    {
        var result = new List<WindowsAccount>();
        nint resume = 0;
        int code;
        do
        {
            code = NetLocalGroupGetMembers(null, GroupName(WellKnownSidType.BuiltinAdministratorsSid), 0, out var buffer, -1, out var read, out _, ref resume);
            if (code is not (0 or MoreData)) throw Failed("Windows wouldn't say who the administrators are", code);
            try
            {
                for (var i = 0; i < read; i++)
                {
                    var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer, i * IntPtr.Size)).Value;
                    if (ParentAccounts.IsWorkAccount(sid)) result.Add(new WindowsAccount(sid, NameOf(sid) ?? sid));
                    else if (Find(sid) is { Disabled: false } account) result.Add(new WindowsAccount(sid, account.Name));
                }
            }
            finally { NetApiBufferFree(buffer); }
        } while (code == MoreData);
        return result;
    }

    public AccountState? Find(string sid)
    {
        // Only this PC's own accounts: a group, or an account from elsewhere, has another machine's name or none.
        if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || Resolve(sid) is not { } full) return null;
        var parts = full.Split('\\');
        if (parts.Length != 2 || !parts[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return null;
        var code = NetUserGetInfo(null, parts[1], 2, out var buffer);
        if (code == UserNotFound) return null;
        if (code != 0) throw Failed("Windows wouldn't say how an account is set up", code);
        try
        {
            var info = Marshal.PtrToStructure<UserInfo2>(buffer);
            // The age is in whole seconds, so this is the same time, give or take one, whenever it is asked.
            return new AccountState(sid, parts[1], (info.Flags & AccountDisabled) != 0, DateTimeOffset.UtcNow.AddSeconds(-info.PasswordAge));
        }
        finally { NetApiBufferFree(buffer); }
    }

    public string? SidOf(string name)
    {
        try { return ((SecurityIdentifier)new NTAccount(Environment.MachineName, name).Translate(typeof(SecurityIdentifier))).Value; }
        catch (IdentityNotMappedException) { return null; }
    }

    public string Create(string name, string password)
    {
        var user = new UserInfo1 { Name = name, Password = password, Privilege = 1, Comment = "Parent's account, made with FocusCollie", Flags = NormalAccount | Script | PasswordStays };
        var code = NetUserAdd(null, 1, ref user, out _);
        if (code != 0) throw Failed("Windows couldn't make the account", code);
        var sid = SidOf(name) ?? throw new AccountException("Windows made the account but couldn't find it again.");
        try { Join(WellKnownSidType.BuiltinUsersSid, sid); }
        catch (Exception) { NetUserDel(null, name); throw; }
        return sid;
    }

    public void Delete(string sid)
    {
        if (NameOf(sid) is { } name && NetUserDel(null, name) is var code and not (0 or UserNotFound)) throw Failed("Windows couldn't remove the account", code);
    }

    public void MakeAdministrator(string sid) => Join(WellKnownSidType.BuiltinAdministratorsSid, sid);

    public void MakeOrdinary(string sid)
    {
        Join(WellKnownSidType.BuiltinUsersSid, sid); // First, so it is never in neither.
        var code = ChangeGroup(WellKnownSidType.BuiltinAdministratorsSid, sid, add: false);
        if (code is not (0 or NotMember)) throw Failed("Windows couldn't change the account", code);
    }

    private static void Join(WellKnownSidType group, string sid)
    {
        var code = ChangeGroup(group, sid, add: true);
        if (code is not (0 or AlreadyMember)) throw Failed("Windows couldn't change the account", code);
    }

    private static int ChangeGroup(WellKnownSidType group, string sid, bool add)
    {
        var id = new SecurityIdentifier(sid);
        var bytes = new byte[id.BinaryLength];
        id.GetBinaryForm(bytes, 0);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var member = pinned.AddrOfPinnedObject();
            return add ? NetLocalGroupAddMembers(null, GroupName(group), 0, ref member, 1) : NetLocalGroupDelMembers(null, GroupName(group), 0, ref member, 1);
        }
        finally { pinned.Free(); }
    }

    public bool PasswordWorks(string sid, string password)
    {
        if (string.IsNullOrEmpty(password) || NameOf(sid) is not { } name) return false;
        const int interactive = 2, network = 3;
        if (LogonUser(name, ".", password, network, 0, out var token)) { CloseHandle(token); return true; }
        // Some PCs don't let their own administrators sign in over a network, which this counts as.
        if (Marshal.GetLastWin32Error() != LogonTypeRefused || !LogonUser(name, ".", password, interactive, 0, out token)) return false;
        CloseHandle(token);
        return true;
    }

    public void SetPassword(string sid, string password)
    {
        var name = NameOf(sid) ?? throw new AccountException("The account is no longer on this PC.");
        var secret = new UserInfo1003 { Password = password };
        var code = NetUserSetInfoPassword(null, name, 1003, ref secret, out _);
        if (code != 0) throw Failed("Windows couldn't change the password", code);
        code = NetUserGetInfo(null, name, 2, out var buffer);
        if (code != 0) throw Failed("The password was changed, but Windows wouldn't say how the account is set up", code);
        uint flags;
        try { flags = Marshal.PtrToStructure<UserInfo2>(buffer).Flags; }
        finally { NetApiBufferFree(buffer); }
        if ((flags & (AccountDisabled | LockedOut)) != 0)
        {
            var usable = new UserInfo1008 { Flags = flags & ~(AccountDisabled | LockedOut) };
            code = NetUserSetInfoFlags(null, name, 1008, ref usable, out _);
            if (code != 0) throw Failed("The password was changed, but Windows wouldn't turn the account back on", code);
        }
        // At any hour, and with no last day. Hardly any account has either, so the rest carries on without.
        var hours = Marshal.AllocHGlobal(HourBytes);
        try
        {
            for (var i = 0; i < HourBytes; i++) Marshal.WriteByte(hours, i, 0xFF);
            var always = new UserInfo1020 { UnitsPerWeek = HourBytes * 8, Hours = hours };
            code = NetUserSetInfoHours(null, name, 1020, ref always, out _);
        }
        finally { Marshal.FreeHGlobal(hours); }
        if (code != 0) log?.LogWarning("Windows wouldn't let the parent account be used at any hour (error {Code})", code);
        var never = new UserInfo1017 { Expires = uint.MaxValue };
        code = NetUserSetInfoExpires(null, name, 1017, ref never, out _);
        if (code != 0) log?.LogWarning("Windows wouldn't take the last day off the parent account (error {Code})", code);
    }

    private static string? Resolve(string sid)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch (IdentityNotMappedException) { return null; }
    }

    private static string? NameOf(string sid) => Resolve(sid)?.Split('\\').Last();

    private static string GroupName(WellKnownSidType group) => new SecurityIdentifier(group, null).Translate(typeof(NTAccount)).Value.Split('\\').Last();

    private static AccountException Failed(string what, int code) => new(code switch
    {
        UserExists => "There is already an account with that name. Choose another name.",
        PasswordRefused => "Windows says that password is too short or too simple. Try a longer one with capitals and numbers.",
        AccessDenied => $"{what}, because it said FocusCollie isn't allowed to.",
        _ => $"{what} (error {code}: {(code is >= 2100 and < 3000 ? "from its account service" : new Win32Exception(code).Message)}).",
    });

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo1
    {
        public string Name;
        public string Password;
        public uint PasswordAge;
        public uint Privilege;
        public string? HomeFolder;
        public string? Comment;
        public uint Flags;
        public string? ScriptPath;
    }

    /// <summary>The start of USER_INFO_2, which is all that is read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo2
    {
        public nint Name;
        public nint Password;
        public uint PasswordAge;
        public uint Privilege;
        public nint HomeFolder;
        public nint Comment;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo1003 { public string Password; }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo1008 { public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo1017 { public uint Expires; }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo1020 { public uint UnitsPerWeek; public nint Hours; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserAdd(string? server, uint level, ref UserInfo1 user, out uint wrong);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserDel(string? server, string name);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(string? server, string name, uint level, out nint buffer);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "NetUserSetInfo")]
    private static extern int NetUserSetInfoPassword(string? server, string name, uint level, ref UserInfo1003 info, out uint wrong);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "NetUserSetInfo")]
    private static extern int NetUserSetInfoFlags(string? server, string name, uint level, ref UserInfo1008 info, out uint wrong);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "NetUserSetInfo")]
    private static extern int NetUserSetInfoExpires(string? server, string name, uint level, ref UserInfo1017 info, out uint wrong);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "NetUserSetInfo")]
    private static extern int NetUserSetInfoHours(string? server, string name, uint level, ref UserInfo1020 info, out uint wrong);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(string? server, string group, uint level, out nint buffer, int preferred, out int read, out int total, ref nint resume);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(string? server, string group, uint level, ref nint member, int count);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupDelMembers(string? server, string group, uint level, ref nint member, int count);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint buffer);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUser(string user, string domain, string password, int type, int provider, out nint token);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
