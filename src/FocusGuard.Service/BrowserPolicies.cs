using System.Runtime.Versioning;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Writes the website rules where Chrome, Edge and Brave read them. A PC can already have lists of its own there, so
/// FocusGuard notes what it wrote, keeps a copy of what it replaced, and puts that back when its rules are taken out.
/// </summary>
[SupportedOSPlatform("windows")]
public static class BrowserPolicies
{
    private const string PoliciesRoot = @"SOFTWARE\Policies";
    /// <summary>One value per list FocusGuard has written, holding what was in it before.</summary>
    private const string NotesKey = @"SOFTWARE\FocusGuard\BrowserLists";
    /// <summary>The browsers' list of extensions that install by themselves and can't be removed.</summary>
    private const string InstallList = "ExtensionInstallForcelist";
    private const string DetailedList = "ExtensionSettings";
    /// <summary>Settings for extensions the PC had as a key, while FocusGuard's are in their place.</summary>
    private const string AsideKey = @"SOFTWARE\FocusGuard\BrowserExtensions";
    private static readonly HashSet<string> Written = new();

    /// <summary>Makes every browser's lists match. <see cref="SitePolicy.None"/> takes FocusGuard's own lists out.</summary>
    public static void Apply(SitePolicy policy, ILogger? log = null)
    {
        var changed = false;
        Exception? failed = null;
        foreach (var browser in Browsers.PolicyKeys)
            foreach (var (name, wanted) in new[] { ("URLBlocklist", policy.BlocklistFor(browser)), ("URLAllowlist", policy.AllowlistFor(browser)), (InstallList, Installs(policy, browser)) })
            {
                // What the PC already blocked stays blocked, unless a parent has said otherwise about the same site. Extensions it installs stay too.
                try { changed |= SetList(browser, name, wanted, own => name switch { "URLBlocklist" => own.Except(policy.AllowlistFor(browser)), InstallList => own.Where(o => o.Split(';')[0].Trim() != policy.NoAiExtension), _ => own.Take(0) }); }
                catch (Exception ex) { failed ??= ex; } // The other browsers still get theirs.
            }
        foreach (var browser in Browsers.PolicyKeys)
        {
            foreach (var (name, wanted) in new (string, object?)[] { ("ProxySettings", policy.ProxySettings), (Browsers.GameSetting(browser), policy.GamesOff ? 0 : null) }
                .Concat(Browsers.AiSettings(browser).Select(s => (s.Name, (object?)(policy.AiOff ? s.Off : null))))
                .Concat(SafeSearch.Settings(browser).Select(s => (s.Name, (object?)(policy.SafeSearch ? s.On : null))))
                .Concat(NoAiAnswers.PrivateWindows(browser).Select(s => (s.Name, (object?)(policy.NoAiExtension is null ? null : s.Off)))))
            {
                try { changed |= Repaired(browser, "", () => SetValue(browser, name, wanted)); }
                catch (Exception ex) { failed ??= ex; }
            }
        }
        try { changed |= SetExtension(policy.NoAiExtension); }
        catch (Exception ex) { failed ??= ex; }
        foreach (var browser in Browsers.PolicyKeys.Where(NoAiAnswers.Installs))
            try { changed |= Repaired(browser, DetailedList, () => SetDetails(browser, policy.NoAiExtension)); }
            catch (Exception ex) { failed ??= ex; }
        try { changed |= SetFirefox(policy.Firefox); }
        catch (Exception ex) { failed ??= ex; }
        if (changed)
        {
            log?.LogInformation("Website rules updated: {Blocked} blocked, {Allowed} allowed", policy.Blocklist.Count, policy.Allowlist.Count);
            if (!NativeMethods.AnnouncePolicyChange()) log?.LogWarning("Windows did not announce the policy change; browsers may take 15 minutes to notice");
        }
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
    }

    private const string LinksKey = @"SOFTWARE\Mozilla\NativeMessagingHosts\" + FirefoxRules.LinkName;

    private static IReadOnlyList<(string Key, string Name, object Value)> FirefoxSettings(string folder)
    {
#if DEBUG
        // For the test in GitHub, whose extension Mozilla hasn't signed. Not in released versions.
        if (Environment.GetEnvironmentVariable("FOCUSGUARD_TEST_UNSIGNED") is { Length: > 0 }) return FirefoxRules.Settings(folder, signedOnly: false);
#endif
        return FirefoxRules.Settings(folder);
    }

    /// <summary>
    /// Leaves one entry under FocusGuard's name, the one it wrote itself. Returns true if there were others.
    /// </summary>
    /// <param name="users">The people using the PC, by SID.</param>
    public static bool RemoveOtherLinks(IEnumerable<string> users)
    {
        using var older = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        var found = RemoveLink(older, LinksKey);
        foreach (var user in users) found |= RemoveLink(Registry.Users, $@"{user}\{LinksKey}");
        return found;
    }

    private static bool RemoveLink(RegistryKey root, string path)
    {
        // Firefox reads only the key's own value. A key that can't be read may have one.
        bool HasLink()
        {
            try { using var key = root.OpenSubKey(path); return key?.GetValue("") is not null; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return true; }
        }
        // Without the right to change the key this can also do nothing, and not say so.
        void Delete()
        {
            try { root.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        if (!HasLink()) return false;
        Delete();
        if (!HasLink()) return true;
        RegistryAccess.Restore(root, path);
        using (var key = root.OpenSubKey(path, writable: true)) key?.DeleteValue("", throwOnMissingValue: false);
        Delete();
        return HasLink() ? throw new UnauthorizedAccessException($"Could not take out {path}") : true;
    }

    /// <summary>Firefox's extension, and the program it asks. Firefox reads these when it starts.</summary>
    private static bool SetFirefox(bool on)
    {
        var folder = AppContext.BaseDirectory;
        var changed = false;
        foreach (var (key, name, value) in FirefoxSettings(folder))
            changed |= Repaired(key, "", () => SetValue(key, name, on ? value : null));
        if (on)
        {
            using var link = Registry.LocalMachine.CreateSubKey(LinksKey);
            var file = Path.Combine(folder, FirefoxRules.LinkFile);
            if (link.GetValue("") as string == file) return changed;
            link.SetValue("", file, RegistryValueKind.String);
            return true;
        }
        if (!changed) return false;
        Registry.LocalMachine.DeleteSubKeyTree(LinksKey, throwOnMissingSubKey: false);
        // An empty key would still count as a setting.
        foreach (var key in FirefoxSettings(folder).Select(s => s.Key).Distinct()) DropEmpty($@"{PoliciesRoot}\{key}");
        return true;
    }

    /// <summary>Deletes a key with nothing in it, and then the ones it was in, up to the policies themselves.</summary>
    private static void DropEmpty(string path)
    {
        for (; path.Length > PoliciesRoot.Length; path = path[..path.LastIndexOf('\\')])
        {
            using (var key = Registry.LocalMachine.OpenSubKey(path))
                if (key is not null && (key.ValueCount > 0 || key.SubKeyCount > 0)) return;
            Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    private static IReadOnlyList<string> Installs(SitePolicy policy, string browser) =>
        policy.NoAiExtension is { } id && NoAiAnswers.Installs(browser) ? new[] { NoAiAnswers.InstallEntry(id) } : Array.Empty<string>();

    /// <summary>
    /// The detailed settings for extensions, which win over the plain list. The PC's own are kept, for other extensions, and put back.
    /// </summary>
    private static bool SetDetails(string browser, string? id)
    {
        var changed = false;
        // They can also be written as a key with that name, which would win over the text. It is moved aside meanwhile.
        var key = $@"{PoliciesRoot}\{browser}\{DetailedList}";
        var aside = $@"{AsideKey}\{browser}";
        if (id is not null)
        {
            using (var there = Registry.LocalMachine.OpenSubKey(key))
                if (there is not null)
                {
                    using (var kept = Registry.LocalMachine.OpenSubKey(aside)) if (kept is null) Copy(there, aside);
                    changed = true;
                }
            if (changed) Registry.LocalMachine.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            string? own;
            using (var settings = Registry.LocalMachine.OpenSubKey($@"{PoliciesRoot}\{browser}"))
                own = Note($"{browser}|{DetailedList}") is { } before ? before.FirstOrDefault() : settings?.GetValue(DetailedList) as string;
            return SetValue(browser, DetailedList, NoAiAnswers.ExtensionSettings(own, id)) | changed;
        }
        using (var kept = Registry.LocalMachine.OpenSubKey(aside))
            if (kept is not null)
            {
                Copy(kept, key);
                changed = true;
            }
        if (changed) Registry.LocalMachine.DeleteSubKeyTree(aside, throwOnMissingSubKey: false);
        return SetValue(browser, DetailedList, null) | changed;
    }

    private static void Copy(RegistryKey from, string to)
    {
        using var key = Registry.LocalMachine.CreateSubKey(to);
        foreach (var name in from.GetValueNames()) key.SetValue(name, from.GetValue(name)!, from.GetValueKind(name));
        foreach (var name in from.GetSubKeyNames())
            using (var inner = from.OpenSubKey(name))
                if (inner is not null) Copy(inner, $@"{to}\{name}");
    }

    /// <summary>The extension's own setting, which greys out its switch. Null takes it out, whichever id it was written for.</summary>
    private static bool SetExtension(string? id)
    {
        var wanted = id is null ? new HashSet<string>() : Browsers.PolicyKeys.Where(NoAiAnswers.Installs).Select(b => NoAiAnswers.SettingsKey(b, id)).ToHashSet();
        var changed = false;
        foreach (var key in wanted) changed |= Repaired(key, "", () => SetValue(key, NoAiAnswers.Setting, 1));
        string[] written;
        using (var notes = Registry.LocalMachine.OpenSubKey(NotesKey)) written = notes?.GetValueNames() ?? Array.Empty<string>();
        foreach (var key in written.Where(n => n.EndsWith("|" + NoAiAnswers.Setting, StringComparison.Ordinal)).Select(n => n.Split('|')[0]).Except(wanted))
            changed |= Repaired(key, "", () => SetValue(key, NoAiAnswers.Setting, null));
        return changed;
    }

    /// <summary>Makes a list policy (values named 1, 2, 3...) match exactly. Returns true if it had to change anything.</summary>
    private static bool SetList(string browser, string name, IReadOnlyList<string> wanted, Func<string[], IEnumerable<string>> keep)
    {
        return Repaired(browser, name, () => Replace($"{browser}|{name}", $@"{PoliciesRoot}\{browser}\{name}", wanted, keep));
    }

    /// <summary>Does the change, putting the permissions right first if they aren't the usual ones.</summary>
    private static bool Repaired(string browser, string list, Func<bool> change)
    {
        try
        {
            return change();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Each level, from the top down: one closed off halfway keeps FocusGuard from the ones below it.
            var parts = (list.Length > 0 ? $@"{browser}\{list}" : browser).Split('\\');
            var keys = parts.Select((_, i) => $@"{PoliciesRoot}\{string.Join('\\', parts.Take(i + 1))}").ToList();
            RegistryAccess.Restore(keys.ToArray());
            return change();
        }
    }

    /// <summary>Makes a single setting (text or a number) match, or with null puts back what the PC had there. Returns true if it changed anything.</summary>
    private static bool SetValue(string browser, string name, object? wanted)
    {
        var note = $"{browser}|{name}";
        var path = $@"{PoliciesRoot}\{browser}";
        var before = Note(note);
        if (wanted is null)
        {
            if (before is null) return false; // Not FocusGuard's.
            using (var key = Registry.LocalMachine.CreateSubKey(path))
                if (before.Length > 1) key.SetValue(name, int.Parse(before[0]), RegistryValueKind.DWord);
                else if (before.Length > 0) key.SetValue(name, before[0], RegistryValueKind.String);
                else key.DeleteValue(name, throwOnMissingValue: false);
            using (var notes = Registry.LocalMachine.OpenSubKey(NotesKey, writable: true)) notes?.DeleteValue(note, throwOnMissingValue: false);
            Written.Remove(note);
            return true;
        }
        using var settings = Registry.LocalMachine.CreateSubKey(path);
        var now = settings.GetValue(name);
        // A number is noted as two entries, so it can be told from text when it's put back.
        string[] kept = now switch { string text => new[] { text }, int number => new[] { number.ToString(), "number" }, _ => Array.Empty<string>() };
        if (before is null)
        {
            using var notes = Registry.LocalMachine.CreateSubKey(NotesKey);
            notes.SetValue(note, Written.Contains(note) ? Array.Empty<string>() : kept, RegistryValueKind.MultiString);
        }
        Written.Add(note);
        var kind = wanted is int ? RegistryValueKind.DWord : RegistryValueKind.String;
        if (Equals(now, wanted) && settings.GetValueKind(name) == kind) return false;
        settings.SetValue(name, wanted, kind);
        return true;
    }

    private static bool Replace(string note, string path, IReadOnlyList<string> wanted, Func<string[], IEnumerable<string>> keep)
    {
        var before = Note(note);
        if (wanted.Count == 0)
        {
            if (before is null) return false; // Not FocusGuard's list.
            WriteList(path, before);
            using (var notes = Registry.LocalMachine.OpenSubKey(NotesKey, writable: true)) notes?.DeleteValue(note, throwOnMissingValue: false);
            Written.Remove(note);
            return true;
        }
        if (before is null)
        {
            // Noted before writing, so being stopped halfway can't lose the PC's own list.
            var existing = ReadList(path);
            using var notes = Registry.LocalMachine.CreateSubKey(NotesKey);
            before = Written.Contains(note) || existing.SequenceEqual(wanted) ? Array.Empty<string>() : existing.ToArray();
            notes.SetValue(note, before, RegistryValueKind.MultiString);
        }
        Written.Add(note);
        return WriteList(path, wanted.Union(keep(before)).ToList());
    }

    private static string[]? Note(string note)
    {
        using var notes = Registry.LocalMachine.OpenSubKey(NotesKey);
        return notes?.GetValue(note) as string[];
    }

    private static List<string> ReadList(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key is null ? new() : key.GetValueNames().OrderBy(n => int.TryParse(n, out var i) ? i : int.MaxValue)
            .Select(n => key.GetValue(n) as string).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToList();
    }

    private static bool WriteList(string path, IReadOnlyList<string> wanted)
    {
        using (var existing = Registry.LocalMachine.OpenSubKey(path))
        {
            if (existing is null && wanted.Count == 0) return false;
            if (existing is not null && wanted.Count > 0 && existing.ValueCount == wanted.Count &&
                wanted.Select((w, i) => (w, i)).All(x => existing.GetValue((x.i + 1).ToString()) as string == x.w)) return false;
        }
        if (wanted.Count == 0)
        {
            Registry.LocalMachine.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            return true;
        }
        using var key = Registry.LocalMachine.CreateSubKey(path);
        for (var i = 0; i < wanted.Count; i++) key.SetValue((i + 1).ToString(), wanted[i], RegistryValueKind.String);
        var names = Enumerable.Range(1, wanted.Count).Select(i => i.ToString()).ToHashSet();
        foreach (var extra in key.GetValueNames().Where(n => !names.Contains(n)).ToList()) key.DeleteValue(extra, throwOnMissingValue: false);
        return true;
    }
}
