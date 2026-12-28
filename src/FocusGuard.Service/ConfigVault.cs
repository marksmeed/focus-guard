using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Two more copies of the settings, in registry keys that only the service can open, so FocusGuard can restore them
/// (with the parent PIN) if the settings files are deleted. A copy also shows that this PC has been set up before, so
/// lost settings never turn into "no PIN yet, choose one". The spare is kept apart from FocusGuard's other registry
/// entries, and also holds the connected phones.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ConfigVault
{
    private const string KeyPath = @"SOFTWARE\FocusGuard\Settings";
    private const string SparePath = @"SOFTWARE\FocusGuardRecovery";
    private const string ValueName = "Config";
    private const string PhonesName = "Phones";
    /// <summary>
    /// In the spare: a parent has asked, with the PIN, for FocusGuard to be paused so it can be removed. Older uninstallers
    /// don't know about the spare, so with this mark it doesn't count.
    /// </summary>
    private const string RemovalName = "RemovalAllowed";

    private static readonly object Gate = new();
    /// <summary>A parent has allowed FocusGuard to be removed, so administrators may delete the copies.</summary>
    private static bool _open;

    /// <summary>
    /// Opens a key to read. The commands Setup runs do this as an administrator, who may only read these keys the way a
    /// backup program does.
    /// </summary>
    private static RegistryKey? Open(string path)
    {
        try { return Registry.LocalMachine.OpenSubKey(path); }
        catch (System.Security.SecurityException) { return RegistryAccess.OpenForBackup(path); }
    }

    private static bool Holds(string path)
    {
        try
        {
            using var key = Open(path);
            return key?.GetValue(ValueName) is string && key.GetValue(RemovalName) is null;
        }
        catch { return false; }
    }

    /// <summary>At least one copy is there.</summary>
    public static bool Exists() => Holds(KeyPath) || Holds(SparePath);

    /// <summary>
    /// A parent typed the PIN so that FocusGuard could be removed, and it hasn't run since. An uninstaller that keeps the
    /// settings leaves this behind.
    /// </summary>
    public static bool IsRemovalAllowed()
    {
        using var key = Open(SparePath);
        return key?.GetValue(RemovalName) is not null;
    }

    /// <summary>The same, and false when Windows won't say.</summary>
    public static bool MarkedForRemoval()
    {
        try { return IsRemovalAllowed(); }
        catch { return false; }
    }

    /// <summary>Both copies are there and are these settings.</summary>
    public static bool Holds(LimiterConfig config)
    {
        var json = JsonSerializer.Serialize(config, Store.JsonOptions);
        return new[] { KeyPath, SparePath }.All(path =>
        {
            try
            {
                using var key = Open(path);
                return key?.GetValue(ValueName) as string == json && key?.GetValue(RemovalName) is null;
            }
            catch { return false; }
        });
    }

    /// <summary>A copy is there that can't be read, so nobody can say whether it has a parent PIN.</summary>
    public static bool Unreadable() => new[] { KeyPath, SparePath }.Any(path =>
    {
        try { using var key = Registry.LocalMachine.OpenSubKey(path); return false; }
        catch (Exception)
        {
            try { using var key = RegistryAccess.OpenForBackup(path); return key is null; }
            catch (Exception) { return true; }
        }
    });

    public static (LimiterConfig? First, LimiterConfig? Spare) LoadBoth(ILogger? log = null) => (LoadFrom(KeyPath, log), LoadFrom(SparePath, log));

    /// <summary>The spare, or the first copy when there is no spare.</summary>
    public static LimiterConfig? Load(ILogger? log = null) => LoadFrom(SparePath, log) ?? LoadFrom(KeyPath, log);

    private static LimiterConfig? LoadFrom(string path, ILogger? log)
    {
        try
        {
            using var key = Open(path);
            if (key?.GetValue(ValueName) is not string json || key.GetValue(RemovalName) is not null) return null;
            return JsonSerializer.Deserialize<LimiterConfig>(json, Store.JsonOptions);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Could not read a protected copy of the settings");
            return null;
        }
    }

    public static void Save(LimiterConfig config, ILogger log)
    {
        var json = JsonSerializer.Serialize(config, Store.JsonOptions);
        lock (Gate)
            foreach (var path in new[] { KeyPath, SparePath })
            {
                try
                {
                    using var key = OpenToChange(path);
                    // One left by an earlier install that was removed: its phones aren't this one's.
                    if (!_open && key.GetValue(RemovalName) is not null)
                    {
                        key.DeleteValue(PhonesName, throwOnMissingValue: false);
                        key.DeleteValue(RemovalName, throwOnMissingValue: false);
                    }
                    key.SetValue(ValueName, json, RegistryValueKind.String);
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Could not save a protected copy of the settings");
                }
            }
    }

    /// <summary>Makes the key if it's missing, and sets who can open it.</summary>
    private static RegistryKey OpenToChange(string path)
    {
        try { return OpenAndProtect(path); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            RegistryAccess.Restore(path); // Someone took it over and shut SYSTEM out.
            return OpenAndProtect(path);
        }
    }

    private static RegistryKey OpenAndProtect(string path)
    {
        Registry.LocalMachine.CreateSubKey(path, writable: true).Dispose();
        var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)
            ?? throw new IOException("The key was removed again.");
        Protect(key);
        return key;
    }

    /// <summary>
    /// Lets administrators delete the copies, after a parent has typed the PIN to pause FocusGuard. Every uninstaller,
    /// including older ones, asks for that first.
    /// </summary>
    public static void AllowRemoval(ILogger log)
    {
        lock (Gate)
        {
            _open = true;
            Change(log, (path, key) => { if (path == SparePath) key.SetValue(RemovalName, 1, RegistryValueKind.DWord); });
        }
    }

    /// <summary>The pause is over and FocusGuard is still here: the copies are locked again.</summary>
    /// <returns>True when they were open.</returns>
    public static bool EndRemoval(ILogger log)
    {
        lock (Gate)
        {
            if (!_open) return false;
            _open = false;
            Change(log, (_, key) => key.DeleteValue(RemovalName, throwOnMissingValue: false));
            return true;
        }
    }

    private static void Change(ILogger log, Action<string, RegistryKey> change)
    {
        foreach (var path in new[] { KeyPath, SparePath })
        {
            try
            {
                using (var there = Registry.LocalMachine.OpenSubKey(path)) if (there is null) continue;
                using var key = OpenToChange(path);
                change(path, key);
            }
            catch (Exception ex) { log.LogWarning(ex, "Could not change who can open a protected copy of the settings"); }
        }
    }

    /// <summary>The connected phones, in case their file is deleted. Without them each phone would have to be connected again.</summary>
    public static PhoneLinkData? LoadPhones(ILogger log)
    {
        try
        {
            using var key = Open(SparePath);
            return key?.GetValue(PhonesName) is string json && key.GetValue(RemovalName) is null
                ? JsonSerializer.Deserialize<PhoneLinkData>(json, Store.JsonOptions) : null;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not read the protected copy of the connected phones");
            return null;
        }
    }

    public static void SavePhones(PhoneLinkData phones, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SparePath, writable: true);
            key?.SetValue(PhonesName, JsonSerializer.Serialize(phones, Store.JsonOptions), RegistryValueKind.String); // only once the settings copy exists
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not save the protected copy of the connected phones");
        }
    }

    private const string StateHashName = "StateHash";

    /// <summary>
    /// A fingerprint of what in state.json gives extra time: free time, unlocks, maintenance and homework ended early. Time used and the
    /// PIN lockout are left out, so a power cut between saving the two doesn't cancel the child's free time.
    /// </summary>
    public static string StateHash(LimiterState state) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            // Homework ended early is only added when it's there, so fingerprints saved by earlier versions still match.
            state.HomeworkEndedUntil is { } ended
                ? Store.ToJson(new { state.Overrides, state.MaintenanceUntil, HomeworkEndedUntil = ended })
                : Store.ToJson(new { state.Overrides, state.MaintenanceUntil }))));

    public static string? LoadStateHash()
    {
        try
        {
            using var key = Open(KeyPath);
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

    private const string RewardsName = "Rewards";

    /// <summary>What the child has earned, or null when nothing is kept.</summary>
    public static RewardRecord? LoadRewards()
    {
        try
        {
            using var key = Open(KeyPath);
            return key?.GetValue(RewardsName) is string json ? JsonSerializer.Deserialize<RewardRecord>(json, Store.JsonOptions) : null;
        }
        catch { return null; }
    }

    public static void SaveRewards(RewardRecord? rewards, ILogger log)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            if (rewards is null) key?.DeleteValue(RewardsName, throwOnMissingValue: false);
            else key?.SetValue(RewardsName, JsonSerializer.Serialize(rewards, Store.JsonOptions), RegistryValueKind.String); // only once the settings copy exists
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not save what was earned");
        }
    }

    private const string KnownProgramsName = "KnownProgramsVersion";

    /// <summary>The newest list of known programs this PC has used, so an older one can't be put back. 0 when none is noted.</summary>
    public static int LoadKnownProgramsVersion()
    {
        try
        {
            using var key = Open(KeyPath);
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
            using var key = Open(KeyPath);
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

    /// <summary>
    /// Only SYSTEM can open the key, because the parent PIN's hash is in it.
    /// Administrators see that it is there. They can delete it only once a parent has allowed FocusGuard to be removed.
    /// </summary>
    private static void Protect(RegistryKey key)
    {
        var security = new RegistrySecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.SetOwner(system);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new RegistryAccessRule(system,
            RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            _open ? RegistryRights.FullControl : RegistryRights.ReadPermissions,
            InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        key.SetAccessControl(security);
    }
}
