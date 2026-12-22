using FocusGuard.Core;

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
    private readonly ToolStripMenuItem _askItem = new("Ask for more time");
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 3000 };
    private StatusInfo? _status;
    private DateTimeOffset _lastSeenBlock = DateTimeOffset.Now;
    private readonly BrowserWatcher _browsers = new();
    private ParentForm? _parentForm;
    private BlockedDialog? _blockedDialog;

    public TrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_askItem);
        menu.Items.Add("Parent…", null, async (_, _) => await OpenParentAsync());
        menu.Opening += (_, _) => BuildAskMenu();
        MenuRenderer.Apply(menu);
        menu.ShowImageMargin = false;

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "FocusGuard",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += async (_, _) => await OpenParentAsync();

        ShowIfUpdated();
        _poll.Tick += async (_, _) => await RefreshAsync();
        _poll.Start();
        _ = RefreshAsync();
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
                _icon.ShowBalloonTip(6000, "FocusGuard", $"Updated to version {version}. FocusGuard is running; it lives here by the clock.", ToolTipIcon.Info);
        }
        catch
        {
            // Only a courtesy message.
        }
    }

    private DateTime _openParentHandled = DateTime.UtcNow.AddMinutes(-2);
    private static readonly string OpenParentFlag = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard", "tray", "open-parent.flag");

    /// <summary>Setup leaves a note when it finishes, so the Parent panel opens straight away to sort the apps.</summary>
    private async Task OpenParentIfSetupAskedAsync()
    {
        try
        {
            if (!File.Exists(OpenParentFlag)) return;
            var written = File.GetLastWriteTimeUtc(OpenParentFlag);
            if (written <= _openParentHandled) return;
            _openParentHandled = written;
        }
        catch
        {
            return;
        }
        await OpenParentAsync();
    }

    private async Task RefreshAsync()
    {
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.Status, CoverUp = _pcCover is { IsDisposed: false, Visible: true } });
        if (!response.Ok || response.Status is null)
        {
            _statusItem.Text = response.Error ?? "FocusGuard is not responding";
            _icon.Text = "FocusGuard: not running";
            return;
        }

        _status = response.Status;
        var text = Format.Status(_status);
        _statusItem.Text = text;
        _icon.Text = Truncate("FocusGuard: " + text, 63);

        var fresh = _status.RecentBlocks.Where(b => b.At > _lastSeenBlock).OrderBy(b => b.At).ToList();
        if (fresh.Count > 0)
        {
            var latest = fresh[^1];
            _lastSeenBlock = latest.At;
            if (latest.RuleId is null)
                _icon.ShowBalloonTip(5000, "FocusGuard", Format.Block(latest), ToolTipIcon.Info); // setup-mode notice
            else
                ShowNotice(AppNotice.Closed(latest));
        }
        WarnClosingSoon(_status.ClosingSoon);
        ShowPcTime(_status.PcTime);
        if (_status.UpdatingTo is { } version && _updatingShown != version)
        {
            _updatingShown = version;
            _icon.ShowBalloonTip(6000, "FocusGuard is updating",
                $"Installing version {version}. FocusGuard will close and open again in about a minute.", ToolTipIcon.Info);
        }
        _parentForm?.ShowStatus(_status);
        await OpenParentIfSetupAskedAsync();
    }

    private void BuildAskMenu()
    {
        _askItem.DropDownItems.Clear();
        var rules = _status?.Rules.Where(r => r.Group != Group.Always).ToList() ?? new();
        var websites = new ToolStripMenuItem("Websites");
        foreach (var rule in rules)
        {
            if (rule.Kind == RuleKind.Site && _status is { WebsitesOn: false }) continue; // Nothing to ask for.
            var item = new ToolStripMenuItem(rule.Name);
            foreach (var minutes in new[] { 15, 30, 60 })
                item.DropDownItems.Add($"{minutes} minutes", null, async (_, _) => await AskAsync(rule.Id, rule.Name, minutes));
            (rule.Kind == RuleKind.Site ? websites : _askItem).DropDownItems.Add(item);
        }
        if (websites.DropDownItems.Count > 0) _askItem.DropDownItems.Add(websites);
        var other = new ToolStripMenuItem("Something else");
        foreach (var minutes in new[] { 15, 30, 60 })
            other.DropDownItems.Add($"{minutes} minutes", null, async (_, _) => await AskAsync(RuleEngine.UnlistedRuleId, "Something else", minutes));
        _askItem.DropDownItems.Add(other);
        if (_status is { Enabled: true, PcHours.On: true })
        {
            var pc = new ToolStripMenuItem(PcHours.Name);
            foreach (var minutes in new[] { 30, 60, 120 })
                pc.DropDownItems.Add($"{minutes} minutes", null, async (_, _) => await AskAsync(PcHours.RuleId, PcHours.Name, minutes));
            _askItem.DropDownItems.Add(pc);
        }
    }

    private readonly HashSet<string> _warned = new();

    /// <summary>Warns 5 minutes and again 1 minute before a running app is closed.</summary>
    private void WarnClosingSoon(List<ClosingSoon> items)
    {
        var now = DateTimeOffset.Now;
        foreach (var c in items)
        {
            if (c.Grace)
            {
                // Outside its allowed time: an on-top countdown until it closes, with a chance to ask first.
                if (_blockedDialog is { IsDisposed: false } open && open.IsAbout(c.RuleId, c.ItemName, grace: true))
                    open.UpdateDeadline(c.At);
                else if (_warned.Add($"grace|{c.RuleId}|{c.ItemName}|{c.At:O}"))
                    ShowNotice(AppNotice.Grace(c));
                continue;
            }
            var left = c.At - now;
            var stage = left <= TimeSpan.FromSeconds(75) ? 1 : 5;
            var key = $"{c.RuleId}|{c.ItemName}|{c.At:O}|{stage}";
            if (!_warned.Add(key)) continue;
            ShowNotice(AppNotice.ClosingSoon(c, stage == 1 ? 1 : (int)Math.Ceiling(left.TotalMinutes)));
        }
        if (_warned.Count > 500) _warned.Clear();
    }

    private PcCover? _pcCover;
    private PcLocksSoonDialog? _pcSoon;
    private int _pcStage;

    /// <summary>Warns 10 minutes and again 1 minute before the PC locks, or covers the screen after signing in outside its hours.</summary>
    private void ShowPcTime(PcTimeLeft? time)
    {
        if (time is not { SignedInOutside: true })
        {
            _pcCover?.Finish();
            _pcCover = null;
        }
        if (time is null or { SignedInOutside: true })
        {
            _pcSoon?.Close();
            _pcSoon = null;
            _pcStage = 0;
        }
        if (time is null) return;
        if (time.SignedInOutside)
        {
            if (_pcCover is { IsDisposed: false }) _pcCover.SetLeft(time.SecondsLeft);
            else (_pcCover = new PcCover(time)).Show();
            return;
        }
        if (_pcSoon is { IsDisposed: false }) _pcSoon.SetLeft(time.SecondsLeft);
        var stage = time.SecondsLeft <= 75 ? 1 : 10;
        if (stage == _pcStage) return;
        _pcStage = stage;
        if (_pcSoon is { IsDisposed: false }) return; // Still showing from last time, with the time left kept up to date.
        (_pcSoon = new PcLocksSoonDialog(time)).Show();
    }

    private void ShowNotice(AppNotice blocked)
    {
        if (_blockedDialog is { IsDisposed: false })
        {
            _blockedDialog.Show(blocked);
            _blockedDialog.Activate();
            return;
        }
        _blockedDialog = new BlockedDialog(blocked);
        _blockedDialog.FormClosed += (_, _) => _blockedDialog = null;
        _blockedDialog.Show();
        _blockedDialog.Activate();
    }

    private async Task AskAsync(string ruleId, string name, int minutes)
    {
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleId = ruleId, Minutes = minutes });
        _icon.ShowBalloonTip(4000, "FocusGuard",
            response.Ok ? $"Asked for {minutes} minutes of {name}. A parent can approve it." : response.Error ?? "Request failed",
            response.Ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private bool _unlocking;

    private async Task OpenParentAsync()
    {
        if (_parentForm is { IsDisposed: false, IsLocked: false })
        {
            _parentForm.Activate();
            return;
        }
        if (_unlocking) return;
        _unlocking = true;
        try
        {
            var pin = await UnlockAsync();
            if (pin is null) return;
            // A panel that locked itself comes back as it was left, so changes not yet saved aren't lost.
            if (_parentForm is { IsDisposed: false, IsLocked: true } locked) locked.Unlock(pin);
            else ShowParent(pin);
        }
        finally
        {
            _unlocking = false;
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
            if (!set.Ok) { MessageBox.Show(set.Error, "FocusGuard"); return null; }
            return create.NewPin;
        }

        string? error = null;
        while (true)
        {
            using var prompt = new PinPromptDialog(error);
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
        _parentForm.Locked += (_, why) => _icon.ShowBalloonTip(6000, "Parent panel locked",
            $"{why} Double-click the FocusGuard icon and type the PIN to carry on where you left off.", ToolTipIcon.Info);
        if (_status is not null) _parentForm.ShowStatus(_status);
        _parentForm.Show();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _poll.Dispose();
            _browsers.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
