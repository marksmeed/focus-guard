using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using System.Xml.Linq;

namespace FocusGuard.Service;

/// <summary>
/// Takes single app rules out of this PC's own policy (the one Local Security Policy edits), through Windows' own
/// handler for it and without starting a program. Rules that come from a work or school network are not in that
/// policy and are never touched here.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LocalPolicy
{
    private const string RulesKey = @"Software\Policies\Microsoft\Windows\SrpV2";
    private const uint Force = 1;
    private const int JoinedToDomain = 3;
    private static readonly Guid RulesHandler = new("F1ED7D4C-F863-4DE6-A1CA-7253EFDEE1F3");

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
        // Each by itself, so one that can't be changed doesn't keep the others in.
        foreach (var (kind, id) in rules)
        {
            try
            {
                using var of = Registry.LocalMachine.OpenSubKey($@"{RulesKey}\{kind}", writable: true);
                of?.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { failed ??= ex; }
        }
        RefreshPolicyEx(true, Force);
        failure = failed;
        fromPolicy = inPolicy;
        return failed is null;
    }

    private static int RemoveFromPolicy(IReadOnlyList<(string Kind, string Id)> rules)
    {
        // Windows' own handler for these rules: the one its policy editor and its commands go through.
        var type = Type.GetTypeFromCLSID(RulesHandler, throwOnError: true)!;
        dynamic handler = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows gave no handler for app rules");
        try
        {
            string? xml = handler.GetPolicy(null);
            if (string.IsNullOrWhiteSpace(xml)) return 0;
            var policy = XDocument.Parse(xml);
            var ids = rules.Select(r => r.Id.Trim('{', '}')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var there = policy.Descendants().Where(e => (string?)e.Attribute("Id") is { } id && ids.Contains(id.Trim('{', '}')) && e.Name.LocalName.EndsWith("Rule", StringComparison.Ordinal)).ToList();
            if (there.Count == 0) return 0;
            foreach (var rule in there) rule.Remove();
            // Everything else goes back exactly as it was read.
            handler.SetPolicy(null, policy.ToString(SaveOptions.DisableFormatting));
            return there.Count;
        }
        finally { Marshal.ReleaseComObject(handler); }
    }

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RefreshPolicyEx([MarshalAs(UnmanagedType.Bool)] bool machine, uint options);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
