using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Tries every 10 minutes whether FocusGuard can still do its work: something else on the PC, such as an antivirus rule,
/// can stop it without anyone noticing. The other parts put right what they can; this tells the parent what stays wrong.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SelfCheckService : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2), Between = TimeSpan.FromMinutes(10);
    /// <summary>Two files, because replacing one is what an update does. <see cref="ProgramFolderGuard"/> leaves them out of its record.</summary>
    internal const string TestFile = "self-check.tmp", NewTestFile = "self-check.new";
    /// <summary>Starts FocusGuard's own program doing nothing at all, to be closed again.</summary>
    internal const string WaitArgument = "self-check-wait";
    private static readonly TimeSpan WaitsFor = TimeSpan.FromSeconds(20);

    private readonly LimiterRuntime _runtime;
    private readonly UpdateService _updates;
    private readonly ILogger<SelfCheckService> _log;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SelfCheckTrouble _trouble = new();

    public SelfCheckService(LimiterRuntime runtime, UpdateService updates, PipeServer commands, ILogger<SelfCheckService> log)
    {
        commands.CheckSelf = CheckNow;
        _runtime = runtime;
        _updates = updates;
        _log = log;
    }

    /// <summary>What the program started by <see cref="TryPrograms"/> does.</summary>
    public static int Wait()
    {
        Thread.Sleep(WaitsFor);
        return 0;
    }

    /// <summary>Returns at once. The result shows on the page that asked.</summary>
    private void CheckNow()
    {
        _runtime.SelfCheck = _runtime.SelfCheck with { Running = true };
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = FirstCheck;
        while (!stoppingToken.IsCancellationRequested)
        {
            bool asked;
            try { asked = await _wake.WaitAsync(wait, stoppingToken); }
            catch (OperationCanceledException) { return; }
            wait = Between;
            try
            {
                // Paused for an update or a removal: its files are being replaced.
                if (_runtime.InMaintenance(TrustedClock.Now)) continue;
                _runtime.SelfCheck = _runtime.SelfCheck with { Running = true };
                var known = !asked || await TryWebsiteAsync(stoppingToken);
                var result = new SelfCheckResult(TrustedClock.Now, await Task.Run(() => Look(known), stoppingToken));
                _runtime.SelfCheck = new SelfCheckInfo(result, true);
                Tell(result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "The self-check failed"); }
            finally { _runtime.SelfCheck = _runtime.SelfCheck with { Running = false }; }
        }
    }

    private void Tell(SelfCheckResult result)
    {
        var (failing, works) = _trouble.Look(result);
        foreach (var id in failing)
        {
            if (id == SelfCheck.Start) _runtime.AlertStartBlocked();
            else if (SelfCheck.Alert(id) is { } what) _runtime.Alert("self-check-" + id, "FocusCollie", $"{what} {_runtime.WhyStopped()}", TimeSpan.FromDays(1));
        }
        if (works.Any(id => id == SelfCheck.Start || SelfCheck.Alert(id) is not null))
            _runtime.Alert("self-check-works", "FocusCollie", "What was stopping FocusCollie has gone, and it works properly again.", TimeSpan.FromHours(1));
    }

    /// <summary>Looks for newer lists, which come from the same place as updates. Otherwise the last regular look counts.</summary>
    /// <returns>False when that takes too long, so there is no answer yet.</returns>
    private async Task<bool> TryWebsiteAsync(CancellationToken ct)
    {
        _updates.CheckListsNow();
        for (var i = 0; i < 60 && _runtime.ListsChecking; i++) await Task.Delay(500, ct);
        return !_runtime.ListsChecking;
    }

    private List<SelfCheckItem> Look(bool updatesKnown)
    {
        var items = TryPrograms();
        items.Add(new(SelfCheck.Files, TryFiles()));
        items.Add(new(SelfCheck.Guard, GuardRuns()));
        items.Add(new(SelfCheck.Icon, IconRuns()));
        items.Add(new(SelfCheck.Rules, _runtime.Config is { Enabled: true, WebsitesOn: true } ? !_runtime.WebsiteRulesFailing : null));
        var looked = _runtime.UpdatesReached;
        bool? updates = updatesKnown ? looked?.Ok : null;
        // Without a phone FocusGuard only goes there every few hours, and an old answer says nothing about now.
        var website = _runtime.RelayWorks ?? (looked is { } l && TrustedClock.Now - l.At < TimeSpan.FromMinutes(30) ? updates : null);
        var offline = (website is false || updates is false) && !InternetCheck.Online(_log) ? "PC is offline" : null;
        items.Add(new(SelfCheck.Website, website, offline));
        items.Add(new(SelfCheck.Updates, updates, offline));
        return items;
    }

    /// <summary>Starts a program and closes it, which are the two things that blocking and updating depend on.</summary>
    private List<SelfCheckItem> TryPrograms()
    {
        Process? test = null;
        try
        {
            test = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, WaitArgument) { UseShellExecute = false, CreateNoWindow = true });
            // Something can also let it start and end it at once.
            if (test is null || test.WaitForExit(1000)) return new() { new(SelfCheck.Start, false), new(SelfCheck.Close, null) };
        }
        catch (Win32Exception ex)
        {
            test?.Dispose();
            _log.LogWarning(ex, "The self-check couldn't start a program (Windows error {Code})", ex.NativeErrorCode);
            return new() { new(SelfCheck.Start, false), new(SelfCheck.Close, null) };
        }
        using (test)
        {
            var closed = true;
            try
            {
                test.Kill();
                closed = test.WaitForExit(5000);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception ex)
            {
                _log.LogWarning(ex, "The self-check couldn't close a program (Windows error {Code})", ex.NativeErrorCode);
                closed = false;
            }
            return new() { new(SelfCheck.Start, true), new(SelfCheck.Close, closed) };
        }
    }

    private bool TryFiles()
    {
        var file = Path.Combine(AppContext.BaseDirectory, TestFile);
        var newer = Path.Combine(AppContext.BaseDirectory, NewTestFile);
        try
        {
            File.WriteAllText(file, "1");
            File.WriteAllText(newer, "2");
            File.Move(newer, file, overwrite: true);
            return File.ReadAllText(file) == "2";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "The self-check couldn't replace a file in FocusCollie's folder");
            return false;
        }
        finally
        {
            foreach (var made in new[] { file, newer })
                try { File.Delete(made); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool? GuardRuns()
    {
        try
        {
            using var guard = new ServiceController(ServiceRoles.GuardServiceName);
            return guard.Status == ServiceControllerStatus.Running;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Null while nobody FocusGuard limits is using the PC, or blocking is off.</summary>
    private bool? IconRuns()
    {
        if (!_runtime.Config.Enabled) return null;
        var children = SessionLauncher.ActiveSessions(_ => { }).Where(id => _runtime.IsSessionLimited(id) == true).ToList();
        if (children.Count == 0) return null;
        var running = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
            using (p) running.Add(p.SessionId);
        return children.All(running.Contains);
    }
}
