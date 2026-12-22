using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Answers the tray app over a named pipe. Any signed-in user can connect, but everything that loosens the
/// rules needs the parent PIN, which is checked here in the service, with a lockout after repeated wrong guesses.
/// </summary>
public sealed class PipeServer : BackgroundService
{
    private const int MaxMinutes = 12 * 60;

    private readonly LimiterRuntime _runtime;
    private readonly UpdateService _updates;
    private readonly ILogger<PipeServer> _log;

    public PipeServer(LimiterRuntime runtime, UpdateService updates, ILogger<PipeServer> log)
    {
        _runtime = runtime;
        _updates = updates;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleAsync(connected, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Pipe accept failed");
                if (!_firstCreated && ex is UnauthorizedAccessException or IOException)
                    _runtime.Alert("pipe-taken", "FocusGuard", "Another program was using FocusGuard's connection to the tray. FocusGuard keeps trying.", TimeSpan.FromHours(1));
                await Task.Delay(1000, stoppingToken);
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private bool _firstCreated;

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            Ipc.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (_firstCreated ? 0 : PipeOptions.FirstPipeInstance), 4096, 4096, security)
            .Also(() => _firstCreated = true);
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
                var request = line is null ? null : Ipc.Deserialize<IpcRequest>(line);
                var response = request is null ? IpcResponse.Fail("Bad request")
                    : request.Command == IpcCommands.RequestPinReset ? await RequestPinResetAsync(ct)
                    : request.Command == IpcCommands.SitesOpen ? SitesOpen(pipe, request)
                    : request.Command == IpcCommands.TrayAlive ? TrayAlive(pipe)
                    : Handle(request);
                await writer.WriteLineAsync(Ipc.Serialize(response));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Pipe request failed");
            }
        }
    }

    public IpcResponse Handle(IpcRequest request)
    {
        var now = TrustedClock.Now;
        switch (request.Command)
        {
            case IpcCommands.Status:
                return IpcResponse.Success(_runtime.BuildStatus(now));

            case IpcCommands.AskForTime:
                return AskForTime(request, now);

            case IpcCommands.ResetPin:
                return ResetPin(request, now);

            case IpcCommands.CloseNow:
                // Only ever closes an app the rules already block, so it needs no PIN.
                if (string.IsNullOrWhiteSpace(request.RuleId) || string.IsNullOrWhiteSpace(request.ItemName))
                    return IpcResponse.Fail("Choose an app.");
                _runtime.RequestCloseNow(request.RuleId, request.ItemName, now);
                return IpcResponse.Success();

            case IpcCommands.CheckForUpdates:
                _updates.CheckNow();
                return IpcResponse.Success(_runtime.BuildStatus(now));

            case IpcCommands.StartOverride:
            case IpcCommands.ClearOverrides:
            case IpcCommands.SetPin:
            case IpcCommands.Maintenance:
            case IpcCommands.SetEnabled:
            case IpcCommands.SetAppGroup:
            case IpcCommands.SetDefaultGroup:
            case IpcCommands.VerifyPin:
            case IpcCommands.EndMaintenance:
            case IpcCommands.DeclineRequest:
            case IpcCommands.SetParentEmail:
            case IpcCommands.Activity:
            case IpcCommands.SaveGroup:
            case IpcCommands.DeleteGroup:
            case IpcCommands.SetAutoSort:
            case IpcCommands.SetWebsites:
            case IpcCommands.SetSiteGroup:
            case IpcCommands.RemoveSite:
            case IpcCommands.SetSiteDefault:
                if (CheckPin(request.Pin, now, allowWhenUnset: request.Command == IpcCommands.SetPin) is { } pinError)
                    return IpcResponse.Fail(pinError);
                return request.Command switch
                {
                    IpcCommands.StartOverride => StartOverride(request, now),
                    IpcCommands.ClearOverrides => ClearOverrides(now),
                    IpcCommands.SetPin => SetPin(request, now),
                    IpcCommands.SetEnabled => SetEnabled(request, now),
                    IpcCommands.SetAppGroup => SetAppGroup(request, now),
                    IpcCommands.SetDefaultGroup => SetDefaultGroup(request, now),
                    IpcCommands.SetAutoSort => SetAutoSort(request, now),
                    IpcCommands.SetWebsites => SetWebsites(request, now),
                    IpcCommands.SetSiteGroup => ChangeSites(c => SiteRules.Set(c, request.Site, request.Group ?? Group.Blocked, request.GroupId), $"{request.Site} set to {request.Group}", now),
                    IpcCommands.RemoveSite => ChangeSites(c => SiteRules.Remove(c, request.RuleId), $"{request.RuleId} taken off the list", now),
                    IpcCommands.SetSiteDefault => SetSiteDefault(request, now),
                    IpcCommands.VerifyPin => IpcResponse.Success(_runtime.BuildStatus(now)),
                    IpcCommands.EndMaintenance => EndMaintenance(now),
                    IpcCommands.DeclineRequest => DeclineRequest(request, now),
                    IpcCommands.SetParentEmail => SetParentEmail(request, now),
                    IpcCommands.SaveGroup => SaveGroup(request, now),
                    IpcCommands.DeleteGroup => DeleteGroup(request, now),
                    IpcCommands.Activity => new IpcResponse { Ok = true, Activity = _runtime.RecentActivity(now - ActivityLog.KeepFor, 1000) },
                    _ => Maintenance(request, now),
                };

            default:
                return IpcResponse.Fail("Unknown command");
        }
    }

    private string? CheckPin(string? pin, DateTimeOffset now, bool allowWhenUnset)
    {
        var stored = _runtime.Config.ParentPin;
        if (stored is null && _runtime.SettingsLost)
            return "FocusGuard's settings were lost, so blocking stays on. To set a new PIN, run FocusGuard Setup again.";
        if (stored is null)
            return allowWhenUnset ? null : "No parent PIN has been set yet.";
        if (string.IsNullOrEmpty(pin))
            return "Enter the parent PIN."; // Not a guess, so it doesn't count towards the lockout.
        var (ok, lockedUntil) = _runtime.PinAttempts.Check(() => PinHasher.Verify(pin, stored), now);
        if (ok) return null;
        _log.LogWarning("Wrong parent PIN entered");
        return lockedUntil is { } until ? $"Too many wrong PINs. Try again after {TimeText(until)}." : "Wrong PIN.";
    }

    private IpcResponse AskForTime(IpcRequest request, DateTimeOffset now)
    {
        var ruleId = string.IsNullOrWhiteSpace(request.RuleId) ? RuleEngine.UnlistedRuleId : request.RuleId;
        var rule = _runtime.Config.Rules.FirstOrDefault(r => r.Id == ruleId);
        if (rule is null && !RuleEngine.IsUnlisted(ruleId) && SiteNames.FromId(ruleId) is null) return IpcResponse.Fail("Unknown app or website.");
        var minutes = Math.Clamp(request.Minutes == 0 ? 30 : request.Minutes, 5, 240);
        var name = _runtime.NameForRule(ruleId);

        _runtime.UpdateState(s => s with
        {
            PendingRequests = s.PendingRequests.Where(r => r.RuleId != ruleId)
                .Append(new TimeRequest(now, ruleId, name, minutes)).ToList(),
        });
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Asked, name, $"Asked for {ActivityLog.Duration(minutes)}"));
        _log.LogInformation("Time requested: {Name} for {Minutes} minutes", name, minutes);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse StartOverride(IpcRequest request, DateTimeOffset now)
    {
        if (request.Kind is not { } kind) return IpcResponse.Fail("Choose what to allow.");
        if (request.Minutes is < 1 or > MaxMinutes) return IpcResponse.Fail("Choose between 1 minute and 12 hours.");
        if (kind == OverrideKind.UnlockItem && string.IsNullOrWhiteSpace(request.RuleId)) return IpcResponse.Fail("Choose an app or website.");

        var ruleId = kind == OverrideKind.UnlockItem ? request.RuleId : null;
        var entry = new Override { Kind = kind, RuleId = ruleId, Until = now.AddMinutes(request.Minutes), Source = "pin" };
        _runtime.UpdateState(s => s with
        {
            // A new mode replaces any running mode, so "latest wins" is also what the parent sees.
            Overrides = s.Overrides
                .Where(o => kind == OverrideKind.UnlockItem ? !(o.Kind == kind && o.RuleId == ruleId) : o.Kind == OverrideKind.UnlockItem)
                .Append(entry).ToList(),
            PendingRequests = kind == OverrideKind.FreeTime
                ? new List<TimeRequest>()
                : s.PendingRequests.Where(r => r.RuleId != ruleId).ToList(),
        });
        var what = kind switch
        {
            OverrideKind.FreeTime => "Everything",
            OverrideKind.UnlockItem => _runtime.NameForRule(ruleId),
            _ => "Homework mode",
        };
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Allowed, what, $"{ActivityLog.Duration(request.Minutes)}, with the PIN at this PC"));
        _log.LogInformation("Override started at the PC: {Kind} {Rule} for {Minutes} minutes", kind, ruleId, request.Minutes);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ClearOverrides(DateTimeOffset now)
    {
        _runtime.UpdateState(s => s with { Overrides = new List<Override>() });
        _log.LogInformation("All overrides ended at the PC");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetPin(IpcRequest request, DateTimeOffset now)
    {
        try
        {
            var hash = PinHasher.Create(request.NewPin ?? "");
            _runtime.UpdateConfig(c => c with { ParentPin = hash });
            _log.LogInformation("Parent PIN changed");
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
    }

    private readonly PinReset _reset = new();
    private static readonly HttpClient ResetHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// Forgot PIN: makes a one-time code and asks focusguard.uk to email it to the parent email. The website sends the
    /// email and keeps nothing; the code's hash stays only in this service's memory.
    /// </summary>
    private async Task<IpcResponse> RequestPinResetAsync(CancellationToken ct)
    {
        var email = _runtime.Config.ParentEmail;
        if (string.IsNullOrEmpty(email))
            return IpcResponse.Fail("No parent email is set, so a code can't be sent. Add one in Settings next time you're in the Parent panel.");
        var now = TrustedClock.Now;
        string? code;
        lock (_reset) code = _reset.Issue(now, out var wait);
        if (code is null) return IpcResponse.Fail("A code was sent a moment ago. Check your email, or try again in a couple of minutes.");
        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = email, ["code"] = code });
            using var reply = await ResetHttp.PostAsync(PinResetUrl, body, ct);
            if (!reply.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)reply.StatusCode}");
        }
        catch (Exception ex)
        {
            lock (_reset) _reset.Cancel();
            _log.LogWarning(ex, "Could not send the PIN reset code");
            return IpcResponse.Fail("The code couldn't be sent. Check the PC is online and try again.");
        }
        _log.LogInformation("PIN reset code sent");
        return IpcResponse.Success(new StatusInfo { ParentEmailMasked = ParentEmail.Mask(email) });
    }

    public static readonly Uri PinResetUrl = new("https://focusguard.uk/api/send-code.php");

    private IpcResponse ResetPin(IpcRequest request, DateTimeOffset now)
    {
        try { PinHasher.ValidatePin(request.NewPin ?? ""); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); } // check before using up the code
        string? error;
        lock (_reset) error = _reset.Verify(request.Code, now);
        if (error is not null) { _log.LogWarning("Wrong PIN reset code"); return IpcResponse.Fail(error); }
        try
        {
            var hash = PinHasher.Create(request.NewPin ?? "");
            _runtime.UpdateConfig(c => c with { ParentPin = hash });
            _runtime.PinAttempts.RecordResult(true, now);
            _log.LogInformation("Parent PIN reset with an emailed code");
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
    }

    private IpcResponse SetParentEmail(IpcRequest request, DateTimeOffset now)
    {
        var email = request.Email?.Trim() ?? "";
        if (email.Length > 0 && !ParentEmail.LooksValid(email)) return IpcResponse.Fail("That email address doesn't look right.");
        _runtime.UpdateConfig(c => c with { ParentEmail = email.Length > 0 ? email : null });
        _log.LogInformation("Parent email {Action}", email.Length > 0 ? "set" : "removed");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetEnabled(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } enabled) return IpcResponse.Fail("Say whether to turn blocking on or off.");
        _runtime.UpdateConfig(c => c with { Enabled = enabled });
        _log.LogWarning("Blocking turned {State} at the PC", enabled ? "on" : "off (setup mode)");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetAppGroup(IpcRequest request, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(request.ExePath) || request.Group is not { } group)
            return IpcResponse.Fail("Choose an app and a group.");
        try
        {
            var displayName = _runtime.FindSeen(request.ExePath)?.DisplayName;
            _runtime.UpdateConfig(c => RuleEditor.SetAppGroup(c, request.ExePath, group, displayName, request.GroupId));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        _log.LogInformation("{Exe} set to {Group} at the PC", request.ExePath, group);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SaveGroup(IpcRequest request, DateTimeOffset now)
    {
        if (request.AppGroup is not { } group) return IpcResponse.Fail("No group given.");
        string? id = null;
        try
        {
            _runtime.UpdateConfig(c => { var (next, savedId) = AppGroups.Save(c, group); id = savedId; return next; });
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        _log.LogInformation("App group {Name} saved at the PC", group.Name);
        return new IpcResponse { Ok = true, Status = _runtime.BuildStatus(now), GroupId = id };
    }

    private IpcResponse DeleteGroup(IpcRequest request, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(request.GroupId)) return IpcResponse.Fail("No group given.");
        try
        {
            _runtime.UpdateConfig(c => AppGroups.Delete(c, request.GroupId));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        _log.LogInformation("App group {Id} removed at the PC", request.GroupId);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetDefaultGroup(IpcRequest request, DateTimeOffset now)
    {
        if (request.Group is not (Group.Always or Group.Blocked) || request.Group is not { } group)
            return IpcResponse.Fail("Choose allow or block for apps on no list.");
        _runtime.UpdateConfig(c => c with { DefaultGroup = group });
        _log.LogWarning("Apps and sites on no list are now {Group}", group == Group.Always ? "allowed" : "blocked");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetAutoSort(IpcRequest request, DateTimeOffset now)
    {
        var on = request.Enabled ?? true;
        _runtime.UpdateConfig(c => c with { AutoSortApps = on });
        _log.LogInformation("Sorting new apps automatically is {State}", on ? "on" : "off");
        if (on) _runtime.AutoSortKnownApps();
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private static readonly string TrayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");

    /// <summary>The message comes from FocusGuard's own tray app, not from another program.</summary>
    private static bool IsTray(NamedPipeServerStream pipe) =>
        NativeMethods.GetPipeClientProcess(pipe.SafePipeHandle) is { } id &&
        string.Equals(NativeMethods.GetProcessPath(id), TrayPath, StringComparison.OrdinalIgnoreCase);

    private IpcResponse TrayAlive(NamedPipeServerStream pipe)
    {
        var fromTray = IsTray(pipe);
        if (fromTray && NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is { } session) _runtime.TrayHeard(session, TrustedClock.Now);
        return new IpcResponse { Ok = fromTray };
    }

    /// <summary>Only sites in a limited user's own session count: nobody else's browsing is looked at or kept.</summary>
    private IpcResponse SitesOpen(NamedPipeServerStream pipe, IpcRequest request)
    {
        if (!IsTray(pipe)) return IpcResponse.Fail("Only FocusGuard's own icon by the clock can say which websites are open.");
        if (NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is not { } session || _runtime.IsSessionLimited(session) != true)
            return new IpcResponse { Ok = true }; // No verdicts tells the tray to stop looking.
        var verdicts = _runtime.SitesOpen(request.Sites ?? new List<string>(), request.BackgroundSites ?? new List<string>(), TrustedClock.Now);
        if (request.Unreadable is { Count: > 0 } unreadable) _runtime.CloseUnreadable(unreadable, session, TrustedClock.Now);
        return new IpcResponse { Ok = true, Verdicts = verdicts };
    }

    private IpcResponse SetWebsites(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to turn website rules on or off.");
        return ChangeSites(c => c with { WebsitesOn = on }, $"Website rules turned {(on ? "on" : "off")}", now);
    }

    private IpcResponse SetSiteDefault(IpcRequest request, DateTimeOffset now)
    {
        if (request.Group is not (Group.Always or Group.Blocked) || request.Group is not { } group)
            return IpcResponse.Fail("Choose allow or block for websites on no list.");
        return ChangeSites(c => c with { SiteDefaultGroup = group }, $"Websites on no list are now {(group == Group.Always ? "allowed" : "blocked")}", now);
    }

    private IpcResponse ChangeSites(Func<LimiterConfig, LimiterConfig> change, string what, DateTimeOffset now)
    {
        try
        {
            _runtime.UpdateConfig(change);
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        _log.LogInformation("{What}, at the PC", what);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse DeclineRequest(IpcRequest request, DateTimeOffset now)
    {
        var declined = _runtime.State.PendingRequests.FirstOrDefault(r => r.RuleId == request.RuleId);
        _runtime.UpdateState(s => s with { PendingRequests = s.PendingRequests.Where(r => r.RuleId != request.RuleId).ToList() });
        if (declined is not null)
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Declined, declined.ItemName, $"Asked for {ActivityLog.Duration(declined.Minutes)}"));
        _log.LogInformation("Request for {Rule} declined at the PC", request.RuleId);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse EndMaintenance(DateTimeOffset now)
    {
        _runtime.UpdateState(s => s with { MaintenanceUntil = null });
        _log.LogInformation("Maintenance mode ended");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse Maintenance(IpcRequest request, DateTimeOffset now)
    {
        var minutes = Math.Clamp(request.Minutes == 0 ? 30 : request.Minutes, 1, 120);
        _runtime.UpdateState(s => s with { MaintenanceUntil = now.AddMinutes(minutes) });
        ServiceSecurity.Apply(ServiceSecurity.Default, _log); // Lets the uninstaller stop and delete the services.
        _log.LogWarning("Maintenance mode for {Minutes} minutes: enforcement and watchdogs paused", minutes);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private static string TimeText(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == TrustedClock.Now.Date ? local.ToString("HH:mm") : local.ToString("ddd HH:mm");
    }

}

internal static class PipeExtensions
{
    public static T Also<T>(this T value, Action action)
    {
        action();
        return value;
    }
}
