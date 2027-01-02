using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Tray;

/// <summary>
/// The taskbar icon. Shows the current mode, pops up a message when something is closed, lets the child
/// ask for time, and opens the parent panel (PIN protected).
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private string? _updatingShown;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem = new("Connecting…") { Enabled = false };
    private readonly ToolStripMenuItem _askItem = new("Ask for more time"), _parentItem = new("Parent…");
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 3000 };
    private StatusInfo? _status;
    private DateTimeOffset _lastSeenBlock = DateTimeOffset.Now;
    private readonly BrowserWatcher _browsers = new();
    private ParentForm? _parentForm;
    private BlockedDialog? _blockedDialog;
    private readonly TimeLeftWindow _timeLeft = new();
    /// <summary>The child is told openly that the websites are listed.</summary>
    private readonly ToolStripMenuItem _historyItem = new("Your parent can see which websites you visit") { Enabled = false, Visible = false };

    public TrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_askItem);
        menu.Items.Add(_historyItem);
        menu.Items.Add(_parentItem);
        _parentItem.Click += async (_, _) => await OpenParentAsync();
        menu.Opening += (_, _) => FillAskMenu(_askItem.DropDownItems);
        MenuRenderer.Apply(menu);
        menu.ShowImageMargin = false;

        _icon = new NotifyIcon
        {
            Icon = Theme.AppIcon,
            Text = "FocusCollie",
            ContextMenuStrip = menu,
            Visible = true,
        };
        // A double-click starts with a click, so both open the same window.
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowDay(); };

        _homework.Finished += status => _day?.Redraw(_status = status ?? _status);
        ShowIfUpdated();
        _poll.Tick += async (_, _) => await RefreshAsync();
        _poll.Start();
        SystemEvents.SessionEnding += SayTurningOff;
        _ = RefreshAsync();
    }

    /// <summary>
    /// Windows is closing this account to restart or turn off. The service hears of that later, often when the network is
    /// already going, so it is told now and Windows waits for the answer.
    /// </summary>
    private static void SayTurningOff(object? sender, SessionEndingEventArgs e)
    {
        if (e.Reason != SessionEndReasons.SystemShutdown) return;
        try { Task.Run(() => PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.TurningOff })).Wait(TimeSpan.FromSeconds(2.5)); }
        catch (AggregateException) { } // The service says goodbye by itself as well.
    }

    /// <summary>After an update, says so once, so it's clear FocusGuard came back (as just an icon by the clock).</summary>
    private void ShowIfUpdated()
    {
        try
        {
            var version = typeof(TrayContext).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard");
            var file = Path.Combine(dir, "last-version.txt");
            var last = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
            if (last == version) return;
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, version);
            if (last.Length > 0)
                _icon.Say(6000, "FocusCollie", $"Updated to version {version}. FocusCollie is running; it lives here by the clock.");
        }
        catch
        {
            // Only a courtesy message.
        }
    }

    private static readonly string LearningToldFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard", "learning-told.txt");
    private string? _learningTold;

    /// <summary>Says once, each time the service does, that learning has finished. Remembered, so signing in again doesn't repeat it.</summary>
    private void TellAboutLearning(LearningInfo? learning)
    {
        if (learning is not { Finished: true, ToldAt: { } at }) return;
        var stamp = at.ToUnixTimeSeconds().ToString();
        try
        {
            _learningTold ??= File.Exists(LearningToldFile) ? File.ReadAllText(LearningToldFile).Trim() : "";
            if (_learningTold == stamp) return;
            _learningTold = stamp;
            Directory.CreateDirectory(Path.GetDirectoryName(LearningToldFile)!);
            File.WriteAllText(LearningToldFile, stamp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _learningTold = stamp; // Then it may be said again after signing in.
        }
        _icon.Say(10000, learning.Early ? Learning.ReadyTitle : "FocusCollie", Learning.Text(learning) + " Click the FocusCollie shield by the clock and then Parent sign-in to look.");
    }

    private DateTime _openParentHandled = DateTime.UtcNow.AddMinutes(-2), _exampleHandled = DateTime.UtcNow.AddMinutes(-2);
    private static readonly string TrayNotes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard", "tray");
    private static readonly string OpenParentFlag = Path.Combine(TrayNotes, "open-parent.flag");
    // For this session only: the child may be signed in as well.
    private static readonly string ExampleFlag = Path.Combine(TrayNotes, $"show-example-{System.Diagnostics.Process.GetCurrentProcess().SessionId}.flag");
    private BlockedDialog? _example;

    /// <summary>True once for each note newer than the last one seen.</summary>
    private static bool IsNew(string flag, ref DateTime handled)
    {
        try
        {
            if (!File.Exists(flag)) return false;
            var written = File.GetLastWriteTimeUtc(flag);
            if (written <= handled) return false;
            handled = written;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// "See it work" in Setup. Anyone can leave this note, so it only ever shows an example, with nothing in it from the
    /// note itself, and the example can't ask for or allow anything.
    /// </summary>
    private void ShowExampleIfSetupAsked()
    {
        if (!IsNew(ExampleFlag, ref _exampleHandled)) return;
        if (_example is not { IsDisposed: false }) (_example = BlockedDialog.Example(_status)).Show();
        QuietTop.Raise(_example);
    }

    /// <summary>Setup leaves a note when it finishes, so the Parent panel opens straight away to sort the apps.</summary>
    private async Task OpenParentIfSetupAskedAsync()
    {
        if (IsNew(OpenParentFlag, ref _openParentHandled)) await OpenParentAsync();
    }

    private static readonly System.Globalization.CultureInfo Windows = System.Globalization.CultureInfo.CurrentUICulture;

    /// <summary>A parent can choose another language than the one Windows is in. What is open is opened again in it.</summary>
    private void FollowLanguage(StatusInfo status)
    {
        if (!Words.Use(Words.Choose(status.Language, Windows))) return;
        _askItem.Text = "Ask for more time";
        _parentItem.Text = "Parent…";
        if (DayToPutAway() is { Visible: true } day)
        {
            day.Close();
            ShowDay();
        }
        // One that is locked, or has times that aren't saved, stays as it is until it is closed.
        if (_parentForm is { IsDisposed: false, IsLocked: false, HasUnsaved: false } parent)
        {
            var (pin, page, bounds, state) = (parent.OpenedWith, parent.Page, parent.Bounds, parent.WindowState);
            parent.Close();
            ShowParent(pin);
            if (_parentForm is null) return;
            _parentForm.OpenPage(page);
            if (state == FormWindowState.Maximized) _parentForm.WindowState = state;
            else _parentForm.Bounds = bounds;
        }
    }

    private async Task RefreshAsync()
    {
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.Status, CoverUp = _pcCover is { IsDisposed: false, Visible: true } });
        if (!response.Ok || response.Status is null)
        {
            _statusItem.Text = response.Error ?? "FocusCollie is not responding";
            _icon.Text = Truncate(Words.Tr("FocusCollie: not running"), 63);
            _day?.ShowStatus(null);
            _timeLeft.Set(new(), null); // Nothing closes while it isn't running.
            return;
        }

        // The covered screen says for itself that the account can be used.
        if (_pcCover is not { IsDisposed: false }) foreach (var answer in AskAnswer.Between(_status, response.Status, DateTimeOffset.Now)) _answers.Enqueue(answer);
        if (_answers.TryDequeue(out var told)) Toast.Pop(told.Title, told.Text); // One at a time, as they show in the same place.
        _status = response.Status;
        FollowLanguage(_status);
        PinPromptDialog.PinOff = _status.PinOff;
        _day?.ShowStatus(_status);
        ShowHomework(_status.HomeworkToDo);
        _pictures.Take(_status.PreviewWanted);
        _historyItem.Visible = _status.SiteHistoryOn;
        _historyItem.Text = _status.SearchWordsOn ? "Your parent can see which websites you visit and what you search for" : "Your parent can see which websites you visit";
        var text = Format.Status(_status);
        _statusItem.Text = text;
        _icon.Text = Truncate("FocusCollie: " + Words.Tr(text), 63);

        var fresh = _status.RecentBlocks.Where(b => !b.Quiet && b.At > _lastSeenBlock).OrderBy(b => b.At).ToList();
        if (fresh.Count > 0)
        {
            _lastSeenBlock = fresh[^1].At;
            if (fresh.LastOrDefault(b => b.RuleId is null) is { } setup)
                _icon.Say(5000, "FocusCollie", Format.Block(setup)); // blocking is off
        }
        TellAboutLearning(_status.Learning);
        _stuckClose.Ask(_status.CloseNormally);
        ShowPcTime(_status.PcTime);
        _timeLeft.Set(_status.ClosingSoon, _status.PcTime is { SignedInOutside: false } pc ? pc.SecondsLeft : null);
        ShowNotices(fresh.Where(b => b.RuleId is not null).Select(NoticeItem.From).ToList(), _status.ClosingSoon);
        if (_status.UpdatingTo is { } version && _updatingShown != version)
        {
            _updatingShown = version;
            _icon.Say(6000, "FocusCollie is updating",
                $"Installing version {version}. FocusCollie will close and open again in about a minute.");
        }
        _parentForm?.ShowStatus(_status);
        ShowExampleIfSetupAsked();
        await OpenParentIfSetupAskedAsync();
    }

    /// <summary>What a parent allowed from their phone and the child hasn't been told yet.</summary>
    private readonly Queue<AskAnswer> _answers = new();

    private readonly HomeworkReader _homework = new();
    private readonly SitePicture _pictures = new();
    private HomeworkSignIn? _homeworkSignIn;

    private void ShowHomework(HomeworkCard? card)
    {
        // A parent turned the list or this website off, so its page closes too.
        if (_homeworkSignIn is { IsDisposed: false } open && card?.Read.Any(s => s.Stamp == open.Stamp && !s.ParentNeeded) != true) open.Close();
        _homework.Update(card, _day is { IsDisposed: false, Visible: true }, _homeworkSignIn is { IsDisposed: false } signing ? signing.Stamp : null);
    }

    private void SignInToHomework(HomeworkSourceInfo source)
    {
        if (_homeworkSignIn is { IsDisposed: false } open)
        {
            if (open.Stamp == source.Stamp)
            {
                open.BringToForeground();
                return;
            }
            open.Close(); // It was for another website, or another child.
        }
        var window = _homeworkSignIn = new HomeworkSignIn(source, _status?.HomeworkToDo?.Children.FirstOrDefault(c => c.Id == source.Child)?.Name);
        window.FormClosed += (_, _) =>
        {
            if (_homeworkSignIn == window) _homeworkSignIn = null;
            if (window.SignedIn) ReadHomeworkAgain(source, signedIn: true);
        };
        window.Show();
    }

    /// <summary>Reads a website now, and says so on the child's page.</summary>
    private void ReadHomeworkAgain(HomeworkSourceInfo source, bool signedIn)
    {
        _homework.Again(source.Stamp, signedIn);
        _day?.Redraw(_status);
        _homework.Update(_status?.HomeworkToDo, looking: true, signingIn: null);
    }

    /// <returns>What went wrong, or null.</returns>
    private async Task<string?> SendHomeworkAsync(IpcRequest request)
    {
        var response = await PipeClient.SendAsync(request);
        if (response is { Ok: true, Status: { } status }) _day?.ShowStatus(_status = status);
        return response.Ok ? null : response.Error ?? "That didn’t work. Try again.";
    }

    /// <summary>The child starts the extra time they earned. It needs no PIN: a parent has said yes to it, or chose that it needs none.</summary>
    private async Task StartRewardAsync()
    {
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.UseReward });
        if (!response.Ok) Toast.Pop("That can’t start now", response.Error ?? "Try again in a minute.");
        await RefreshAsync();
    }

    /// <summary>Opens a page in the person's own browser, where the usual website rules apply.</summary>
    internal static void OpenInBrowser(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { } // No browser to open it with.
    }

    private DayWindow? _day;

    /// <summary>The child's day, which needs no PIN. A parent signs in from it.</summary>
    private void ShowDay()
    {
        if (_day is { IsDisposed: false } open)
        {
            if (!open.Visible) open.Show(); // It was put away for the parent PIN box.
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.BringToForeground();
            return;
        }
        var day = _day = new DayWindow(OpenParentAsync, AskFromDay, StartRewardAsync,
            new HomeworkActions(SendHomeworkAsync, SignInToHomework, source => ReadHomeworkAgain(source, signedIn: false), _homework.Step, source => OpenInBrowser(source.Provider.Start)));
        day.FormClosed += (_, _) => { if (_day == day) _day = null; };
        day.ShowStatus(_status);
        day.Show();
    }

    /// <summary>The child's day, unless a box of its own is open over it: that box would be left behind, or lose what was typed.</summary>
    private DayWindow? DayToPutAway() => _day is { IsDisposed: false } day && !day.OwnedForms.Any(f => f.Visible) ? day : null;

    /// <summary>Puts the child's day back after a parent cancelled signing in.</summary>
    private static void BringBack(DayWindow? day)
    {
        if (day is not { IsDisposed: false, Visible: false }) return;
        day.Show();
        if (day.WindowState != FormWindowState.Minimized) day.BringToForeground();
    }

    private ContextMenuStrip? _dayAsk;

    private void AskFromDay(Control button)
    {
        _dayAsk?.Dispose();
        _dayAsk = new ContextMenuStrip { ShowImageMargin = false };
        FillAskMenu(_dayAsk.Items);
        MenuRenderer.Apply(_dayAsk);
        _dayAsk.Show(button, new Point(0, button.Height));
    }

    private void FillAskMenu(ToolStripItemCollection items)
    {
        items.Clear();
        var rules = _status?.Rules.Where(r => !_status.NeverCloses(r)).ToList() ?? new();
        var websites = new ToolStripMenuItem("Websites");
        // One line per app: a parent's yes for it opens every copy of it.
        var copies = SameApp.Lines(rules.Where(r => r.Kind == RuleKind.App)).SelectMany(l => l.Ids.Skip(1)).ToHashSet();
        foreach (var rule in rules.Where(r => !copies.Contains(r.Id)))
        {
            if (rule.Kind == RuleKind.Site && _status is { WebsitesOn: false }) continue; // Nothing to ask for.
            var item = new ToolStripMenuItem(rule.Name);
            foreach (var minutes in new[] { 15, 30, 60 })
                item.DropDownItems.Add(new ToolStripMenuItem($"{minutes} minutes", null, async (_, _) => await AskAsync(rule.Id, rule.Name, minutes)));
            (rule.Kind == RuleKind.Site ? websites.DropDownItems : items).Add(item);
        }
        // One that is always allowed can still run out of time for today.
        foreach (var limit in _status?.OnlyLimited() ?? Array.Empty<SiteLimitToday>())
        {
            var item = new ToolStripMenuItem(limit.Name);
            foreach (var minutes in new[] { 15, 30, 60 })
                item.DropDownItems.Add(new ToolStripMenuItem($"{minutes} minutes", null, async (_, _) => await AskAsync(limit.RuleId, limit.Name, minutes)));
            websites.DropDownItems.Add(item);
        }
        if (websites.DropDownItems.Count > 0) items.Add(websites);
        var other = new ToolStripMenuItem("Something else");
        foreach (var minutes in new[] { 15, 30, 60 })
            other.DropDownItems.Add(new ToolStripMenuItem($"{minutes} minutes", null, async (_, _) => await AskAsync(RuleEngine.UnlistedRuleId, "Something else", minutes)));
        items.Add(other);
        if (_status is { Enabled: true, PcHours.On: true })
        {
            var pc = new ToolStripMenuItem(PcHours.MoreTime);
            foreach (var minutes in new[] { 30, 60, 120 })
                pc.DropDownItems.Add(new ToolStripMenuItem($"{minutes} minutes", null, async (_, _) => await AskAsync(PcHours.RuleId, "time on the account", minutes)));
            items.Add(pc);
        }
    }

    private readonly CloseWarnings _warnings = new();

    /// <summary>
    /// Shows everything new in one pop-up: apps just closed, apps outside their time with a countdown until they close,
    /// and warnings before a running app's time ends: as early as the parent chose, with 5 minutes left and in the last minute.
    /// </summary>
    private void ShowNotices(List<NoticeItem> items, List<ClosingSoon> closing)
    {
        var now = DateTimeOffset.Now;
        var due = _warnings.Due(closing, now); // The countdowns first: while one is showing, the warnings wait.
        items.AddRange(due.Select(NoticeItem.From));

        if (items.Count > 0)
        {
            var dialog = _blockedDialog;
            if (dialog is null || dialog.IsDisposed)
            {
                dialog = _blockedDialog = new BlockedDialog();
                dialog.FormClosed += (_, _) => _blockedDialog = null;
            }
            var waiting = dialog.Add(items).Select(i => i.RuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in due.Where(c => !waiting.Contains(c.RuleId))) _warnings.Told(c, now);
            if (waiting.Count < items.Count)
            {
                dialog.Show();
                QuietTop.Raise(dialog); // It may have been open already, behind something.
            }
        }
        if (_blockedDialog is { IsDisposed: false } open) open.Update(closing, now, _status?.ActiveOverrides.Select(o => o.RuleId).OfType<string>().ToList());
    }

    private PcCover? _pcCover;
    private PcLocksSoonDialog? _pcSoon;
    private int _pcStage;
    private PcTimeLeft? _pcAbout;
    private readonly StuckClose _stuckClose = new();

    /// <summary>Warns 10 minutes and again 1 minute before the account locks, or covers the screen after signing in outside its hours.</summary>
    private void ShowPcTime(PcTimeLeft? time)
    {
        if (time is not { Covered: true } || _pcCover?.IsAbout(time) == false)
        {
            _pcCover?.Finish();
            _pcCover = null;
        }
        if (time is null or { Covered: true })
        {
            _pcSoon?.Close();
            _pcSoon = null;
            _pcStage = 0;
            _pcAbout = null;
        }
        if (time is null) return;
        if (time.Covered)
        {
            if (_pcCover is { IsDisposed: false }) _pcCover.Update(time, _status?.HomeworkToDo);
            else (_pcCover = new PcCover(time, _status?.HomeworkToDo, onCloseApp: CloseStuckApp, onSignOut: SignOutStuck)).Show();
            return;
        }
        // The warning changed what it's about (an app stuck while the hours were warning, the app closed, or one stuck app
        // then another): start the stage again so a fresh warning with the right words and PIN action is made, even if the
        // child has already closed the earlier one (SD2/SE1). Compare with the last subject shown, not just an open window.
        if (_pcAbout is { } last && !PcLocksSoonDialog.SameSubject(last, time))
        {
            _pcSoon?.Close();
            _pcSoon = null;
            _pcStage = 0;
        }
        _pcAbout = time;
        if (_pcSoon is { IsDisposed: false }) _pcSoon.SetLeft(time.SecondsLeft);
        var stage = time.SecondsLeft <= 75 ? 1 : 10;
        if (stage == _pcStage) return;
        _pcStage = stage;
        if (_pcSoon is { IsDisposed: false } showing) // From last time, with the time left kept up to date.
        {
            QuietTop.Raise(showing);
            return;
        }
        (_pcSoon = new PcLocksSoonDialog(time)).Show();
    }

    /// <summary>"Close the app" on the stuck cover: ask that blocked app's windows to close the normal way.</summary>
    private void CloseStuckApp() => _stuckClose.Force(_status?.CloseNormally);

    /// <summary>"Sign out" on the stuck cover: confirm (unsaved work is lost), then log the session off.</summary>
    private void SignOutStuck()
    {
        const string text = "Sign out now? Anything you haven't saved in the open app will be lost.";
        var answer = _pcCover is { IsDisposed: false } cover
            ? MessageBox.Show(cover, text, "FocusCollie", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning)
            : MessageBox.Show(text, "FocusCollie", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.OK) StuckClose.SignOut();
    }

    private async Task AskAsync(string ruleId, string name, int minutes)
    {
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleId = ruleId, Minutes = minutes });
        _icon.Say(4000, "FocusCollie",
            response.Ok ? $"Asked for {minutes} minutes of {name}. A parent can approve it." : response.Error ?? "Request failed",
            response.Ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private bool _unlocking;

    /// <summary>Asks for the PIN, then opens the Parent panel. The child's day goes away meanwhile, and only comes back if the parent cancels.</summary>
    private async Task OpenParentAsync()
    {
        if (_parentForm is { IsDisposed: false, IsLocked: false })
        {
            DayToPutAway()?.Close();
            _parentForm.Activate();
            return;
        }
        if (_unlocking) return;
        _unlocking = true;
        var day = DayToPutAway();
        day?.Hide();
        try
        {
            var pin = await UnlockAsync();
            if (pin is null) return;
            DayToPutAway()?.Close(); // Also one opened while the PIN box was up.
            // A panel that locked itself comes back as it was left, so changes not yet saved aren't lost.
            if (_parentForm is { IsDisposed: false, IsLocked: true } locked) locked.Unlock(pin);
            else ShowParent(pin);
        }
        finally
        {
            _unlocking = false;
            BringBack(day);
        }
    }

    /// <summary>Asks for the PIN (or for a new one if none is set) and has the service check it. Null if cancelled.</summary>
    private async Task<string?> UnlockAsync()
    {
        if (_status is { PinSet: false })
        {
            using var create = new NewPinDialog();
            if (create.ShowDialog() != DialogResult.OK) return null;
            var set = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SetPin, NewPin = create.NewPin });
            if (!set.Ok) { MessageBox.Show(set.Error, "FocusCollie"); return null; }
            return create.NewPin;
        }

        string? error = null;
        while (true)
        {
            using var prompt = new PinPromptDialog(null, error);
            if (prompt.ShowDialog() != DialogResult.OK) return null;
            var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.VerifyPin, Pin = prompt.Pin });
            if (response.Ok) return prompt.Pin;
            error = response.Error;
        }
    }

    private void ShowParent(string pin)
    {
        _parentForm = new ParentForm(pin);
        _parentForm.FormClosed += (_, _) => _parentForm = null;
        _parentForm.Locked += (_, why) => _icon.Say(6000, "Parent panel locked",
            _status is { PinOff: true } ? why : $"{why} Click the FocusCollie shield by the clock, then Parent sign-in, and type the PIN to carry on where you left off.");
        _parentForm.LanguageChosen += (_, status) => FollowLanguage(_status = status);
        _parentForm.ChildPageWanted += (child, status) =>
        {
            // The next status comes in a few seconds, and until then this one may not know a child who was just added.
            if (status is not null) _status = status;
            ShowDay();
            _day?.ShowStatus(_status);
            _day?.Choose(child);
        };
        if (_status is not null) _parentForm.ShowStatus(_status);
        _parentForm.Show();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= SayTurningOff;
            _poll.Dispose();
            _browsers.Dispose();
            _homework.Dispose();
            _pictures.Dispose();
            _homeworkSignIn?.Dispose();
            _day?.Dispose();
            _dayAsk?.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
