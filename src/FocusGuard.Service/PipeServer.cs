using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Answers the tray app over a named pipe. Any signed-in user can connect, but everything that loosens the
/// rules needs the parent PIN, which is checked here in the service, with a lockout after repeated wrong guesses.
/// </summary>
public sealed partial class PipeServer : BackgroundService
{
    private readonly LimiterRuntime _runtime;
    private readonly UpdateService _updates;
    /// <summary>Set by <see cref="SelfCheckService"/>.</summary>
    public Action? CheckSelf { get; set; }
    /// <summary>Set by <see cref="PhoneLinkService"/>: says goodbye to the phones' server.</summary>
    public Func<Task>? TurningOff { get; set; }
    private readonly ILogger<PipeServer> _log;

    /// <summary>Set by <see cref="PhoneLinkService"/>, which also runs phones' commands through <see cref="HandleFromPhone"/>.</summary>
    public PhoneLink? Phones { get; set; }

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
                    _runtime.Alert("pipe-taken", "FocusCollie", "Another program was using FocusCollie's connection to the tray. FocusCollie keeps trying.", TimeSpan.FromHours(1));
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
                    : request.Command == IpcCommands.SitesOpen ? SitesOpen(pipe, request)
                    : request.Command == IpcCommands.Status ? StatusFor(pipe, request)
                    : request.Command == IpcCommands.ReprieveStuck ? ReprieveStuck(pipe, request)
                    : request.Command == IpcCommands.VerifyPin ? VerifyPinFor(pipe, request)
                    : request.Command == IpcCommands.MakeParentAccount ? await MakeParentAccountAsync(pipe, request, ct)
                    : request.Command == IpcCommands.UndoParentAccount ? UndoParentAccount(pipe, request)
                    : request.Command == IpcCommands.TrayAlive ? TrayAlive(pipe)
                    : request.Command == IpcCommands.TurningOff ? await TurningOffAsync(pipe)
                    : request.Command is IpcCommands.FirefoxPage or IpcCommands.FirefoxTabs ? Firefox(pipe, request)
                    : request.Command == IpcCommands.PreviewTaken ? new IpcResponse { Ok = IsTray(pipe) && _runtime.Previews.Take(request.Preview, TrustedClock.Now) }
                    : await AnswerAsync(request, ct);
                await writer.WriteLineAsync(Ipc.Serialize(response));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Pipe request failed");
            }
        }
    }

    /// <summary>Answers any request from the tray app, including the ones that go out to focusguard.uk.</summary>
    public async Task<IpcResponse> AnswerAsync(IpcRequest request, CancellationToken ct) => request.Command switch
    {
        IpcCommands.RequestPinReset => await RequestPinResetAsync(request, ct),
        IpcCommands.PairPhone => await PairPhoneAsync(request, ct),
        IpcCommands.StartParentPassword => await StartParentPasswordAsync(request, ct),
        IpcCommands.SendReport => await SendReportAsync(request, ct),
        IpcCommands.PreviewSite => CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError ? IpcResponse.Fail(pinError)
            : new IpcResponse { Ok = true, Preview = await _runtime.PreviewAsync(request.RuleId, request.Site) },
        _ => Handle(request),
    };

    public IpcResponse Handle(IpcRequest request)
    {
        var now = TrustedClock.Now;
        switch (request.Command)
        {
            case IpcCommands.Status:
                return IpcResponse.Success(_runtime.BuildStatus(now));

            case IpcCommands.AskForTime when request.RuleId == PcHours.RuleId:
                return AskForPcTime(request, now);

            case IpcCommands.AskForTime:
                return AskForTime(request, now);

            case IpcCommands.UseReward:
                return UseReward(now);

            case IpcCommands.ResetPin:
                return ResetPin(request, now);

            case IpcCommands.ResetPinWithWord:
                return ResetPinWithWord(request, now);

            case IpcCommands.PinResetAnswer:
                return new IpcResponse { Ok = true, PinAnswer = _runtime.PinApproval.Look(request.Code, now) };

            case IpcCommands.ParentAccountAnswer:
                return new IpcResponse { Ok = true, PinAnswer = _runtime.AccountApproval.Look(request.Code, now) };

            case IpcCommands.CloseNow:
                // Only ever closes an app the rules already block, so it needs no PIN.
                if (string.IsNullOrWhiteSpace(request.RuleId) || string.IsNullOrWhiteSpace(request.ItemName))
                    return IpcResponse.Fail("Choose an app.");
                _runtime.RequestCloseNow(request.RuleId, request.ItemName, now);
                return IpcResponse.Success();

            // These only ever change the child's own list of homework, so they need no PIN. It must be on.
            case IpcCommands.AddHomework:
            case IpcCommands.TickHomework:
            case IpcCommands.HomeworkFound:
                return ChangeHomework(request, now);

            // Only about the uninstall a parent began with the PIN: nobody else has its id.
            case IpcCommands.UninstallStarted:
            case IpcCommands.UninstallEnded:
                return MoreAboutUninstall(request, now);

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
            case IpcCommands.AlertsSeen:
            case IpcCommands.Antivirus:
            case IpcCommands.PcFacts:
            case IpcCommands.SetAntivirusPassword:
            case IpcCommands.AntivirusNewsSeen:
            case IpcCommands.ChangesSeen:
            case IpcCommands.UndoChange:
            case IpcCommands.SaveGroup:
            case IpcCommands.DeleteGroup:
            case IpcCommands.SiteVisits:
            case IpcCommands.SetSiteHistory:
            case IpcCommands.SetSearchWords:
            case IpcCommands.DeleteSiteVisits:
            case IpcCommands.SetBrowserGamesOff:
            case IpcCommands.SetSafeSearch:
            case IpcCommands.SetNoAiAnswers:
            case IpcCommands.SetSendSites:
            case IpcCommands.SitesSent:
            case IpcCommands.DismissSite:
            case IpcCommands.SetOtherBrowsers:
            case IpcCommands.SetAutoSort:
            case IpcCommands.SetStartup:
            case IpcCommands.SetAppRules:
            case IpcCommands.AppRulesNote:
            case IpcCommands.CheckPrograms:
            case IpcCommands.CheckLists:
            case IpcCommands.SetBetaUpdates:
            case IpcCommands.SetClosingNotice:
            case IpcCommands.SetLanguage:
            case IpcCommands.SelfCheck:
            case IpcCommands.CheckSelfNow:
            case IpcCommands.StartLearning:
            case IpcCommands.EndLearning:
            case IpcCommands.KeepLearning:
            case IpcCommands.WhatWeFound:
            case IpcCommands.AcceptFound:
            case IpcCommands.SetSendUnknown:
            case IpcCommands.SetSendProgram:
            case IpcCommands.MakeFeedback:
            case IpcCommands.Uninstalling:
            case IpcCommands.SetWebsites:
            case IpcCommands.SetSiteGroup:
            case IpcCommands.RemoveSite:
            case IpcCommands.LookInGroup:
            case IpcCommands.SetSiteDefault:
            case IpcCommands.MakeReport:
            case IpcCommands.RemovePhone:
            case IpcCommands.StopSharing:
            case IpcCommands.SetPcHours:
            case IpcCommands.SetParentLock:
            case IpcCommands.SetHomeworkTimes:
            case IpcCommands.SetHomeworkItem:
            case IpcCommands.SetSiteLimit:
            case IpcCommands.RemoveSiteLimit:
            case IpcCommands.SetRewards:
            case IpcCommands.AddSpecialDay:
            case IpcCommands.RemoveSpecialDay:
            case IpcCommands.SetHomeworkList:
            case IpcCommands.AddHomeworkSource:
            case IpcCommands.RemoveHomeworkSource:
            case IpcCommands.SetHomeworkChild:
            case IpcCommands.RemoveHomeworkChild:
            case IpcCommands.CancelPinReset:
            case IpcCommands.SetWord:
            case IpcCommands.ParentAccountInfo:
            case IpcCommands.SetParentPassword:
            case IpcCommands.CancelParentPassword:
            case IpcCommands.RefuseParentAccount:
            case IpcCommands.NewAuthenticator:
            case IpcCommands.SetAuthenticator:
                if (CheckPin(request.Pin, now, allowWhenUnset: request.Command == IpcCommands.SetPin) is { } pinError)
                    return IpcResponse.Fail(pinError);
                return Run(request, now);

            default:
                return IpcResponse.Fail("Unknown command");
        }
    }

    /// <summary>
    /// Runs a parent command from a paired phone. The phone proved itself with its key, so there is no PIN.
    /// <see cref="PhoneLink"/> decides which commands a phone may send.
    /// </summary>
    public IpcResponse HandleFromPhone(IpcRequest request, PhoneSummary phone)
    {
        var now = TrustedClock.Now;
        _log.LogInformation("{Command} from {Phone}", request.Command, phone.Name);
        var response = Run(request, now, phone);
        // A parent who sets a new PIN from their phone shouldn't then be locked out by earlier wrong guesses.
        if (request.Command == IpcCommands.SetPin && response.Ok) _runtime.PinAttempts.RecordResult(true, now);
        return response;
    }

    private IpcResponse CheckLists(DateTimeOffset now)
    {
        _updates.CheckListsNow();
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse CheckSelfNow()
    {
        if (_runtime.InMaintenance(TrustedClock.Now)) return IpcResponse.Fail("FocusCollie is paused. Try again once it is back.");
        if (CheckSelf is not { } check) return IpcResponse.Fail("FocusCollie can't check itself here.");
        check();
        return new IpcResponse { Ok = true, SelfCheck = _runtime.SelfCheck };
    }

    /// <summary>For a parent's phone, so the Parent panel isn't opened on the PC afterwards.</summary>
    private IpcResponse CheckForUpdates(DateTimeOffset now)
    {
        if (!_runtime.Config.AutoUpdate) return IpcResponse.Fail("Automatic updates are off on this PC.");
        _updates.CheckNow(reopenParent: false);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetBetaUpdates(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to get beta versions.");
        if (on && !_runtime.Config.AutoUpdate) return IpcResponse.Fail("Automatic updates are off on this PC, so it can't get beta versions.");
        var changed = _runtime.Config.BetaUpdates != on;
        _runtime.UpdateConfig(c => c with { BetaUpdates = on });
        if (changed) NoteSetting("Beta versions", on ? "Turned on" : "Turned off", $"Beta versions were turned {(on ? "on" : "off")}", now, null);
        if (changed && on) _updates.CheckNow();
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetClosingNotice(IpcRequest request, DateTimeOffset now)
    {
        if (!ClosingNotice.Choices.Contains(request.Minutes)) return IpcResponse.Fail($"Choose {string.Join(", ", ClosingNotice.Choices.SkipLast(1))} or {ClosingNotice.Choices[^1]} minutes.");
        var changed = _runtime.Config.ClosingNotice != request.Minutes;
        _runtime.UpdateConfig(c => c with { ClosingNotice = request.Minutes });
        if (changed) NoteSetting("Warning before closing", $"Set to {request.Minutes} minutes", $"The warning before apps and websites close was set to {request.Minutes} minutes", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetLanguage(IpcRequest request, DateTimeOffset now)
    {
        if (request.Language is { } asked && !Words.Known(asked)) return IpcResponse.Fail("Choose a language from the list.");
        var changed = _runtime.Config.Language != request.Language;
        _runtime.UpdateConfig(c => c with { Language = request.Language });
        var name = Words.Languages.FirstOrDefault(l => l.Key == request.Language).Value;
        if (changed) NoteSetting("Language", name is null ? "Set to the language of Windows" : $"Set to {name}", name is null ? "FocusCollie now uses the language of Windows" : $"FocusCollie's language was set to {name}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private async Task<IpcResponse> PairPhoneAsync(IpcRequest request, CancellationToken ct)
    {
        if (CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (Phones is null) return IpcResponse.Fail("FocusCollie is still starting. Try again in a moment.");
        try
        {
            return new IpcResponse { Ok = true, PhoneOffer = await Phones.CreateOfferAsync(ct) };
        }
        catch (InvalidOperationException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Could not make a phone code");
            return IpcResponse.Fail("Couldn't reach focusguard.uk. Check the PC is online and try again.");
        }
    }

    /// <summary>The report the parent was last shown. Only this is ever sent, so what they read is what goes.</summary>
    private volatile string? _report;

#if DEBUG
    // For testing against a local copy, the same as the relay's address.
    public static readonly Uri ReportUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_REPORT") ?? "https://focusguard.uk/api/report.php");
#else
    public static readonly Uri ReportUrl = new("https://focusguard.uk/api/report.php");
#endif

    private async Task<IpcResponse> SendReportAsync(IpcRequest request, CancellationToken ct)
    {
        if (CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (_report is not { } report) return IpcResponse.Fail("Open the report again, then send it.");
        var response = await SendReportAsync(report, request.Note, request.Email, null, ct);
        if (response.Ok) _report = null;
        return response;
    }

    /// <param name="phone">The phone the parent read it on, or null for this PC.</param>
    public async Task<IpcResponse> SendReportAsync(string report, string? note, string? email, PhoneSummary? phone, CancellationToken ct)
    {
        email = email?.Trim() ?? "";
        if (email.Length > 0 && !ParentEmail.LooksValid(email)) return IpcResponse.Fail("That email address doesn't look right.");
        note = note?.Trim() ?? "";
        if (note.Length > AppReport.MaxNote) note = note[..AppReport.MaxNote];
        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["report"] = report, ["note"] = note, ["email"] = email });
            using var reply = await ResetHttp.PostAsync(ReportUrl, body, ct);
            if (reply.StatusCode == System.Net.HttpStatusCode.TooManyRequests) return IpcResponse.Fail("Several reports were sent in the last hour. Please try again later.");
            if (!reply.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)reply.StatusCode}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Could not send the report");
            return IpcResponse.Fail("The report couldn't be sent. Check the PC is online and try again.");
        }
        var now = TrustedClock.Now;
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Report", $"Sent to FocusCollie from {phone?.Name ?? "this PC"}"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse RemovePhone(IpcRequest request, DateTimeOffset now)
    {
        if (request.PhoneId is null || Phones?.Remove(request.PhoneId) != true) return IpcResponse.Fail("That phone isn't connected any more.");
        _log.LogInformation("Phone {Id} removed at the PC", request.PhoneId);
        if (Phones.Phones.Count == 0) _runtime.UpdateConfig(c => c with { HadPhone = false });
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>Uses rules a parent chose on a phone, or was shown there from another of their PCs. Throws an <see cref="ArgumentException"/> when they can't be used, and then nothing is changed.</summary>
    public void UseRules(IReadOnlyDictionary<string, System.Text.Json.JsonElement> parts, IReadOnlyDictionary<string, string> saw, bool confirmed, PhoneSummary phone)
    {
        LimiterConfig? before = null, after = null;
        _runtime.UpdateConfig(c =>
        {
            (before, after) = (c, SharedRules.Use(c, parts, saw));
            // The same question as when they are set here, which the phone asks first when it can.
            if (!confirmed && after.PcHours is { On: true } && LockedByHours() is not null)
                throw new ArgumentException($"These account hours would lock every account on {Environment.MachineName}, so nothing was changed. Look at them again first.");
            return after;
        });
        _runtime.UpdateState(s => SharedRules.Carry(s, before!, after!));
        // As when they are set here: new times count from now, also when a parent had ended the old one early.
        if (parts.ContainsKey(SharedRules.Homework)) _runtime.UpdateState(s => s with { HomeworkEndedUntil = null });
        RefitRewards();
        var names = SharedRules.Names(parts.Keys);
        _log.LogInformation("Rules from a phone are used here: {Parts}", names);
        var shared = Phones?.Sharing is not null;
        _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Setting, shared ? "Shared rules" : names, shared ? $"{names} changed from {phone.Name}" : $"Changed from {phone.Name}"));
        Phones?.Tell($"{(shared ? "Shared rules" : "Rules")} changed on {Environment.MachineName}", $"{names}. From {phone.Name}.", phone.Id);
    }

    /// <param name="phone">Null when it was ended at this PC.</param>
    public void NoteSharing(RuleSharing? sharing, PhoneSummary? phone) =>
        NoteSetting("Shared rules", sharing is null ? "Stopped" : $"Started with {ModeLine.List(sharing.With.Select(p => p.Name).ToList())}",
            sharing is null ? $"{Environment.MachineName} no longer shares its rules" : $"{Environment.MachineName} now shares its rules", TrustedClock.Now, phone);

    /// <summary>Runs a command that has already passed its PIN or phone check. <paramref name="phone"/> is null at the PC.</summary>
    private IpcResponse Run(IpcRequest request, DateTimeOffset now, PhoneSummary? phone = null) => request.Command switch
    {
        IpcCommands.StartOverride => StartOverride(request, now, phone),
        IpcCommands.ClearOverrides => ClearOverrides(now, phone),
        IpcCommands.SetPin => SetPin(request, now, phone),
        IpcCommands.SetEnabled => SetEnabled(request, now, phone),
        IpcCommands.SetAppGroup => SetAppGroup(request, now, phone),
        IpcCommands.SetDefaultGroup => SetDefaultGroup(request, now, phone),
        IpcCommands.SetAutoSort => SetAutoSort(request, now, phone),
        IpcCommands.SetStartup => SetStartup(request, now, phone),
        IpcCommands.SetAppRules => SetAppRules(request, now, phone),
        IpcCommands.AppRulesNote => new IpcResponse { Ok = true, AppRulesNote = _runtime.Config.StopsAppsOpening ? _runtime.AppRulesNote : "" },
        IpcCommands.CheckPrograms => IpcResponse.Success(null) with
        {
            ChildSignedIn = SessionLauncher.AllSessions().Any(id => _runtime.IsSessionLimited(id) == true),
            LeftOpen = _runtime.UpdateConfigAndCheckPrograms(c => c, now, check: true), Status = _runtime.BuildStatus(now),
        },
        IpcCommands.CheckLists => CheckLists(now),
        IpcCommands.CheckForUpdates => CheckForUpdates(now), // From a phone. At the PC it needs no PIN, so it never gets here.
        IpcCommands.SelfCheck => new IpcResponse { Ok = true, SelfCheck = _runtime.SelfCheck },
        IpcCommands.CheckSelfNow => CheckSelfNow(),
        IpcCommands.SetBetaUpdates => SetBetaUpdates(request, now),
        IpcCommands.SetClosingNotice => SetClosingNotice(request, now),
        IpcCommands.SetLanguage => SetLanguage(request, now),
        IpcCommands.StartLearning => StartLearning(now, phone),
        IpcCommands.EndLearning => EndLearning(now, phone),
        IpcCommands.KeepLearning => KeepLearning(now, phone),
        IpcCommands.WhatWeFound => new IpcResponse { Ok = true, Found = _runtime.WhatWeFound(now), UninstallAdvice = UninstallAdvice(), Status = _runtime.BuildStatus(now) },
        IpcCommands.AcceptFound => AcceptFound(request, now),
        IpcCommands.SetSendUnknown => SetSendUnknown(request, now),
        IpcCommands.SetSendProgram => SetSendProgram(request, now),
        IpcCommands.MakeFeedback => MakeFeedback(request, now),
        IpcCommands.Uninstalling => Uninstalling(request, now),
        IpcCommands.SetWebsites => SetWebsites(request, now, phone),
        IpcCommands.SetSiteGroup => SetSiteGroup(request, now, phone),
        IpcCommands.RemoveSite => RemoveSite(request, now, phone),
        IpcCommands.LookInGroup => SiteListGroups.FromId(request.Site) is { } inside
            ? IpcResponse.Success(null) with { Contents = SiteListLook.Look(_runtime.Config, _runtime.SiteLists, inside, request.ItemName) }
            : IpcResponse.Fail("That group no longer exists."),
        IpcCommands.SetSiteDefault => SetSiteDefault(request, now, phone),
        IpcCommands.VerifyPin => ParentPanelOpened(now),
        IpcCommands.EndMaintenance => EndMaintenance(now),
        IpcCommands.DeclineRequest => DeclineRequest(request, now, phone),
        IpcCommands.SetParentEmail => SetParentEmail(request, now),
        IpcCommands.SaveGroup => SaveGroup(request, now),
        IpcCommands.DeleteGroup => DeleteGroup(request, now),
        IpcCommands.Activity => new IpcResponse { Ok = true, Activity = SignInTracker.Newest(_runtime.RecentActivity(now - ActivityLog.KeepFor, 5000), 1000, screens: 300) },
        IpcCommands.AlertsSeen => AlertsSeen(request, now),
        IpcCommands.Antivirus => new IpcResponse { Ok = true, Antivirus = _runtime.AntivirusInfo },
        IpcCommands.PcFacts => new IpcResponse { Ok = true, Windows = PcFactsReader.Windows(), AntivirusNames = _runtime.AntivirusNames() },
        IpcCommands.SetAntivirusPassword => SetAntivirusPassword(request, now),
        IpcCommands.AntivirusNewsSeen => AntivirusNewsSeen(request),
        IpcCommands.ChangesSeen => ChangesSeen(request, now),
        IpcCommands.UndoChange => UndoChange(request, now, phone),
        IpcCommands.SiteVisits => new IpcResponse { Ok = true, SiteVisits = _runtime.RecentSiteVisits(now) },
        IpcCommands.SetSiteHistory => SetSiteHistory(request, now),
        IpcCommands.DeleteSiteVisits => DeleteSiteVisits(request, now),
        IpcCommands.SetSearchWords => SetSearchWords(request, now),
        IpcCommands.SetBrowserGamesOff => SetBrowserGamesOff(request, now),
        IpcCommands.SetSafeSearch => SetSafeSearch(request, now),
        IpcCommands.SetNoAiAnswers => SetNoAiAnswers(request, now),
        IpcCommands.SetSendSites => SetSendSites(request, now),
        IpcCommands.SitesSent => new IpcResponse { Ok = true, SentSites = _runtime.SentSites },
        IpcCommands.DismissSite => _runtime.DismissSite(request.Site) ? IpcResponse.Success(_runtime.BuildStatus(now)) : IpcResponse.Fail("That website isn't waiting for an answer any more."),
        IpcCommands.SetOtherBrowsers => SetOtherBrowsers(request, now, phone),
        IpcCommands.RemovePhone => RemovePhone(request, now),
        IpcCommands.StopSharing => Phones?.StopSharing(phone) == true ? IpcResponse.Success(_runtime.BuildStatus(now)) : IpcResponse.Fail("This PC already has rules of its own."),
        IpcCommands.CancelPinReset => CancelPinReset(now, phone),
        IpcCommands.SetWord => SetWord(request, now, phone),
        IpcCommands.ParentAccountInfo when phone is null => new IpcResponse { Ok = true, ParentAccount = ParentAccountInfo(now) },
        IpcCommands.SetParentPassword => SetParentPassword(request, now, phone),
        IpcCommands.CancelParentPassword => CancelParentPassword(now, phone),
        IpcCommands.AllowParentAccount when phone is not null => AllowParentAccount(request, now, phone),
        IpcCommands.RefuseParentAccount => RefuseParentAccount(now, phone),
        IpcCommands.NewAuthenticator when phone is null => NewAuthenticator(),
        IpcCommands.SetAuthenticator when phone is null => SetAuthenticator(request, now),
        IpcCommands.AllowPinReset when phone is not null => AllowPinReset(request, now, phone),
        IpcCommands.MakeReport => new IpcResponse { Ok = true, Report = _report = _runtime.MakeReport(now) },
        IpcCommands.Maintenance => Maintenance(request, now),
        IpcCommands.SetPcHours => SetPcHours(request, now, phone),
        IpcCommands.SetParentLock => SetParentLock(request, now, phone),
        IpcCommands.SetPinAtPc when phone is not null => SetPinAtPc(request, now, phone),
        IpcCommands.SetHomeworkTimes => SetHomeworkTimes(request, now, phone),
        IpcCommands.SetHomeworkItem => SetHomeworkItem(request, now, phone),
        IpcCommands.SetSiteLimit or IpcCommands.RemoveSiteLimit => ChangeSiteLimits(request, now, phone),
        IpcCommands.SetRewards => SetRewards(request, now, phone),
        IpcCommands.AddSpecialDay or IpcCommands.RemoveSpecialDay => ChangeSpecialDays(request, now, phone),
        IpcCommands.SetHomeworkList => SetHomeworkList(request, now, phone),
        IpcCommands.AddHomeworkSource or IpcCommands.RemoveHomeworkSource => ChangeHomeworkSources(request, now, phone),
        IpcCommands.SetHomeworkChild or IpcCommands.RemoveHomeworkChild => ChangeHomeworkChildren(request, now, phone),
        _ => IpcResponse.Fail("Unknown command"),
    };

    /// <summary>The tray checks the PIN this way before it opens the Parent panel, so each one is a panel being opened.</summary>
    private IpcResponse ParentPanelOpened(DateTimeOffset now)
    {
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Parent panel", "Opened with the PIN at this PC"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private DateTimeOffset _lastWrongPinLogged = DateTimeOffset.MinValue;
    private DateTimeOffset? _lockLogged;
    private DateTimeOffset _lastWrongCodeLogged = DateTimeOffset.MinValue;

    private string? CheckPin(string? pin, DateTimeOffset now, bool allowWhenUnset)
    {
        var stored = _runtime.Config.ParentPin;
        if (stored is null && _runtime.SettingsLost)
            return "FocusCollie's settings were lost, so blocking stays on. To set a new PIN, run FocusCollie Setup again.";
        if (stored is null)
            return allowWhenUnset ? null : "No parent PIN has been set yet.";
        if (_runtime.PinOff)
            return "The parent PIN is turned off on this PC. Turn it back on in the FocusCollie app on your phone."; // Not looked at, so guessing is no use.
        if (string.IsNullOrEmpty(pin))
            return "Enter the parent PIN."; // Not a guess, so it doesn't count towards the lockout.
        var (ok, lockedUntil) = _runtime.PinAttempts.Check(() => PinHasher.Verify(pin, stored), now);
        if (ok) return null;
        _log.LogWarning("Wrong parent PIN entered");
        // Every guess is logged, and each new lock, but not hundreds a minute if something keeps trying while it's locked.
        var newLock = lockedUntil is { } l && l != _lockLogged;
        if (lockedUntil is null || newLock || now - _lastWrongPinLogged > TimeSpan.FromMinutes(1))
        {
            _lastWrongPinLogged = now;
            if (newLock) _lockLogged = lockedUntil;
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Alert, "Parent PIN",
            lockedUntil is { } locked ? $"Wrong PIN typed at this PC. Locked until {TimeText(locked)}." : "Wrong PIN typed at this PC"));
        }
        return lockedUntil is { } until ? $"Too many wrong PINs. Try again after {TimeText(until)}." : "Wrong PIN.";
    }

    private readonly AskLimit _askLimit = new();

    private IpcResponse AskForTime(IpcRequest request, DateTimeOffset now)
    {
        var asked = request.Targets();
        if (asked.Count == 0) asked.Add(RuleEngine.UnlistedRuleId);
        asked = Asks.Allowed(asked, _runtime.Config.Rules.Select(r => r.Id).ToHashSet());
        if (asked.Count == 0) return IpcResponse.Fail("Unknown app or website.");
        var minutes = Math.Clamp(request.Minutes == 0 ? 30 : request.Minutes, 5, 240);
        // The same time on each is what keeps them together for the parent.
        var requests = asked.Select(id => new TimeRequest(now, id, _runtime.NameForRule(id), minutes) { OpenUntil = _runtime.OpenUntil(id, now) }).ToList();

        List<TimeRequest> With(IEnumerable<TimeRequest> waiting) => waiting.Where(r => !asked.Contains(r.RuleId)).Concat(requests).ToList();
        if (!Asks.Fit(With(_runtime.State.PendingRequests))) return IpcResponse.Fail("Too many requests are waiting. A parent needs to answer those first.");
        if (!_askLimit.TryAsk(now)) return IpcResponse.Fail("That's a lot of requests. Wait a few minutes, then ask again.");

        _runtime.UpdateState(s => s with { PendingRequests = With(s.PendingRequests) });
        foreach (var r in requests)
        {
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Asked, r.ItemName, $"Asked for {ActivityLog.Duration(minutes)}"));
            _log.LogInformation("Time requested: {Name} for {Minutes} minutes", r.ItemName, minutes);
        }
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse StartOverride(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Kind is not { } kind) return IpcResponse.Fail("Choose what to allow.");
        if (request.Minutes is < 1 or > Override.MaxMinutes) return IpcResponse.Fail("Choose between 1 minute and 24 hours.");
        var unlock = kind == OverrideKind.UnlockItem;
        var ruleIds = unlock ? request.Targets() : new List<string>();
        if (unlock && ruleIds.Count == 0) return IpcResponse.Fail("Choose an app or website.");
        // A yes for one copy of an app is a yes for the app, whichever copy the child starts.
        var asked = ruleIds.Distinct().ToList();
        if (unlock) ruleIds = _runtime.WithSameApp(ruleIds);
        // Each copy goes by the app it belongs to.
        var starts = new Dictionary<string, DateTimeOffset>();
        foreach (var id in asked)
        {
            var open = request.AfterItsTime ? _runtime.OpenUntil(id, now) : _runtime.State.PendingRequests.FirstOrDefault(r => r.RuleId == id)?.OpenUntil;
            if (ClosingNotice.ExtraFrom(now, request.Minutes, open, _runtime.Zone) is var from && from > now)
                foreach (var copy in _runtime.WithSameApp(new() { id })) if (copy == id || !asked.Contains(copy)) starts[copy] = from;
        }
        // Extra time that was earned is the child's to start when they like, so nothing opens yet.
        var rewards = ruleIds.Where(Rewards.IsRequest).ToList();
        if (rewards.Count > 0)
        {
            if (AllowReward(rewards, request.Minutes, now, phone) is { } problem) return IpcResponse.Fail(problem);
            ruleIds = ruleIds.Except(rewards).ToList();
            if (ruleIds.Count == 0)
            {
                if (request.DeclineRuleIds is { Count: > 0 } others) Decline(others.Except(rewards).ToList(), now, phone);
                return IpcResponse.Success(_runtime.BuildStatus(now));
            }
        }

        var entry = new Override { Kind = kind, Until = now.AddMinutes(request.Minutes), Source = phone is null ? "pin" : "phone" };
        var entries = unlock ? ruleIds.Select(id => entry with { RuleId = id, Until = starts.GetValueOrDefault(id, now).AddMinutes(request.Minutes) }) : new[] { entry };
        _runtime.UpdateState(s => s with
        {
            // A new mode replaces any running mode, so "latest wins" is also what the parent sees.
            Overrides = s.Overrides
                .Where(o => unlock ? !(o.Kind == kind && o.RuleId is { } id && ruleIds.Contains(id)) : o.Kind == OverrideKind.UnlockItem)
                .Concat(entries).ToList(),
            PendingRequests = kind == OverrideKind.FreeTime
                ? s.PendingRequests.Where(r => Rewards.IsRequest(r.RuleId)).ToList() // Free time doesn't answer those.
                : s.PendingRequests.Where(r => !ruleIds.Contains(r.RuleId)).ToList(),
        });
        // Allowing time on the account is a parent saying that it can be used.
        if (unlock && ruleIds.Contains(PcHours.RuleId) && _runtime.Config.ParentLock is not null) SetParentLock(new IpcRequest { Enabled = false }, now, phone);
        var names = unlock ? ruleIds.Select(id => _runtime.NameForRule(id)).Distinct() : new[] { kind == OverrideKind.FreeTime ? "Everything" : "Homework mode" };
        foreach (var what in names) _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Allowed, what, $"{ActivityLog.Duration(request.Minutes)}, {(phone is null ? "with the PIN at this PC" : $"from {phone.Name}")}"));
        _log.LogInformation("Override started {From}: {Kind} {Rule} for {Minutes} minutes", phone is null ? "at the PC" : "from a phone", kind, string.Join(", ", ruleIds), request.Minutes);
        if (unlock && request.DeclineRuleIds is { Count: > 0 } not) Decline(not.Except(ruleIds).ToList(), now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ClearOverrides(DateTimeOffset now, PhoneSummary? phone)
    {
        var engine = _runtime.CreateEngine(now);
        // Homework mode at one of its set times stays off until that time is over. Ending free time instead goes back to it.
        var homework = engine.ActiveMode(now)?.Kind == OverrideKind.HomeworkMode ? engine.HomeworkUntil(now) : null;
        if (homework is not null)
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Homework mode", $"Ended early {(phone is null ? "at this PC" : $"from {phone.Name}")}"));
        else if (_runtime.State.Overrides.Any(o => o.Until > now)) NoteFromPhone("Extra time", "Ended", now, phone);
        _runtime.UpdateState(s => s with { Overrides = new List<Override>(), HomeworkEndedUntil = homework ?? s.HomeworkEndedUntil });
        _log.LogInformation("All overrides ended at the PC");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetPin(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        try
        {
            var hash = PinHasher.Create(request.NewPin ?? "");
            _runtime.UpdateConfig(c => c with { ParentPin = hash, PinReset = null });
            lock (_reset) _reset.Forget();
            _runtime.PinApproval.Refuse(now); // One typed at the PC mustn't be allowed over this one later.
            _log.LogInformation("Parent PIN changed");
            NoteSetting("Parent PIN", "Changed", "The parent PIN was changed", now, phone);
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
    }

    private readonly PinReset _reset = new();
    /// <summary>The last code emailed is enough without a second step. Changed with <see cref="_reset"/> locked.</summary>
    private bool _codeIsEnough;
    private static readonly HttpClient ResetHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// Forgot PIN: makes a one-time code and asks focusguard.uk to email it to the parent email. The website sends the
    /// email and keeps nothing; the code's hash stays only in this service's memory. On a PC that has had a phone or uses
    /// an authenticator app, that isn't enough by itself.
    /// </summary>
    private async Task<IpcResponse> RequestPinResetAsync(IpcRequest request, CancellationToken ct)
    {
        var email = _runtime.Config.ParentEmail;
        if (string.IsNullOrEmpty(email))
            return IpcResponse.Fail("No parent email is set, so a code can't be sent. Add one in Settings next time you're in the Parent panel.");
        var enough = true;
        if (WaitingPinReset.Needed(_runtime.Config))
        {
            // Windows' clock can be changed, so the wait starts and ends by the website's. Both need it anyway, for the email.
            if (!await ClockSync.AskServerAsync(ResetHttp, PinResetUrl, ct)) return IpcResponse.Fail("FocusCollie's website couldn't be reached. Check the PC is online and try again.");
            enough = WaitingPinReset.Current(_runtime.Config, TrustedClock.Now)?.IsOver(TrustedClock.Now) == true;
            if (!enough && (request.WithoutPhone || (!PhoneConnected && _runtime.Config.AuthenticatorSecret is null))) return await StartPinResetWaitAsync(email, ct);
        }
        var now = TrustedClock.Now;
        string? code;
        lock (_reset)
        {
            code = _reset.Issue(now, out _);
            if (code is not null) _codeIsEnough = enough;
        }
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
        var second = PhoneConnected ? _runtime.Config.AuthenticatorSecret is null ? "your OK on a phone" : "your OK on a phone or a code from your authenticator app" : "a code from your authenticator app";
        // Worth knowing straight away: if a parent didn't ask for it, someone at the PC is trying to change the PIN.
        _runtime.Alert("pin-reset-code", "Forgot PIN", $"A code to change the PIN was emailed to {ParentEmail.Mask(email)}.{(enough ? "" : $" It isn't enough without {second}.")} If that wasn't you, someone at the PC pressed Forgot PIN.", TimeSpan.Zero);
        return IpcResponse.Success(_runtime.BuildStatus(now)) with { CodeSent = true };
    }

    private bool PhoneConnected => Phones is { Phones.Count: > 0 };

    /// <summary>For a parent who can't use a phone. Asking again changes nothing until the wait is over.</summary>
    private async Task<IpcResponse> StartPinResetWaitAsync(string email, CancellationToken ct)
    {
        var now = TrustedClock.Now;
        if (WaitingPinReset.Current(_runtime.Config, now) is not null) return IpcResponse.Success(_runtime.BuildStatus(now));
        if (!await EmailNoticeAsync(email, "wait", ct)) return IpcResponse.Fail("The email couldn't be sent. Check the PC is online and try again.");
        lock (_reset) _reset.Forget(); // One that needed the phone, or from before one was connected.
        _runtime.UpdateConfig(c => WaitingPinReset.Start(c, now));
        _log.LogInformation("Forgot PIN: the wait has started");
        _runtime.Alert("pin-reset-code", "Forgot PIN", $"Someone at the PC pressed Forgot PIN and said they can't use a phone. They can change the PIN with an emailed code {FromTime(_runtime.Config.PinReset!.ReadyAt)}. If that wasn't you, open FocusCollie and cancel it.", TimeSpan.Zero);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>Emails the parent one of the website's fixed messages.</summary>
    private async Task<bool> EmailNoticeAsync(string email, string about, CancellationToken ct, string? code = null)
    {
        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = email, ["about"] = about, ["code"] = code ?? "" });
            using var reply = await ResetHttp.PostAsync(PinResetUrl, body, ct);
            if (reply.IsSuccessStatusCode) return true;
            _log.LogWarning("Could not email the parent: HTTP {Status}", (int)reply.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { _log.LogWarning(ex, "Could not email the parent"); }
        return false;
    }

    /// <summary>With no phone left to alert, the parent hears by email.</summary>
    public async Task LastPhoneLeftAsync()
    {
        if (_runtime.Config.ParentEmail is { Length: > 0 } email) await EmailUntilSentAsync(email, "phone", () => !PhoneConnected);
    }

    /// <summary>Tries again for a few hours, because nobody at the PC is waiting to see that it failed.</summary>
    private async Task EmailUntilSentAsync(string email, string about, Func<bool> stillTrue)
    {
        foreach (var wait in new[] { 0, 1, 5, 20, 60, 120 })
        {
            await Task.Delay(TimeSpan.FromMinutes(wait));
            if (!stillTrue() || await EmailNoticeAsync(email, about, CancellationToken.None)) return;
        }
    }

#if DEBUG
    public static readonly Uri PinResetUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_CODE") ?? "https://focusguard.uk/api/send-code.php");
#else
    public static readonly Uri PinResetUrl = new("https://focusguard.uk/api/send-code.php");
#endif

    private static string FromTime(DateTimeOffset at) => $"from {at.ToLocalTime().ToString("dddd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";

    private IpcResponse CancelPinReset(DateTimeOffset now, PhoneSummary? phone)
    {
        lock (_reset) _reset.Forget();
        var refused = _runtime.PinApproval.Refuse(now);
        var waiting = WaitingPinReset.Current(_runtime.Config, now) is not null;
        if (waiting) _runtime.UpdateConfig(c => c with { PinReset = null });
        if (waiting || refused)
        {
            NoteSetting("Forgot PIN", "Cancelled", "Forgot PIN was cancelled", now, phone);
        }
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>Tells the phones again halfway through the wait and when it is over, in case the first alert was missed.</summary>
    public void RemindAboutPinReset(DateTimeOffset now)
    {
        if (_runtime.Config.PinReset is not { } waiting) return;
        if (now > waiting.Until) { _runtime.UpdateConfig(c => c.PinReset == waiting ? c with { PinReset = null } : c); return; }
        var due = waiting.Due(now);
        if (due <= waiting.Told) return;
        _runtime.UpdateConfig(c => c.PinReset is { } r ? c with { PinReset = r with { Told = due } } : c);
        _runtime.Alert("pin-reset-code", "Forgot PIN", $"Someone at the PC pressed Forgot PIN and said they can't use a phone. They can change the PIN with an emailed code {(due == 2 ? "now" : FromTime(waiting.ReadyAt))}. If that wasn't you, open FocusCollie and cancel it.", TimeSpan.Zero);
    }

    private IpcResponse ResetPin(IpcRequest request, DateTimeOffset now)
    {
        try { PinHasher.ValidatePin(request.NewPin ?? ""); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); } // check before using up the code
        string? error;
        bool enough;
        lock (_reset)
        {
            // Looked at again, because a phone or authenticator app may have been added since the code was sent.
            enough = _codeIsEnough && (!WaitingPinReset.Needed(_runtime.Config) || WaitingPinReset.Current(_runtime.Config, now)?.IsOver(now) == true);
            var secret = _runtime.Config.AuthenticatorSecret;
            var typed = !enough && secret is not null && !string.IsNullOrWhiteSpace(request.AuthCode);
            // Said before the emailed code is used up.
            if (!enough && !typed && !PhoneConnected)
                return IpcResponse.Fail(secret is null ? "No phone is connected any more, so this code can't be used. Open Forgot PIN again." : "Type the code from your authenticator app as well.");
            error = _reset.Verify(request.Code, now, typed ? () => Authenticator.IsRight(secret, request.AuthCode, now) : null);
            enough |= typed;
        }
        if (error is not null)
        {
            _log.LogWarning("Wrong PIN reset code");
            if (now - _lastWrongCodeLogged > TimeSpan.FromMinutes(1))
            {
                _lastWrongCodeLogged = now;
                _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Alert, "Forgot PIN", "Wrong code typed to change the PIN"));
            }
            return IpcResponse.Fail(error);
        }
        try
        {
            var hash = PinHasher.Create(request.NewPin ?? "");
            if (!enough)
            {
                var id = _runtime.PinApproval.Ask(hash, now);
                _log.LogInformation("The emailed code was right; waiting for a parent to allow the new PIN on a phone");
                _runtime.Alert("pin-reset-ask", "Forgot PIN", "Someone typed the code from your email and wants to change the PC PIN. Open FocusCollie to allow it, or to stop it if it wasn't you.", TimeSpan.Zero);
                Phones?.CheckNow();
                return new IpcResponse { Ok = true, PinAskId = id, Status = _runtime.BuildStatus(now) };
            }
            _runtime.UpdateConfig(c => c with { ParentPin = hash, PinReset = null, PinOffSince = null });
            _runtime.PinApproval.Refuse(now);
            _runtime.PinAttempts.RecordResult(true, now);
            _log.LogInformation("Parent PIN reset with an emailed code");
            NoteSetting("Parent PIN", "Changed with an emailed code", "The parent PIN was changed", now, null);
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
    }

    /// <summary>For a parent who has lost their phone and email: the memorable word is enough by itself.</summary>
    private IpcResponse ResetPinWithWord(IpcRequest request, DateTimeOffset now)
    {
        if (_runtime.Config.MemorableWord is not { } stored) return IpcResponse.Fail("No memorable word has been set on this PC.");
        PinHash hash;
        try { hash = PinHasher.Create(request.NewPin ?? ""); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        if (string.IsNullOrWhiteSpace(request.Word)) return IpcResponse.Fail("Type your memorable word."); // Not a guess.
        var locked = _runtime.WordAttempts.IsLockedOut(now, out _);
        var (ok, until) = _runtime.WordAttempts.Check(() => MemorableWord.IsRight(request.Word, stored), now);
        if (!ok)
        {
            // There can only be a few of these a day, so each one is worth telling a parent about.
            if (!locked) _runtime.Alert("wrong-word", "Forgot PIN", $"Someone at the PC typed a wrong memorable word.{(until is { } at ? $" It can't be used until {TimeText(at)}." : "")}", TimeSpan.Zero);
            return IpcResponse.Fail(until is { } next ? $"Too many wrong tries. Try again after {TimeText(next)}." : "That isn't the memorable word.");
        }
        lock (_reset) _reset.Forget();
        _runtime.PinApproval.Refuse(now);
        _runtime.UpdateConfig(c => c with { ParentPin = hash, PinReset = null, PinOffSince = null });
        _runtime.PinAttempts.RecordResult(true, now);
        _log.LogInformation("Parent PIN reset with the memorable word");
        NoteSetting("Parent PIN", "Changed with the memorable word", "The parent PIN was changed with the memorable word", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>A phone can only remove it: a word is chosen at the PC.</summary>
    private IpcResponse SetWord(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        var remove = phone is not null || string.IsNullOrWhiteSpace(request.Word);
        if (!remove)
        {
            var c = _runtime.Config;
            var names = c.EnforcedUsers.Select(u => u.Split('\\').Last()).Append(Environment.MachineName).Append(c.ParentEmail?.Split('@')[0]);
            if (MemorableWord.Problem(request.Word, names) is { } problem) return IpcResponse.Fail(problem);
        }
        var hash = remove ? null : MemorableWord.Create(request.Word!);
        _runtime.UpdateConfig(c => c with { MemorableWord = hash, WordChangedAt = ParentAccounts.DateOf(c.ParentAccount, now, TrustedClock.Confirmed) });
        _runtime.WordAttempts.RecordResult(true, now); // Wrong tries at the old one don't count against the new one.
        NoteSetting("Memorable word", remove ? "Removed" : "Set", $"The memorable word was {(remove ? "removed" : "changed")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private volatile string? _newSecret;

    private IpcResponse NewAuthenticator()
    {
        var secret = _newSecret = Authenticator.NewSecret();
        return new IpcResponse { Ok = true, Secret = secret, SecretLink = Authenticator.Link(secret, Environment.MachineName) };
    }

    private IpcResponse SetAuthenticator(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled == false)
        {
            _runtime.UpdateConfig(c => c with { AuthenticatorSecret = null });
            NoteSetting("Authenticator app", "Removed", "The authenticator app for Forgot PIN was removed", now, null);
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        if (_newSecret is not { } secret) return IpcResponse.Fail("Close this and start again, so you have a new code to scan.");
        // Only once the app is known to work, or a parent could be left without a way in.
        if (!Authenticator.IsRight(secret, request.AuthCode, now)) return IpcResponse.Fail("That code isn't right. It changes every 30 seconds, so try the one showing now. If it still isn't, check the time on your phone and this PC.");
        _runtime.UpdateConfig(c => c with { AuthenticatorSecret = secret });
        _newSecret = null;
        NoteSetting("Authenticator app", "Set up", "An authenticator app was set up for Forgot PIN", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>The second step of Forgot PIN. The phone app asks for the phone PIN first.</summary>
    private IpcResponse AllowPinReset(IpcRequest request, DateTimeOffset now, PhoneSummary phone)
    {
        if (_runtime.PinApproval.Allow(request.Code, now) is not { } hash)
            return IpcResponse.Fail("That took too long, so the PIN hasn't changed. Press Forgot PIN on the PC again.");
        lock (_reset) _reset.Forget();
        _runtime.UpdateConfig(c => c with { ParentPin = hash, PinReset = null, PinOffSince = null });
        _runtime.PinAttempts.RecordResult(true, now);
        _log.LogInformation("Parent PIN reset with an emailed code, allowed on a phone");
        NoteSetting("Parent PIN", "Changed with an emailed code and allowed", "The parent PIN was changed", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetParentEmail(IpcRequest request, DateTimeOffset now)
    {
        var email = request.Email?.Trim() ?? "";
        if (email.Length > 0 && !ParentEmail.LooksValid(email)) return IpcResponse.Fail("That email address doesn't look right.");
        var old = _runtime.Config.ParentEmail;
        _runtime.UpdateConfig(c => c with { ParentEmail = email.Length > 0 ? email : null });
        if (!string.Equals(old ?? "", email, StringComparison.OrdinalIgnoreCase))
        {
            _runtime.UpdateConfig(c => c with { EmailChangedAt = ParentAccounts.DateOf(c.ParentAccount, now, TrustedClock.Confirmed) });
            lock (_accountCode) _accountCode.Forget();
            lock (_reset) _reset.Forget(); // Sent to the old one.
            // Codes for a forgotten PIN go there, so a parent should hear if it wasn't them.
            var what = email.Length > 0 ? $"to {ParentEmail.Mask(email)}" : null;
            NoteSetting("Parent email", what is null ? "Removed" : $"Changed {what}", what is null ? "The parent email was removed" : $"The parent email was changed {what}", now, null);
            if (old is { Length: > 0 }) _ = Task.Run(() => EmailUntilSentAsync(old, "email", () => true));
        }
        _log.LogInformation("Parent email {Action}", email.Length > 0 ? "set" : "removed");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetEnabled(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } enabled) return IpcResponse.Fail("Say whether to turn blocking on or off.");
        var changed = _runtime.Config.Enabled != enabled;
        var leftOpen = _runtime.UpdateConfigAndCheckPrograms(c => c with { Enabled = enabled }, now);
        _log.LogWarning("Blocking turned {State} {From}", enabled ? "on" : "off", phone is null ? "at the PC" : "from a phone");
        if (changed) NoteSetting("Blocking", enabled ? "Turned on" : "Turned off", $"Blocking was turned {(enabled ? "on" : "off")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now)) with { LeftOpen = leftOpen };
    }

    private IpcResponse StartLearning(DateTimeOffset now, PhoneSummary? phone)
    {
        var again = _runtime.Config.Learning is not null;
        _runtime.UpdateConfig(c => Learning.Start(c, now));
        _runtime.UpdateState(s => s with { LearningToldAt = null, LearningReadyAt = null });
        NoteSetting("Learning mode", again ? "Started again" : "Started", $"FocusCollie is learning about the PC for {Learning.Days} days, so unsorted programs stay open", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse EndLearning(DateTimeOffset now, PhoneSummary? phone)
    {
        if (_runtime.Config.Learning is null) return IpcResponse.Fail("Learning has already ended.");
        // The parent was told that programs nobody could say anything about stay open, so not only the ones that are running.
        var unknown = _runtime.WhatWeFound(now).Where(i => i.StaysOpen).Select(i => i.Path).ToList();
        var leftOpen = _runtime.UpdateConfigAndCheckPrograms(Learning.End, now, unknown: unknown);
        NoteSetting("Learning mode", "Ended, and blocking started,", "Learning ended and blocking started", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now)) with { LeftOpen = leftOpen };
    }

    private IpcResponse KeepLearning(DateTimeOffset now, PhoneSummary? phone)
    {
        if (_runtime.Config.Learning is not { } plan) return IpcResponse.Fail("Learning has already ended.");
        _runtime.UpdateConfig(c => c.Learning is null ? c : c with { Learning = c.Learning with { KeepGoing = true } });
        NoteSetting("Learning mode", "Kept going", $"FocusCollie keeps learning about the PC until {plan.Until.ToLocalTime():dddd d MMMM}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>The file's fingerprint, only for a program that nothing else tells apart, as it reads the whole file.</summary>
    private static string? PrintFor(string path, string? publisher) =>
        Signers.IsDeveloper(publisher) && Signers.Organisation(publisher) is null ? ProgramFiles.Sha256(path) : null;

    private IpcResponse AcceptFound(IpcRequest request, DateTimeOffset now)
    {
        // Only programs seen on this PC, once each.
        var choices = (request.Choices ?? new()).Where(c => c is { Path: not null } && _runtime.FindSeen(c.Path) is not null)
            .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (choices.Count == 0) return IpcResponse.Fail("Choose a program first.");
        // Reads signatures, so not inside the change itself, which holds the lock.
        var publishers = choices.ToDictionary(c => c.Path, c => ProgramFiles.Publisher(c.Path), StringComparer.OrdinalIgnoreCase);
        var prints = choices.ToDictionary(c => c.Path, c => PrintFor(c.Path, publishers[c.Path]), StringComparer.OrdinalIgnoreCase);
        var names = choices.ToDictionary(c => c.Path, c => _runtime.FindSeen(c.Path)?.DisplayName, StringComparer.OrdinalIgnoreCase);
        var list = _runtime.Categories;
        try { _runtime.UpdateConfig(c => ProgramGuide.Accept(c, choices, p => names[p], p => publishers[p], list, p => prints[p])); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        _log.LogInformation("{Count} programs sorted from What we found", choices.Count);
        return new IpcResponse { Ok = true, Found = _runtime.WhatWeFound(now), UninstallAdvice = UninstallAdvice(), Status = _runtime.BuildStatus(now) };
    }

    private IpcResponse SetSendUnknown(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to send the names of unknown programs.");
        var changed = _runtime.Config.SendUnknown != on;
        _runtime.UpdateConfig(c => c with
        {
            SendUnknown = on,
            SendUnknownFrom = !on ? null : request.Confirmed ? now : changed ? now + UnknownPrograms.Grace : c.SendUnknownFrom,
            SendSoon = on && (request.Confirmed || changed || c.SendSoon),
        });
        if (changed) NoteSetting("Sending unknown programs", on ? "Turned on" : "Turned off", $"Sending the names of unknown programs was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetSendProgram(IpcRequest request, DateTimeOffset now)
    {
        if (request.ExePath is not { Length: > 0 } path || request.Enabled is not { } send) return IpcResponse.Fail("Choose a program.");
        if (_runtime.FindSeen(path) is null) return IpcResponse.Fail("That program isn't on the list any more.");
        _runtime.UpdateConfig(c => c with
        {
            SendLeaveOut = send ? c.SendLeaveOut.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList()
                : c.SendLeaveOut.Append(path).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        });
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private static List<GuideEntry> UninstallAdvice() => KnownPrograms.Current.Guide.Where(e => e is { Need: not null, Installed.Count: > 0 }).ToList();

    private IpcResponse Uninstalling(IpcRequest request, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(request.ItemName)) return IpcResponse.Fail("Choose an app.");
        if (request.ExePath is { } file)
        {
            if (!File.Exists(file)) return IpcResponse.Fail("Its uninstaller isn’t there any more.");
            // Removing FocusGuard has its own way, which asks for the PIN.
            if (ProgramFiles.IsAnyOwnSetup(file) || file.StartsWith(ProgramFiles.Folders.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return IpcResponse.Fail("FocusCollie can’t be uninstalled here. Use Windows Settings, under Apps.");
        }
        var name = request.ItemName.Trim();
        var id = _runtime.Uninstalling.Begin(name.Length > 100 ? name[..100] : name, request.ExePath, now, DateTime.UtcNow);
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, name, request.ExePath is { } opened ? $"Uninstaller opened: {Path.GetFileName(opened)}" : "Uninstall started at this PC"));
        _log.LogInformation("A parent is uninstalling {Name} with {File}", name, request.ExePath ?? "Windows");
        return new IpcResponse { Ok = true, UninstallId = id };
    }

    private IpcResponse MoreAboutUninstall(IpcRequest request, DateTimeOffset now)
    {
        if (!_runtime.Uninstalling.Is(request.UninstallId)) return IpcResponse.Fail("That uninstall is over.");
        if (request.Command == IpcCommands.UninstallStarted)
        {
            if (request.ProcessId is { } process && NativeMethods.GetProcessStart(process) is { } started) _runtime.Uninstalling.NoteStarted(process, started, now);
            return IpcResponse.Success();
        }
        var name = _runtime.Uninstalling.Name ?? "";
        if (request.Enabled != true)
        {
            _runtime.Uninstalling.End();
            return IpcResponse.Success();
        }
        _runtime.Uninstalling.Finish();
        _runtime.ForgetGone();
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, name, "Uninstalled at this PC"));
        return IpcResponse.Success();
    }

    private IpcResponse MakeFeedback(IpcRequest request, DateTimeOffset now)
    {
        if (_runtime.WhatWeFound(now).FirstOrDefault(i => i.Path.Equals(request.ExePath, StringComparison.OrdinalIgnoreCase)) is not { } item)
            return IpcResponse.Fail("That program isn't on the list any more.");
        return new IpcResponse { Ok = true, Report = _report = _runtime.HidePeople(ProgramGuide.Feedback(item, LimiterRuntime.AppVersion, PcFactsReader.Windows())) };
    }

    /// <summary>Puts a change that matters in the Activity history and tells the parents' other phones.</summary>
    private void NoteSetting(string setting, string what, string alert, DateTimeOffset now, PhoneSummary? phone)
    {
        var where = phone is null ? "at this PC" : $"from {phone.Name}";
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, setting, $"{what} {where}"));
        Phones?.Tell(alert, phone is null ? $"At {Environment.MachineName}. If that wasn't you, check the PC." : $"From {phone.Name}.", phone?.Id);
    }

    /// <summary>
    /// Smaller changes are only noted when they come from a phone. At the PC a parent can sort dozens of apps in one go,
    /// and the PIN had to be typed there first.
    /// </summary>
    private void NoteFromPhone(string item, string what, DateTimeOffset now, PhoneSummary? phone)
    {
        if (phone is not null) _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, item, $"{what} from {phone.Name}"));
    }

    private string PlaceName(Group group, string? groupId) => group switch
    {
        Group.Always => "Set to Always allowed",
        Group.Blocked => "Set to Blocked",
        _ => _runtime.Config.Groups.FirstOrDefault(g => g.Id == groupId) is { } g ? $"Set to {g.Name} times" : "Set to scheduled times",
    };

    private IpcResponse SetSiteGroup(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        var group = request.Group ?? Group.Blocked;
        var response = ChangeSites(c => SiteRules.Set(c, request.Site, group, request.GroupId), $"{request.Site} set to {group}", now);
        if (response.Ok) NoteFromPhone(SiteListGroups.FromId(request.Site)?.Name ?? SiteNames.Display(request.Site!), PlaceName(group, request.GroupId), now, phone);
        return response;
    }

    private IpcResponse RemoveSite(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        var name = _runtime.NameForRule(request.RuleId);
        var response = ChangeSites(c => SiteRules.Remove(c, request.RuleId), $"{request.RuleId} taken off the list", now);
        if (response.Ok) NoteFromPhone(name, "Taken off the list", now, phone);
        return response;
    }

    private IpcResponse SetAppGroup(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (string.IsNullOrWhiteSpace(request.ExePath) || request.Group is not { } group)
            return IpcResponse.Fail("Choose an app and a group.");
        try
        {
            var displayName = _runtime.FindSeen(request.ExePath)?.DisplayName;
            // Read before the change, which holds the lock. One that is always allowed is tied to the company that signed it.
            var (publisher, list) = (ProgramFiles.Publisher(request.ExePath), _runtime.Categories);
            var print = PrintFor(request.ExePath, publisher);
            _runtime.UpdateConfig(c => ProgramGuide.Accept(c, new[] { new FoundChoice(request.ExePath, group, request.GroupId) }, _ => displayName, _ => publisher, list, _ => print));
        }
        catch (ArgumentException ex)
        {
            return IpcResponse.Fail(ex.Message);
        }
        _log.LogInformation("{Exe} set to {Group} {From}", request.ExePath, group, phone is null ? "at the PC" : "from a phone");
        NoteFromPhone(_runtime.FindSeen(request.ExePath)?.DisplayName is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(request.ExePath), PlaceName(group, request.GroupId), now, phone);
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
        RefitRewards();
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
        RefitRewards();
        _log.LogInformation("App group {Id} removed at the PC", request.GroupId);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetDefaultGroup(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Group is not (Group.Always or Group.Blocked) || request.Group is not { } group)
            return IpcResponse.Fail("Choose allow or block for unsorted apps.");
        var changed = _runtime.Config.DefaultGroup != group;
        var what = group == Group.Always ? "allowed" : "blocked";
        var leftOpen = _runtime.UpdateConfigAndCheckPrograms(c => c with { DefaultGroup = group }, now);
        if (changed) NoteSetting("Unsorted apps", $"Now {what}", $"Unsorted apps are now {what}", now, phone);
        _log.LogWarning("Apps and sites on no list are now {Group}", group == Group.Always ? "allowed" : "blocked");
        return IpcResponse.Success(_runtime.BuildStatus(now)) with { LeftOpen = leftOpen };
    }

    private IpcResponse SetAutoSort(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        var on = request.Enabled ?? true;
        var changed = _runtime.Config.AutoSortApps != on;
        _runtime.UpdateConfig(c => c with { AutoSortApps = on });
        _log.LogInformation("Sorting new apps automatically is {State}", on ? "on" : "off");
        if (on) _runtime.AutoSortKnownApps();
        if (changed && phone is not null) NoteSetting("Sorting new apps", on ? "Turned on" : "Turned off", $"Sorting new apps automatically was turned {(on ? "on" : "off")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetSiteHistory(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to turn the list of websites visited on or off.");
        var changed = _runtime.Config.SiteHistoryOn != on;
        _runtime.UpdateConfig(c => c with { SiteHistoryOn = on, SiteHistoryTold = true });
        if (changed) NoteSetting("Websites visited", on ? "Turned on" : "Turned off", $"The list of websites visited was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse DeleteSiteVisits(IpcRequest request, DateTimeOffset now)
    {
        var what = request.OnlySearches ? "Search words" : "Websites visited";
        if (!_runtime.DeleteSiteVisits(request.OnlySearches))
            return IpcResponse.Fail($"{what} kept so far couldn't be deleted. Turn the switch on and off again to retry.");
        NoteSetting(what, "Deleted", $"{what} kept so far were deleted", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetSearchWords(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to keep the words searched for.");
        var changed = _runtime.Config.SearchWordsOn != on;
        _runtime.UpdateConfig(c => c with { SearchWordsOn = on });
        if (changed) NoteSetting("Search words", on ? "Turned on" : "Turned off", $"Keeping search words was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetBrowserGamesOff(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } off) return IpcResponse.Fail("Say whether to block the browsers' own games.");
        var changed = _runtime.Config.BrowserGamesOff != off;
        _runtime.UpdateConfig(c => c with { BrowserGamesOff = off });
        if (changed) NoteSetting("Browser games", off ? "Blocked" : "Allowed", $"The browsers' own games were {(off ? "blocked" : "allowed")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetSafeSearch(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to turn safe search on or off.");
        var changed = _runtime.Config.SafeSearchOn != on;
        _runtime.UpdateConfig(c => c with { SafeSearchOn = on });
        if (changed) NoteSetting("Safe search", on ? "Turned on" : "Turned off", $"Safe search was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetNoAiAnswers(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to turn Google without AI answers on or off.");
        if (on && NoAiAnswers.Extension is null) return IpcResponse.Fail("Google without AI answers isn't ready yet.");
        var changed = _runtime.Config.NoAiAnswersOn != on;
        _runtime.UpdateConfig(c => c with { NoAiAnswersOn = on });
        if (changed) NoteSetting("Google without AI answers", on ? "Turned on" : "Turned off", $"Google without AI answers was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetSendSites(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to look up unknown websites.");
        var changed = (_runtime.Config.SendSites == true) != on;
        _runtime.UpdateConfig(c => c with { SendSites = on });
        if (!on) _runtime.StopSendingSites();
        if (changed) NoteSetting("Looking up unknown websites", on ? "Turned on" : "Turned off", $"Looking up unknown websites was turned {(on ? "on" : "off")}", now, null);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse AlertsSeen(IpcRequest request, DateTimeOffset now)
    {
        if (request.SeenUpTo is not { } upTo) return IpcResponse.Fail("Say up to when the things to check were seen.");
        _runtime.MarkAlertsSeen(upTo, now);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetAntivirusPassword(IpcRequest request, DateTimeOffset now)
    {
        if (request.Enabled is not { } has || Antivirus.Find(request.ItemId) is not { } product) return IpcResponse.Fail("Say which antivirus.");
        if (_runtime.SetAntivirusPassword(product.Id, has))
            NoteSetting($"{product.Name}’s password", has ? "Noted as set" : "Noted as not set", $"{product.Name} was noted as having {(has ? "a" : "no")} password", now, null);
        return new IpcResponse { Ok = true, Antivirus = _runtime.AntivirusInfo };
    }

    private IpcResponse AntivirusNewsSeen(IpcRequest request)
    {
        if (request.SeenUpTo is not { } upTo) return IpcResponse.Fail("Say up to when it was seen.");
        _runtime.UpdateState(s => s with { AntivirusNews = s.AntivirusNews.Where(n => n.At > upTo).ToList() });
        return new IpcResponse { Ok = true, Antivirus = _runtime.AntivirusInfo };
    }

    private IpcResponse ChangesSeen(IpcRequest request, DateTimeOffset now)
    {
        if (request.SeenUpTo is not { } upTo) return IpcResponse.Fail("Say up to when the changes were seen.");
        _runtime.MarkChangesSeen(upTo, now);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse UndoChange(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (SiteNames.FromId(request.RuleId) is { } site)
        {
            try { return _runtime.SayWrong(site, now) is { } said ? IpcResponse.Success(_runtime.BuildStatus(now)) with { Said = said } : IpcResponse.Fail("That has already been changed. Look for it on the Websites page."); }
            catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); } // The list is full.
        }
        Rule undone = new();
        try { _runtime.UpdateConfig(c => { (c, undone) = OwnChanges.Undo(c, request.RuleId); return c; }); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        var closes = undone.ExeNames.Count == 0 ? _runtime.Config.DefaultGroup != Group.Always : _runtime.GroupOfUnlisted(undone.ExeNames[0]) != Group.Always;
        var result = undone.Replaced is not null ? "It stays open until you sort it" : closes ? "It's unsorted now, so it's blocked" : "It's unsorted now, so it's allowed";
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, undone.Name, $"Sorting undone {(phone is null ? "with the PIN at this PC" : $"from {phone.Name}")}. {result}"));
        _log.LogInformation("Undid the sorting of {Name}", undone.Name);
        return IpcResponse.Success(_runtime.BuildStatus(now)) with { Said = $"{undone.Name}: undone. {result}. You can choose its place on the Apps page." };
    }

    private IpcResponse SetOtherBrowsers(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } blocked) return IpcResponse.Fail("Say whether to block other browsers.");
        var changed = _runtime.Config.BlocksOtherBrowsers != blocked;
        _runtime.UpdateConfig(c => c with { OtherBrowsersBlocked = blocked });
        if (changed) NoteSetting("Other browsers", blocked ? "Blocked" : "No longer blocked", $"Blocking browsers that website rules can't reach was turned {(blocked ? "on" : "off")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetStartup(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether blocked apps can start with the PC.");
        var changed = _runtime.Config.StopStartupApps != on;
        _runtime.UpdateConfig(c => c with { StopStartupApps = on });
        _log.LogInformation("Stopping blocked apps from starting with the PC is {State}", on ? "on" : "off");
        if (changed) _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Stop blocked apps starting with the PC",
            $"Turned {(on ? "on" : "off")} {(phone is null ? "at this PC" : $"from {phone.Name}")}"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetAppRules(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether Windows should refuse blocked apps.");
        var changed = _runtime.Config.StopsAppsOpening != on;
        _runtime.UpdateConfig(c => c with { StopAppsOpening = on });
        if (changed) _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title,
            $"Turned {(on ? "on" : "off")} {(phone is null ? "at this PC" : $"from {phone.Name}")}"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private static readonly string TrayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");

    /// <summary>The message comes from FocusGuard's own tray app, not from another program.</summary>
    private static bool IsTray(NamedPipeServerStream pipe) =>
        NativeMethods.GetPipeClientProcess(pipe.SafePipeHandle) is { } id &&
        string.Equals(NativeMethods.GetProcessPath(id), TrayPath, StringComparison.OrdinalIgnoreCase) && NativeMethods.RunsFrom(id, TrayPath) == OwnFile.Yes;

    /// <summary>Windows waits for the tray, and the tray for this, so the network is still there. Only for a moment: turning off mustn't seem slow.</summary>
    private async Task<IpcResponse> TurningOffAsync(NamedPipeServerStream pipe)
    {
        if (!IsTray(pipe)) return IpcResponse.Fail("Only FocusCollie's own icon by the clock can say that.");
        if (TurningOff is { } say) await Task.WhenAny(say(), Task.Delay(2000));
        return new IpcResponse { Ok = true };
    }

    private IpcResponse TrayAlive(NamedPipeServerStream pipe)
    {
        var fromTray = IsTray(pipe);
        if (fromTray && NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is { } session) _runtime.TrayHeard(session, TrustedClock.Now);
        return new IpcResponse { Ok = fromTray };
    }

    /// <summary>Only sites in a limited user's own session count: nobody else's browsing is looked at or kept.</summary>
    private IpcResponse SitesOpen(NamedPipeServerStream pipe, IpcRequest request)
    {
        if (!IsTray(pipe)) return IpcResponse.Fail("Only FocusCollie's own icon by the clock can say which websites are open.");
        if (NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is not { } session || _runtime.IsSessionLimited(session) != true)
            return new IpcResponse { Ok = true }; // No verdicts tells the tray to stop looking.
        foreach (var (id, name) in (request.Extensions ?? new()).Take(20)) BrowserExtensions.Remember(id, name);
        if (request.FirefoxWindows is { } windows) _runtime.Firefox.Windows(session, windows);
        var tick = Environment.TickCount64;
        var firefox = _runtime.Firefox.In(session, tick);
        var inUse = request.PageInUse ?? (request.FrontProcess is { } front ? _runtime.Firefox.PageInFront(front, tick) : null);
        var verdicts = _runtime.SitesOpen((request.Sites ?? new()).Concat(firefox.Showing), (request.BackgroundSites ?? new()).Concat(firefox.Background), TrustedClock.Now, request.ScreenLocked,
            (request.Searches ?? new()).Concat(firefox.Searches).ToList(), inUse);
        _runtime.Firefox.Decided(session, verdicts, Environment.TickCount64);
        if (request.Unreadable is { Count: > 0 } unreadable) _runtime.CloseUnreadable(unreadable, session, TrustedClock.Now);
        return new IpcResponse { Ok = true, Verdicts = verdicts };
    }

    private static readonly string LinkPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Service.exe");
    /// <summary>The program that asks for Firefox, by process, with the Firefox that started it. Looked at once: every page asks.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Id, DateTime Started), int> _links = new();

    /// <summary>The Firefox that started the program on the other end, or null when that isn't FocusGuard's own, started by Firefox.</summary>
    private int? FirefoxBehind(NamedPipeServerStream pipe)
    {
        if (NativeMethods.GetPipeClientProcess(pipe.SafePipeHandle) is not { } id || NativeMethods.GetProcessStart(id) is not { } started) return null;
        if (_links.TryGetValue((id, started), out var known)) return known;
        if (!string.Equals(NativeMethods.GetProcessPath(id), LinkPath, StringComparison.OrdinalIgnoreCase) || NativeMethods.RunsFrom(id, LinkPath) != OwnFile.Yes) return null;
        if (!NativeMethods.ParentIds().TryGetValue(id, out var parent) || NativeMethods.GetProcessStart(parent) is not { } parentStarted || parentStarted > started) return null;
        if (NativeMethods.GetProcessPath(parent) is not { } path || !FirefoxRules.IsFirefox(Path.GetFileName(path))) return null;
        if (_links.Count > 50) _links.Clear();
        return _links[(id, started)] = parent;
    }

    /// <summary>Firefox's extension asks whether a page may open, or says which are open. As with the tray, only a limited user's session counts.</summary>
    private IpcResponse Firefox(NamedPipeServerStream pipe, IpcRequest request)
    {
        if (FirefoxBehind(pipe) is not { } firefox) return IpcResponse.Fail("Only FocusCollie's own extension in Firefox can ask this.");
        if (NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is not { } session || _runtime.IsSessionLimited(session) != true) return new IpcResponse { Ok = true };
        var pages = (request.Sites ?? new()).Where(SiteNames.IsPage).ToList();
        return new IpcResponse
        {
            Ok = true, FirefoxSearch = _runtime.FirefoxSearch,
            Verdicts = request.Command == IpcCommands.FirefoxTabs
                ? _runtime.Firefox.Report(firefox, session, pages, (request.BackgroundSites ?? new()).Where(SiteNames.IsPage).ToList(), request.Searches ?? new(), Environment.TickCount64, SiteNames.IsPage(request.FirefoxFront) ? request.FirefoxFront : null)
                : pages.Take(1).Select(p => _runtime.FirefoxAllows(p, TrustedClock.Now) is var allowed ? new SiteVerdict(p, allowed, !allowed) : null!).ToList(),
        };
    }

    /// <summary>A parent unlocked the Parent panel: check the PIN, and give that session the same 10-minute stuck-app reprieve (SC8).</summary>
    private IpcResponse VerifyPinFor(NamedPipeServerStream pipe, IpcRequest request)
    {
        var now = TrustedClock.Now;
        if (CheckPin(request.Pin, now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (IsTray(pipe) && NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is { } session)
            _runtime.ReprieveStuck(NativeMethods.GetSessionUserSid(session));
        return ParentPanelOpened(now);
    }

    /// <summary>A parent typed the PIN at the stuck-app cover: this session gets 10 minutes free of that cover (the app stays blocked).</summary>
    private IpcResponse ReprieveStuck(NamedPipeServerStream pipe, IpcRequest request)
    {
        if (!IsTray(pipe)) return IpcResponse.Fail("Only FocusCollie's own icon by the clock can do this.");
        if (CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (NativeMethods.GetPipeClientSession(pipe.SafePipeHandle) is { } session)
            _runtime.ReprieveStuck(NativeMethods.GetSessionUserSid(session));
        return IpcResponse.Success();
    }

    /// <summary>The status, with whether this person's own screen is about to lock.</summary>
    private IpcResponse StatusFor(NamedPipeServerStream pipe, IpcRequest request)
    {
        var session = NativeMethods.GetPipeClientSession(pipe.SafePipeHandle);
        var now = TrustedClock.Now;
        if (request.CoverUp && session is { } id && IsTray(pipe)) _runtime.CoverUp(id);
        var preview = _runtime.PreviewFor(session, now);
        return IpcResponse.Success(_runtime.BuildStatus(now) with { PcTime = _runtime.PcTimeFor(session), CloseNormally = _runtime.CloseNormallyFor(session), PreviewWanted = preview is not null && IsTray(pipe) ? preview : null });
    }

    /// <summary>A question for the parent when the hours would lock every account on the PC, or null.</summary>
    private string? LocksEveryone(PcHours hours)
    {
        if (!hours.On || LockedByHours() is not { } accounts) return null;
        return $"FocusCollie limits every account on this PC ({string.Join(", ", accounts)}), so outside these times they will all lock, " +
            "including yours if you use one of them. You can still get in by typing your PIN after signing in, or from a connected phone. Turn account hours on?";
    }

    private (long At, List<string>? Names)? _lockedByHours;

    /// <summary>Every account on this PC, if turning account hours on would lock all of them. Null if one stays open, or they are on already.</summary>
    /// <param name="cached">Up to a minute old, for what phones are sent.</param>
    public List<string>? LockedByHours(bool cached = false)
    {
        var config = _runtime.Config;
        if (config.PcHours is { On: true } || !OperatingSystem.IsWindows()) return null;
        if (cached && _lockedByHours is { } last && Environment.TickCount64 - last.At < 60_000) return last.Names;
        var accounts = Accounts.People();
        var names = Accounts.Limited(accounts, config).Count() < accounts.Count ? null : accounts.Select(a => a.Name).ToList();
        _lockedByHours = (Environment.TickCount64, names);
        return names;
    }

    private IpcResponse SetPcHours(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.PcHours is not { } hours) return IpcResponse.Fail("Choose when the account can be used.");
        var wasOn = _runtime.Config.PcHours?.On == true;
        if (!request.Confirmed && LocksEveryone(hours) is { } question) return new IpcResponse { Error = "Every account on this PC would lock.", Confirm = question };
        try { _runtime.UpdateConfig(c => PcHours.Save(c, hours)); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        _log.LogInformation("The PC's hours were saved ({State})", hours.On ? "on" : "off");
        if (hours.On || wasOn)
            NoteSetting(PcHours.Name, hours.On ? wasOn ? "Hours changed" : "Hours turned on" : "Hours turned off",
                hours.On ? wasOn ? "The account hours were changed" : "The account hours were turned on" : "The account hours were turned off", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetParentLock(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to lock or unlock it.");
        if (on) EndPause(now);
        var before = _runtime.Config.ParentLock is { } running && running.Holds(now) ? running : null;
        // Locking again without saying until when leaves the end as it is. 0 minutes takes it away.
        var ends = on && request.EndMinutes is not null;
        ParentLock? locked = null;
        try { if (on) locked = (before ?? new ParentLock(now, phone?.Name)) is var l && request.EndMinutes is { } minutes ? l.EndingIn(minutes, now) : l; }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        if (locked == before && locked == _runtime.Config.ParentLock) return IpcResponse.Success(_runtime.BuildStatus(now));
        _runtime.UpdateConfig(c => c with { ParentLock = locked });
        if (before is not null && ends)
        {
            NoteFromPhone("PC lock", locked!.Until is { } end ? $"Ends at {TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local):ddd HH:mm}, chosen" : "End time removed", now, phone);
            return IpcResponse.Success(_runtime.BuildStatus(now));
        }
        _log.LogInformation("The limited accounts were {State} {From}", on ? "locked" : "unlocked", phone is null ? "at the PC" : "from a phone");
        NoteSetting("PC lock", on ? "Locked" : "Unlocked", $"The PC was {(on ? "locked" : "unlocked")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetPinAtPc(IpcRequest request, DateTimeOffset now, PhoneSummary phone)
    {
        if (request.Enabled is not { } works) return IpcResponse.Fail("Say whether the PIN works on the PC.");
        if (!works) EndPause(now);
        if (works == _runtime.Config.PinOffSince is null) return IpcResponse.Success(_runtime.BuildStatus(now));
        _runtime.UpdateConfig(c => c with { PinOffSince = works ? null : now });
        _log.LogWarning("The parent PIN was turned {State} at the PC from a phone", works ? "on" : "off");
        NoteSetting("Parent PIN", works ? "Turned back on" : "Turned off", $"The parent PIN {(works ? "works on the PC again" : "was turned off on the PC")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetHomeworkTimes(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.HomeworkTimes is not { } times) return IpcResponse.Fail("Choose the homework times.");
        var before = _runtime.Config.Homework;
        try { _runtime.UpdateConfig(c => HomeworkTimes.Save(c, times)); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        // New times count from now, also when a parent had ended the old one early.
        _runtime.UpdateState(s => s with { HomeworkEndedUntil = null });
        _log.LogInformation("The homework times were saved ({State})", times.On ? "on" : "off");
        if (times.On || before?.On == true)
        {
            var what = !times.On ? "turned off" : before?.On == true ? "changed" : "turned on";
            NoteSetting("Homework times", char.ToUpperInvariant(what[0]) + what[1..], $"The homework times were {what}", now, phone);
        }
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>Returns what is wrong, or null when the time is now the child's to start.</summary>
    private string? AllowReward(List<string> ids, int minutes, DateTimeOffset now, PhoneSummary? phone)
    {
        TimeRequest? earned = null;
        _runtime.UpdateState(s => // Looked for in here, so two answers at the same moment count once.
        {
            earned = Rewards.Active(_runtime.Config) is null ? null : s.PendingRequests.FirstOrDefault(r => ids.Contains(r.RuleId));
            return earned is null ? s : Rewards.AddReady(s, _runtime.CreateEngine(now), minutes, now) with { PendingRequests = s.PendingRequests.Where(r => !ids.Contains(r.RuleId)).ToList() };
        });
        if (earned is null) return "That extra time isn't waiting for an answer any more.";
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Allowed, earned.ItemName, $"{ActivityLog.Duration(minutes)}, {(phone is null ? "with the PIN at this PC" : $"from {phone.Name}")}"));
        return null;
    }

    /// <summary>After the plan or its app group changes.</summary>
    private void RefitRewards()
    {
        if (_runtime.State.PendingRequests.Any(r => Rewards.IsRequest(r.RuleId))) _runtime.UpdateState(s => Rewards.Refit(_runtime.Config, s));
    }

    private IpcResponse UseReward(DateTimeOffset now)
    {
        AppGroup? started = null;
        var minutes = 0;
        try
        {
            _runtime.UpdateState(s =>
            {
                var (after, group, used) = Rewards.Start(_runtime.Config, s, _runtime.CreateEngine(now), now);
                (started, minutes) = (group, used);
                return after;
            });
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Allowed, Rewards.ActivityName(started!), $"{ActivityLog.Duration(minutes)}, started by your child"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ChangeSiteLimits(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.SiteLimit is not { } limit) return IpcResponse.Fail("Choose a website.");
        var saving = request.Command == IpcCommands.SetSiteLimit;
        SiteLimit? changed = null;
        try
        {
            _runtime.UpdateConfig(c =>
            {
                if (saving)
                {
                    var after = SiteLimits.Save(c, limit, out var saved);
                    changed = saved;
                    return after;
                }
                changed = c.SiteLimits.FirstOrDefault(l => l.Site == limit.Site);
                return SiteLimits.Remove(c, limit.Site);
            });
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        NoteSetting("Website time", saving ? $"Limit set for {changed!.Name}" : $"Limit removed for {changed!.Name}", $"The daily time limit for {changed.Name} was {(saving ? "set" : "removed")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetRewards(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Rewards is not { } plan) return IpcResponse.Fail("Choose the extra time.");
        var was = _runtime.Config.Rewards is { On: true };
        try { _runtime.UpdateConfig(c => Rewards.Save(c, plan)); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        RefitRewards();
        var what = plan.On == was ? "Changed" : plan.On ? "Turned on" : "Turned off";
        NoteSetting("Extra time for revision", what, $"Extra time for revision was {char.ToLowerInvariant(what[0])}{what[1..]}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ChangeSpecialDays(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.SpecialDay is not { } day) return IpcResponse.Fail("Choose the days.");
        var adding = request.Command == IpcCommands.AddSpecialDay;
        SpecialDay? changed = null;
        try
        {
            _runtime.UpdateConfig(c =>
            {
                var after = adding ? SpecialDays.Add(c, day, now, _runtime.RulesZone(c)) : SpecialDays.Remove(c, day.Id);
                changed = adding ? after.SpecialDays.Except(c.SpecialDays).Single() : c.SpecialDays.First(d => d.Id == day.Id);
                return after;
            });
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        NoteSetting("Holidays", adding ? "Added" : "Removed", $"{changed!.Name}, {SpecialDays.Dates(changed)}, was {(adding ? "added to" : "removed from")} the holidays", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetHomeworkList(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether the homework list is on.");
        if (on == (_runtime.Config.HomeworkList is { On: true })) return IpcResponse.Success(_runtime.BuildStatus(now));
        if (!on && !request.Confirmed) return new IpcResponse { Ok = true, Confirm = ChildHomework.TurnOffQuestion };
        _runtime.UpdateHomeworkSettings(c => ChildHomework.SetOn(c, on));
        NoteSetting("Homework list", on ? "Turned on" : "Turned off", $"The homework list was turned {(on ? "on" : "off")}", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ChangeHomeworkSources(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.HomeworkSource is not { } source) return IpcResponse.Fail("Choose a website.");
        var adding = request.Command == IpcCommands.AddHomeworkSource;
        try
        {
            _runtime.UpdateHomeworkSettings(c => adding ? ChildHomework.AddSource(c, HomeworkProviders.Current, source.Id, source.Day, source.Child) : ChildHomework.RemoveSource(c, source.Id, source.Child));
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        var name = HomeworkProviders.Current.Find(source.Id)?.Name ?? "A website";
        if (_runtime.Config.HomeworkList?.Children is { Count: > 1 } children && children.FirstOrDefault(c => c.Id == source.Child) is { } child) name += $" for {child.Name}";
        NoteSetting("Homework list", $"{name} {(adding ? "added" : "removed")}", $"{name} was {(adding ? "added to" : "removed from")} the homework list", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ChangeHomeworkChildren(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        var before = _runtime.Config.HomeworkList?.Children ?? new();
        var known = before.FirstOrDefault(c => c.Id == request.HomeworkChildId);
        var removing = request.Command == IpcCommands.RemoveHomeworkChild;
        if (removing && known is not null && !request.Confirmed) return new IpcResponse { Ok = true, Confirm = ChildHomework.RemoveChildQuestion(known) };
        try
        {
            _runtime.UpdateHomeworkSettings(c => removing ? ChildHomework.RemoveChild(c, request.HomeworkChildId) : ChildHomework.SetChild(c, request.HomeworkChildId, request.ChildName, request.FirstChildName));
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        var name = removing ? known!.Name : _runtime.Config.HomeworkList!.Children.First(c => known is null ? before.All(b => b.Id != c.Id) && c.Id.Length > 0 : c.Id == known.Id).Name;
        NoteSetting("Homework list", removing ? $"{name} removed" : known is null ? $"{name} added" : $"{known.Name} renamed",
            known is not null && !removing ? $"{known.Name} is now {name} on the homework list" : $"{name} was {(removing ? "removed from" : "added to")} the homework list", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse ChangeHomework(IpcRequest request, DateTimeOffset now)
    {
        HomeworkProblem? before = null;
        try
        {
            if (request.HomeworkFound is { } told) before = _runtime.HomeworkProblemOf(told.Stamp);
            _runtime.UpdateHomework((book, config, zone) => request switch
            {
                { Command: IpcCommands.AddHomework, HomeworkTask: { } task } => ChildHomework.Add(book, config, task, now, zone),
                { Command: IpcCommands.TickHomework } => ChildHomework.Tick(book, config, HomeworkProviders.Current, request.ItemId, request.Enabled != false, now, zone),
                { Command: IpcCommands.HomeworkFound, HomeworkFound: { } found } => ChildHomework.Take(book, config, HomeworkProviders.Current, found, now, zone),
                _ => throw new ArgumentException("Nothing to change."),
            });
        }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        // Any program can send this, so only a website's name goes in the log, and only when something changed.
        if (request.HomeworkFound is { Problem: { } problem } failed && problem != before)
            _log.LogInformation("Homework from {Source} couldn't be read: {Problem}, at {At}", failed.Source, problem, failed.StoppedAt is { Length: <= 60 } at && at.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? at : "an unknown page");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetHomeworkItem(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } allow) return IpcResponse.Fail("Say whether it works in homework mode.");
        try { _runtime.SetHomeworkItem(request, allow); }
        catch (ArgumentException ex) { return IpcResponse.Fail(ex.Message); }
        _log.LogInformation("{Item} {State} in homework mode", request.GroupId ?? request.RuleId ?? request.Site ?? request.ExePath, allow ? "allowed" : "not allowed");
        NoteFromPhone(request.ExePath is { } path ? (_runtime.FindSeen(path)?.DisplayName is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(path)) : request.Site is { } site ? SiteListGroups.FromId(site)?.Name ?? SiteNames.Display(site) : "Homework mode", allow ? "Allowed in homework mode" : "Taken out of homework mode", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>The child asks for more time on the PC itself. Asking again within a minute changes nothing.</summary>
    private IpcResponse AskForPcTime(IpcRequest request, DateTimeOffset now)
    {
        if (_runtime.Config.ParentLock is not null) return IpcResponse.Fail("A parent has locked this account. Talk to them.");
        if (_runtime.Config.PcHours is not { On: true }) return IpcResponse.Fail("This account has no set hours.");
        if (_runtime.LatestRequestAt(PcHours.RuleId) is { } last && now - last < TimeSpan.FromMinutes(1)) return IpcResponse.Success(_runtime.BuildStatus(now));
        var minutes = Math.Clamp(request.Minutes == 0 ? 30 : request.Minutes, 5, 240);
        var open = _runtime.OpenUntil(PcHours.RuleId, now);
        _runtime.UpdateState(s => s with
        {
            PendingRequests = s.PendingRequests.Where(r => r.RuleId != PcHours.RuleId).Append(new TimeRequest(now, PcHours.RuleId, PcHours.MoreTime, minutes) { OpenUntil = open }).ToList(),
        });
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Asked, PcHours.MoreTime, $"Asked for {ActivityLog.Duration(minutes)}"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse SetWebsites(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Enabled is not { } on) return IpcResponse.Fail("Say whether to turn website rules on or off.");
        var changed = _runtime.Config.WebsitesOn != on;
        var response = ChangeSites(c => c with { WebsitesOn = on }, $"Website rules turned {(on ? "on" : "off")}", now);
        if (changed && response.Ok) NoteSetting("Website rules", on ? "Turned on" : "Turned off", $"Website rules were turned {(on ? "on" : "off")}", now, phone);
        return response;
    }

    private IpcResponse SetSiteDefault(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        if (request.Group is not (Group.Always or Group.Blocked) || request.Group is not { } group)
            return IpcResponse.Fail("Choose allow or block for unsorted websites.");
        var what = group == Group.Always ? "allowed" : "blocked";
        var changed = _runtime.Config.SiteDefaultGroup != group;
        var response = ChangeSites(c => c with { SiteDefaultGroup = group }, $"Unsorted websites are now {what}", now);
        if (changed && response.Ok) NoteSetting("Unsorted websites", $"Now {what}", $"Unsorted websites are now {what}", now, phone);
        return response;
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
        _log.LogInformation("{What}", what);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse DeclineRequest(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        Decline(request.Targets(), now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private void Decline(List<string> ruleIds, DateTimeOffset now, PhoneSummary? phone)
    {
        var turnedDown = _runtime.State.PendingRequests.Where(r => ruleIds.Contains(r.RuleId)).ToList();
        _runtime.UpdateState(s => s with { PendingRequests = s.PendingRequests.Where(r => !ruleIds.Contains(r.RuleId)).ToList() });
        foreach (var declined in turnedDown)
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Declined, declined.ItemName, $"Asked for {ActivityLog.Duration(declined.Minutes)}{(phone is null ? "" : $", answered from {phone.Name}")}"));
        _log.LogInformation("Request for {Rules} declined", string.Join(", ", ruleIds));
    }

    /// <summary>
    /// A pause would leave the lock without effect, and one started with a guessed PIN would carry on after the PIN is turned
    /// off. An update needs its pause, which it ends itself within a minute or so.
    /// </summary>
    private void EndPause(DateTimeOffset now)
    {
        if (_runtime.InMaintenance(now) && _runtime.UpdatingTo is null) EndMaintenance(now);
    }

    private IpcResponse EndMaintenance(DateTimeOffset now)
    {
        _runtime.UpdateState(s => s with { MaintenanceUntil = null });
        if (OperatingSystem.IsWindows()) _runtime.LockSettings();
        _log.LogInformation("Maintenance mode ended");
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse Maintenance(IpcRequest request, DateTimeOffset now)
    {
        var minutes = Math.Clamp(request.Minutes == 0 ? 30 : request.Minutes, 1, 120);
        _runtime.UpdateState(s => s with { MaintenanceUntil = now.AddMinutes(minutes) });
        try
        {
            ServiceSecurity.Apply(ServiceSecurity.Default, _log); // Lets the uninstaller stop and delete the services.
            // Lets Setup (any version) replace or remove the program folder. It is locked again when maintenance ends.
            if (OperatingSystem.IsWindows()) ProgramFolderGuard.Unlock(_log);
            if (OperatingSystem.IsWindows()) _runtime.UnlockSettings();
            if (OperatingSystem.IsWindows()) RecoveryCopy.ForgetMade(_runtime.DataDirectory);
        }
        catch (Exception ex)
        {
            // Whoever asked won't go on, so blocking mustn't stay paused.
            _log.LogError(ex, "Could not get ready for maintenance");
            EndMaintenance(now);
            return IpcResponse.Fail("FocusCollie couldn't pause. Restart the PC and try again.");
        }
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
