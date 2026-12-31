using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the account hours windows ask the service to do.</summary>
internal static class PcTimeRequests
{
    public static readonly (string Label, object Value)[] Choices = { ("30 min", 30), ("1 hour", 60), ("2 hours", 120) };

    public static string Length(int minutes) => minutes switch { < 60 => $"{minutes} minutes", 60 => "1 hour", _ => $"{minutes / 60} hours" };

    public static Task<IpcResponse> AskAsync(int minutes) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleId = PcHours.RuleId, Minutes = minutes });

    public static Task<IpcResponse> AllowAsync(int minutes, string pin) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Minutes = minutes, Pin = pin, AfterItsTime = true });

    /// <summary>Takes off a parent's own lock.</summary>
    public static Task<IpcResponse> UnlockAsync(string pin) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SetParentLock, Enabled = false, Pin = pin });

    /// <summary>Asks a parent to allow the stuck app itself (not account hours), so a phone yes actually frees it.</summary>
    public static Task<IpcResponse> AskForAppAsync(string ruleId, int minutes) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleId = ruleId, Minutes = minutes });

    /// <summary>A parent's PIN at the stuck-app cover: 10 minutes free of it. The app stays blocked.</summary>
    public static Task<IpcResponse> ReprieveStuckAsync(string pin) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.ReprieveStuck, Pin = pin });

    public static string Left(int seconds) => seconds > 90 ? $"{(seconds + 59) / 60} minutes" : seconds == 1 ? "1 second" : $"{seconds} seconds";
}

/// <summary>Counts down by a timer that changing Windows' clock doesn't move.</summary>
internal sealed class Countdown
{
    private long _end;

    public Countdown(int seconds) => Set(seconds);

    public void Set(int seconds) => _end = Environment.TickCount64 + seconds * 1000L;

    public int Seconds => (int)Math.Max(0, (_end - Environment.TickCount64 + 999) / 1000);
}

/// <summary>Warns that the account is about to lock, with the same choices as when an app is about to close.</summary>
internal sealed class PcLocksSoonDialog : StyledDialog
{
    // It pops up while the child may be typing or in a game: shown on top, but it doesn't take the keyboard.
    protected override bool TakesFocusWhenShown => false;

    private const int Wide = 460;
    private readonly Countdown _countdown;
    private readonly bool _stuck;
    private readonly string _app;
    private readonly string? _ruleId;
    private readonly Label _left = Theme.Label("", Theme.BodyBold);
    private readonly Segmented _minutes = new() { Width = Px(Wide - 48), Margin = PxPad(0, 6, 0, 8) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = PxSize(Wide - 48, 0), Font = Theme.Body, ForeColor = Theme.Ok, Text = " " };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };
    private readonly FlatButton _ask;

    private static string Title(PcTimeLeft time) =>
        time.Reason == PcLockReason.Stuck ? $"Close {App(time)} to carry on" : "Your account locks soon";

    private static string App(PcTimeLeft time) => string.IsNullOrWhiteSpace(time.StuckApp) ? "the app" : time.StuckApp;

    public PcLocksSoonDialog(PcTimeLeft time)
        : base("FocusCollie", Title(time), Theme.Glyph.Hourglass, Theme.Warn, Theme.WarnBg, Wide)
    {
        StartPosition = FormStartPosition.CenterScreen;
        _countdown = new Countdown(time.SecondsLeft);
        _stuck = time.Reason == PcLockReason.Stuck;
        _app = App(time);
        _ruleId = time.StuckRuleId;
        _minutes.SetItems(PcTimeRequests.Choices, 0);
        var detail = Theme.Label(_stuck
            ? $"{_app} is blocked and wouldn't close, so this account will be covered. Close {_app} to carry on, or ask a parent. Your other work stays open."
            : "Save your work now. Your programs stay open, and you can carry on " + (time.OpensAt is { } at ? $"from {Format.When(at)}." : "when a parent allows it."),
            Theme.Body, Theme.TextSecondary);
        detail.MaximumSize = PxSize(Wide - 48, 0);
        detail.Margin = PxPad(0, 4, 0, 12);
        Body.Controls.AddRange(new Control[] { _left, detail, Theme.Label(_stuck ? $"Ask a parent to allow {_app}?" : "How much more time?", Theme.BodyBold), _minutes, _result });

        var ok = AddButton("OK", FlatButton.Kind.Secondary);
        ok.Click += (_, _) => Close();
        var parent = AddButton("Parent is here", FlatButton.Kind.Secondary);
        parent.Click += async (_, _) => await AllowAsync();
        _ask = AddButton("Ask a parent", FlatButton.Kind.Primary);
        _ask.Click += async (_, _) => await AskAsync();
        ShowLeft();
        _tick.Tick += (_, _) => ShowLeft();
        _tick.Start();
        FormClosed += (_, _) => _tick.Dispose();
    }

    public void SetLeft(int seconds) => _countdown.Set(seconds);

    /// <summary>Whether an open warning is still about the same thing (same reason, and for a stuck app the same app), so it can
    /// be reused. When it isn't — the hours' warning while an app sticks, or the other way round — the caller starts a fresh one (SD2).</summary>
    public bool IsAbout(PcTimeLeft time) => _stuck == (time.Reason == PcLockReason.Stuck) && (!_stuck || _app == App(time));

    /// <summary>Whether two warnings are about the same thing, used to tell a change of subject even after the child has closed
    /// the earlier warning (SE1): same reason, and for a stuck app the same app.</summary>
    public static bool SameSubject(PcTimeLeft a, PcTimeLeft b) =>
        (a.Reason == PcLockReason.Stuck) == (b.Reason == PcLockReason.Stuck)
        && (a.Reason != PcLockReason.Stuck || App(a) == App(b));

    private void ShowLeft() => _left.Text = _countdown.Seconds == 0
        ? (_stuck ? "Covering the screen now" : "Locking now")
        : _stuck ? $"The screen is covered in {PcTimeRequests.Left(_countdown.Seconds)}" : $"Locks in {PcTimeRequests.Left(_countdown.Seconds)}";

    private int Minutes => _minutes.SelectedValue is int m ? m : 30;

    private async Task AskAsync()
    {
        _ask.Enabled = false;
        var response = _stuck ? await PcTimeRequests.AskForAppAsync(_ruleId ?? "", Minutes) : await PcTimeRequests.AskAsync(Minutes);
        if (IsDisposed) return;
        _ask.Enabled = !response.Ok;
        _result.ForeColor = response.Ok ? Theme.Ok : Theme.Stop;
        _result.Text = response.Ok
            ? _stuck ? $"\u2713 Asked about {_app}." : $"\u2713 Asked for {PcTimeRequests.Length(Minutes)}."
            : response.Error ?? "The request didn't go through.";
    }

    private async Task AllowAsync()
    {
        string? error = null;
        var minutes = Minutes;
        while (true)
        {
            using var prompt = new PinPromptDialog(_stuck
                ? $"This gives 10 minutes free of the cover. {_app} stays blocked."
                : $"This keeps the account open for {PcTimeRequests.Length(minutes)} more.", error);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            var response = _stuck ? await PcTimeRequests.ReprieveStuckAsync(prompt.Pin) : await PcTimeRequests.AllowAsync(minutes, prompt.Pin);
            if (response.Ok)
            {
                Close();
                if (_stuck) Toast.Pop("You've got 10 minutes", $"{_app} is still blocked. Close it when you can.");
                else Toast.Pop("The account stays open", $"For {PcTimeRequests.Length(minutes)} more.");
                return;
            }
            error = response.Error;
        }
    }
}
