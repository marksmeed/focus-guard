using System.Runtime.Versioning;
using System.Security.Principal;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>Windows accounts that have a profile on this PC, by SID, with the name they sign in with.</summary>
[SupportedOSPlatform("windows")]
public static class Accounts
{
    public sealed record Profile(string Sid, string Name, string Folder, bool Exists = true);

    public static List<Profile> LocalProfiles()
    {
        var result = new List<Profile>();
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null) return result;
        foreach (var sid in list.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal)))
        {
            using var key = list.OpenSubKey(sid);
            var folder = Path.GetFileName((key?.GetValue("ProfileImagePath") as string ?? "").TrimEnd('\\'));
            string name;
            var exists = true;
            try { name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value.Split('\\').Last(); }
            catch (Exception) { (name, exists) = (folder, false); }
            result.Add(new Profile(sid, name, folder, exists));
        }
        return result;
    }

    private static readonly HashSet<string> WindowsOwn = new(StringComparer.OrdinalIgnoreCase) { "defaultuser0", "WDAGUtilityAccount" };

    /// <summary>
    /// The accounts someone can sign in with. Leaves out Windows' own and what a deleted account left behind. Only for telling
    /// a parent about them: who is exempt is worked out from <see cref="LocalProfiles"/>.
    /// </summary>
    public static List<Profile> People() => LocalProfiles().Where(p => p.Exists && !WindowsOwn.Contains(p.Name)).ToList();

    /// <summary>The ones FocusGuard limits.</summary>
    public static IEnumerable<Profile> Limited(IEnumerable<Profile> profiles, LimiterConfig config) =>
        profiles.Where(p => config.ExemptUserSids is { } exempt ? !exempt.Contains(p.Sid)
            : config.EnforcedUsers.Count == 0 || config.EnforcedUsers.Contains(p.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Older settings list the child's account by name. Turns that into a list of exempt accounts by SID: every
    /// account on the PC now except the named ones. Accounts created later are then limited too. If a named account
    /// can't be found, nothing is exempted (everyone is limited), because guessing wrong could leave the child free.
    /// </summary>
    public static LimiterConfig MigrateToSids(LimiterConfig config, IReadOnlyList<Profile> profiles, ILogger log)
    {
        if (config.ExemptUserSids is not null || config.EnforcedUsers.Count == 0) return config;
        bool Named(Profile p) => config.EnforcedUsers.Any(u =>
            string.Equals(u, p.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(u, p.Folder, StringComparison.OrdinalIgnoreCase));
        if (config.EnforcedUsers.Any(u => !profiles.Any(p =>
                string.Equals(u, p.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(u, p.Folder, StringComparison.OrdinalIgnoreCase))))
        {
            log.LogWarning("The child's account wasn't found among this PC's accounts; limiting every account");
            return config with { ExemptUserSids = new List<string>() };
        }
        return config with { ExemptUserSids = profiles.Where(p => !Named(p)).Select(p => p.Sid).ToList() };
    }
}
