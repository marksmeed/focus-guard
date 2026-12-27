using System.Diagnostics.Eventing.Reader;
using System.Net;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Xml.Linq;
using FocusGuard.Core;
using Microsoft.Management.Infrastructure;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Gives FocusGuard's list (see <see cref="AppRules"/>) to Windows' own app rules and takes it away again. It uses the way
/// device management uses, which keeps the list apart from any other rules on the PC, and needs the SYSTEM account.
/// Everything here is asked of Windows directly: no other program is started.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AppRulesWindows
{
    private const string Namespace = @"root\cimv2\mdm\dmmap";
    private const string ProgramsClass = "MDM_AppLocker_ApplicationLaunchRestrictions01_EXE03";
    private const string Parent = "./Vendor/MSFT/AppLocker/ApplicationLaunchRestrictions/" + AppRules.GroupName;
    private const string IdentityService = "AppIDSvc";

    /// <summary>Every kind of list device management can hold: programs, installers, scripts, Store apps, parts of programs.</summary>
    private static readonly string[] AllClasses =
    {
        ProgramsClass, "MDM_AppLocker_MSI03", "MDM_AppLocker_Script03", "MDM_AppLocker_ApplicationLaunchRestrictions01_StoreApps03", "MDM_AppLocker_DLL03",
    };

    private static bool IsOurs(CimInstance instance) =>
        string.Equals(instance.CimInstanceProperties["ParentID"]?.Value as string, Parent, StringComparison.OrdinalIgnoreCase);

    /// <summary>FocusGuard's list as Windows has it now, or null when there is none.</summary>
    public static string? Read()
    {
        using var session = CimSession.Create(null);
        try
        {
            foreach (var instance in session.EnumerateInstances(Namespace, ProgramsClass))
                using (instance)
                    if (IsOurs(instance)) return WebUtility.HtmlDecode(instance.CimInstanceProperties["Policy"]?.Value as string ?? "");
        }
        catch (CimException ex) when (NoSuchThing(ex)) { }
        return null;
    }

    /// <summary>Puts FocusGuard's list in place, instead of the one before.</summary>
    public static void Write(string rules)
    {
        var text = WebUtility.HtmlEncode(rules);
        using var session = CimSession.Create(null);
        foreach (var instance in session.EnumerateInstances(Namespace, ProgramsClass))
            using (instance)
            {
                if (!IsOurs(instance)) continue;
                instance.CimInstanceProperties["Policy"].Value = text;
                session.ModifyInstance(Namespace, instance)?.Dispose();
                return;
            }
        using var fresh = new CimInstance(ProgramsClass, Namespace);
        fresh.CimInstanceProperties.Add(CimProperty.Create("ParentID", Parent, CimType.String, CimFlags.Key));
        fresh.CimInstanceProperties.Add(CimProperty.Create("InstanceID", "EXE", CimType.String, CimFlags.Key));
        fresh.CimInstanceProperties.Add(CimProperty.Create("Policy", text, CimType.String, CimFlags.Property));
        session.CreateInstance(Namespace, fresh)?.Dispose();
    }

    /// <summary>Takes FocusGuard's list away, of every kind, and nothing else. True if there was one.</summary>
    public static bool Remove()
    {
        var removed = false;
        using var session = CimSession.Create(null);
        foreach (var name in AllClasses)
        {
            List<CimInstance> ours;
            try { ours = session.EnumerateInstances(Namespace, name).Where(i => { if (IsOurs(i)) return true; i.Dispose(); return false; }).ToList(); }
            catch (CimException ex) when (name != ProgramsClass || NoSuchThing(ex)) { continue; } // A kind this Windows doesn't have.
            foreach (var instance in ours)
                using (instance)
                {
                    session.DeleteInstance(Namespace, instance);
                    removed = true;
                }
        }
        return removed;
    }

    /// <summary>True when Windows says it has no such kind of list at all, so nothing of ours can be there.</summary>
    private static bool NoSuchThing(CimException ex) =>
        ex.NativeErrorCode is NativeErrorCode.InvalidClass or NativeErrorCode.InvalidNamespace or NativeErrorCode.NotFound;

    /// <summary>The same, for callers that can do nothing about a failure. Returns what went wrong, or null.</summary>
    public static string? TryRemove()
    {
        try { Remove(); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>
    /// True when this PC has app rules that aren't FocusGuard's: set on the PC itself, by a work or school network, or by
    /// device management. FocusGuard then leaves app rules alone.
    /// </summary>
    public static bool HasOthersRules()
    {
        using (var local = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\SrpV2"))
            if (local is not null)
                foreach (var kind in local.GetSubKeyNames())
                {
                    using var rules = local.OpenSubKey(kind);
                    if (rules is not null && rules.SubKeyCount > 0) return true;
                }
        using var session = CimSession.Create(null);
        foreach (var name in AllClasses)
        {
            try
            {
                foreach (var instance in session.EnumerateInstances(Namespace, name))
                    using (instance)
                        if (!IsOurs(instance)) return true;
            }
            catch (CimException) when (name != ProgramsClass) { }
        }
        return false;
    }

    /// <summary>
    /// Asks Windows to set the signal at the next change to the key, a value or a key inside it. 0 when Windows took the
    /// request. It holds for as long as the calling thread lives.
    /// </summary>
    public static int TellOfNextChange(RegistryKey key, EventWaitHandle signal) =>
        RegNotifyChangeKeyValue(key.Handle, true, 0x1 | 0x4 /* name, last set */, signal.SafeWaitHandle, true);

    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, bool subtree, int filter, Microsoft.Win32.SafeHandles.SafeWaitHandle signal, bool async);

    /// <summary>Every app rule set on this PC itself or by a network it belongs to, as Windows keeps it. Not FocusGuard's own list.</summary>
    public static List<(string Kind, string Id, string Xml)> LocalRules(out int notRead)
    {
        notRead = 0;
        var found = new List<(string Kind, string Id, string Xml)>();
        RegistryKey? local;
        string[] kinds;
        // The key that holds them all can be locked away too.
        try
        {
            local = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\SrpV2");
            if (local is null) return found;
            kinds = local.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { notRead = 1; return found; }
        using var all = local;
        foreach (var kind in kinds)
        {
            string[] ids;
            try
            {
                using var rules = local.OpenSubKey(kind);
                if (rules is null) continue;
                // 0 means Windows only writes down what the rules would have refused.
                if (rules.GetValue("EnforcementMode") is int mode && mode == 0) continue;
                ids = rules.GetSubKeyNames();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { notRead++; continue; }
            if (ids.Length > 2000) notRead += ids.Length - 2000;
            // Each by itself: one that is locked away mustn't hide the others.
            foreach (var id in ids.Take(2000))
            {
                try
                {
                    using var rule = local.OpenSubKey($@"{kind}\{id}");
                    if (rule?.GetValue("Value") is string xml && RulesOnFiles.CanBeRead(xml)) found.Add((kind, id, xml));
                    else if (rule is null || rule.GetValue("Value") is not null) notRead++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { notRead++; }
            }
        }
        return found;
    }

    /// <summary>
    /// Windows only applies app rules while its Application Identity service runs. Starts it as it is, without changing how
    /// it starts: once that is changed Windows doesn't let it be put back. True when it runs.
    /// </summary>
    public static bool StartIdentityService()
    {
        using var service = new ServiceController(IdentityService);
        if (service.Status == ServiceControllerStatus.Running) return true;
        if (service.Status != ServiceControllerStatus.StartPending) service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
        return service.Status == ServiceControllerStatus.Running;
    }

    public static bool IdentityServiceRuns()
    {
        try
        {
            using var service = new ServiceController(IdentityService);
            return service.Status == ServiceControllerStatus.Running;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>
    /// Tells <paramref name="refused"/> each time Windows refuses to start a program because of an app rule, with the
    /// program's file and the account. Dispose the answer to stop. Null when Windows doesn't keep that record here.
    /// </summary>
    public static IDisposable? WatchRefusals(Action<string, string?> refused, Action<Exception> failed)
    {
        try
        {
            var watcher = new EventLogWatcher(new EventLogQuery("Microsoft-Windows-AppLocker/EXE and DLL", PathType.LogName, "*[System[(EventID=8004)]]"));
            watcher.EventRecordWritten += (_, e) =>
            {
                try
                {
                    using var record = e.EventRecord;
                    if (record is null) return;
                    var data = XElement.Parse(record.ToXml()).Descendants().ToList();
                    var path = data.FirstOrDefault(d => d.Name.LocalName == "FullFilePath")?.Value;
                    if (!string.IsNullOrEmpty(path)) refused(path, data.FirstOrDefault(d => d.Name.LocalName == "TargetUser")?.Value);
                }
                catch (Exception ex) { failed(ex); }
            };
            watcher.Enabled = true;
            return watcher;
        }
        catch (Exception ex)
        {
            failed(ex);
            return null;
        }
    }
}
