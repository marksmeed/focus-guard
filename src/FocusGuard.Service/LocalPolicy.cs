using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard.Service;

/// <summary>
/// Takes single app rules out of this PC's own policy (the one Local Security Policy edits), through Windows' own
/// interface for it and without starting a program. Rules that come from a work or school network are not in that
/// policy and are never touched here.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LocalPolicy
{
    private const string RulesKey = @"Software\Policies\Microsoft\Windows\SrpV2";
    private const uint LoadRegistry = 1, MachineSection = 2, Force = 1;
    private const int JoinedToDomain = 3;

    // Windows' extension that applies registry settings, and a name of our own for who changed them.
    private static readonly Guid RegistryExtension = new("35378EAC-683F-11D2-A89A-00C04FBBCF2B");
    private static readonly Guid ChangedBy = new("7C6E7D0B-2F1A-4F7B-9C55-0B5D5A0C8E31");

    /// <summary>True when this PC belongs to a work or school network, whose rules are its own business.</summary>
    public static bool PcIsInDomain()
    {
        if (NetGetJoinInformation(null, out var name, out var status) != 0) return true; // Not known: leave everything alone.
        if (name != IntPtr.Zero) NetApiBufferFree(name);
        return status == JoinedToDomain;
    }

    /// <summary>
    /// Removes the named rules from the PC's own policy and from what Windows has applied, then asks Windows to apply its
    /// policy afresh. Says whether the PC's own policy could be changed: where it couldn't (some Windows editions have
    /// no way in), the rules are only out until Windows next applies that policy. <paramref name="failure"/> is why.
    /// </summary>
    public static bool Remove(IReadOnlyList<(string Kind, string Id)> rules, out int fromPolicy, out Exception? failure)
    {
        Exception? failed = null;
        var inPolicy = 0;
        // Windows wants this interface used from a thread of this kind.
        var thread = new Thread(() =>
        {
            try { inPolicy = RemoveFromPolicy(rules); }
            catch (Exception ex) { failed = ex; }
        }) { IsBackground = true, Name = "Local policy" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) failed = new TimeoutException("Windows took too long over the PC's own policy");

        // What Windows has applied, so the rule stops counting now and not at the next refresh.
        using (var applied = Registry.LocalMachine.OpenSubKey(RulesKey, writable: true))
            if (applied is not null)
                foreach (var (kind, id) in rules)
                {
                    using var of = applied.OpenSubKey(kind, writable: true);
                    if (of?.OpenSubKey(id) is { } there) { there.Dispose(); of.DeleteSubKeyTree(id, throwOnMissingSubKey: false); }
                }
        RefreshPolicyEx(true, Force);
        failure = failed;
        fromPolicy = inPolicy;
        return failed is null;
    }

    private static int RemoveFromPolicy(IReadOnlyList<(string Kind, string Id)> rules)
    {
        var policy = (IGroupPolicyObject)new GroupPolicyObject();
        try
        {
            Marshal.ThrowExceptionForHR(policy.OpenLocalMachineGPO(LoadRegistry));
            Marshal.ThrowExceptionForHR(policy.GetRegistryKey(MachineSection, out var handle));
            var removed = 0;
            using (var machine = RegistryKey.FromHandle(new SafeRegistryHandle(handle, ownsHandle: true)))
            using (var all = machine.OpenSubKey(RulesKey, writable: true))
            {
                if (all is null) return 0;
                foreach (var (kind, id) in rules)
                {
                    using var of = all.OpenSubKey(kind, writable: true);
                    if (of?.OpenSubKey(id) is not { } there) continue;
                    there.Dispose();
                    of.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
                    removed++;
                }
            }
            if (removed > 0)
            {
                var extension = RegistryExtension;
                var by = ChangedBy;
                Marshal.ThrowExceptionForHR(policy.Save(true, true, ref extension, ref by));
            }
            return removed;
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    [ComImport, Guid("EA502722-A23D-11d1-A7D3-0000F87571E3")]
    private class GroupPolicyObject { }

    // The methods stand in the order Windows declares them; only three are used.
    [ComImport, Guid("EA502723-A23D-11d1-A7D3-0000F87571E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGroupPolicyObject
    {
        [PreserveSig] int New([MarshalAs(UnmanagedType.LPWStr)] string domain, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags);
        [PreserveSig] int OpenDSGPO([MarshalAs(UnmanagedType.LPWStr)] string path, uint flags);
        [PreserveSig] int OpenLocalMachineGPO(uint flags);
        [PreserveSig] int OpenRemoteMachineGPO([MarshalAs(UnmanagedType.LPWStr)] string computer, uint flags);
        [PreserveSig] int Save([MarshalAs(UnmanagedType.Bool)] bool machine, [MarshalAs(UnmanagedType.Bool)] bool add, ref Guid extension, ref Guid tool);
        [PreserveSig] int Delete();
        [PreserveSig] int GetName(IntPtr name, int length);
        [PreserveSig] int GetDisplayName(IntPtr name, int length);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetPath(IntPtr path, int length);
        [PreserveSig] int GetDSPath(uint section, IntPtr path, int length);
        [PreserveSig] int GetFileSysPath(uint section, IntPtr path, int length);
        [PreserveSig] int GetRegistryKey(uint section, out IntPtr key);
    }

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RefreshPolicyEx([MarshalAs(UnmanagedType.Bool)] bool machine, uint options);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
