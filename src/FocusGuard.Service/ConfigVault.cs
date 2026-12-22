using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// A second copy of the settings, kept in a registry key that only the service can change, so FocusGuard can
/// restore them (and the parent PIN) if the settings files are deleted. Its presence also shows that this PC has
/// been set up before, so lost settings never turn into "no PIN yet, choose one".
/// </summary>
[SupportedOSPlatform("windows")]
public static class ConfigVault
{
    private const string KeyPath = @"SOFTWARE\FocusGuard\Settings";
    private const string ValueName = "Config";

    public static bool Exists()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) is string;
        }
        catch
        {
            return false;
        }
    }

    public static LimiterConfig? Load(ILogger? log = null)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            if (key?.GetValue(ValueName) is not string json) return null;
            return JsonSerializer.Deserialize<LimiterConfig>(json, Store.JsonOptions);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Could not read the second copy of the settings");
            return null;
        }
    }

    public static void Save(LimiterConfig config, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true);
            Protect(key);
            key.SetValue(ValueName, JsonSerializer.Serialize(config, Store.JsonOptions), RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not save the second copy of the settings");
        }
    }

    private const string StateHashName = "StateHash";

    /// <summary>
    /// A fingerprint of what in state.json gives extra time: free time, unlocks and maintenance. Time used and the
    /// PIN lockout are left out, so a power cut between saving the two doesn't cancel the child's free time.
    /// </summary>
    public static string StateHash(LimiterState state) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            Store.ToJson(new { state.Overrides, state.MaintenanceUntil }))));

    public static string? LoadStateHash()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue(StateHashName) as string;
        }
        catch { return null; }
    }

    public static void SaveStateHash(LimiterState state, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            key?.SetValue(StateHashName, StateHash(state), RegistryValueKind.String); // only once the settings copy exists
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not save the state fingerprint");
        }
    }

    private const string KnownProgramsName = "KnownProgramsVersion";

    /// <summary>The newest list of known programs this PC has used, so an older one can't be put back. 0 when none is noted.</summary>
    public static int LoadKnownProgramsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue(KnownProgramsName) is int version ? version : 0;
        }
        catch { return 0; }
    }

    public static void SaveKnownProgramsVersion(int version, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            key?.SetValue(KnownProgramsName, version, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not save the version of the list of known programs");
        }
    }

    /// <summary>The fingerprint of a saved website list, or null when none is kept.</summary>
    public static string? LoadListHash(string source)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue("SiteList-" + source) as string;
        }
        catch { return null; }
    }

    public static void SaveListHash(string source, byte[] list, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            key?.SetValue("SiteList-" + source, ListHash(list), RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not save the fingerprint of the list {Source}", source);
        }
    }

    public static string ListHash(byte[] list) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(list));

    /// <summary>SYSTEM may change the key; administrators may read it or remove it (uninstall); nobody else can open it.</summary>
    private static void Protect(RegistryKey key)
    {
        var security = new RegistrySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            RegistryRights.ReadKey | RegistryRights.Delete, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        key.SetAccessControl(security);
    }

    /// <summary>Removes the copy, for a full uninstall.</summary>
    public static void Delete()
    {
        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\FocusGuard", throwOnMissingSubKey: false); }
        catch { /* not there, or not allowed */ }
    }
}
