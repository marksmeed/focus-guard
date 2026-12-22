using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the PC time windows ask the service to do.</summary>
internal static class PcTimeRequests
{
    public static readonly (string Label, object Value)[] Choices = { ("30 min", 30), ("1 hour", 60), ("2 hours", 120) };

    public static string Length(int minutes) => minutes switch { < 60 => $"{minutes} minutes", 60 => "1 hour", _ => $"{minutes / 60} hours" };

    public static Task<IpcResponse> AskAsync(int minutes) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleId = PcHours.RuleId, Minutes = minutes });

    public static Task<IpcResponse> AllowAsync(int minutes, string pin) =>
        PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Minutes = minutes, Pin = pin });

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

/// <summary>Warns that the PC is about to lock, with the same choices as when an app is about to close.</summary>
internal sealed class PcLocksSoonDialog : StyledDialog
{
    // It pops up while the child may be typing or in a game: shown on top, but it doesn't take the keyboard.
    protected override bool TakesFocusWhenShown => false;
    protected override bool ShowWithoutActivation => true;

    private const int Wide = 460;
    private readonly Countdown _countdown;
    private readonly Label _left = Theme.Label("", Theme.BodyBold);
    private readonly Segmented _minutes = new() { Width = Wide - 48, Margin = new Padding(0, 6, 0, 8) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(Wide - 48, 0), Font = Theme.Body, ForeColor = Theme.Ok, Text = " " };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };
    private readonly FlatButton _ask;

    public PcLocksSoonDialog(PcTimeLeft time)
        : base("FocusGuard", "This PC locks soon", Theme.Glyph.Hourglass, Theme.Warn, Theme.WarnBg, Wide)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        _countdown = new Countdown(time.SecondsLeft);
        _minutes.SetItems(PcTimeRequests.Choices, 0);
        var detail = Theme.Label("Save your work now. Your programs stay open, and you can carry on " +
            (time.OpensAt is { } at ? $"from {Format.When(at)}." : "when a parent allows it."), Theme.Body, Theme.TextSecondary);
        detail.MaximumSize = new Size(Wide - 48, 0);
        detail.Margin = new Padding(0, 4, 0, 12);
        Body.Controls.AddRange(new Control[] { _left, detail, Theme.Label("How much more time?", Theme.BodyBold), _minutes, _result });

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

    private void ShowLeft() => _left.Text = _countdown.Seconds == 0 ? "Locking now" : $"Locks in {PcTimeRequests.Left(_countdown.Seconds)}";

    private int Minutes => _minutes.SelectedValue is int m ? m : 30;

    private async Task AskAsync()
    {
        _ask.Enabled = false;
        var response = await PcTimeRequests.AskAsync(Minutes);
        if (IsDisposed) return;
        _ask.Enabled = !response.Ok;
        _result.ForeColor = response.Ok ? Theme.Ok : Theme.Stop;
        _result.Text = response.Ok ? $"\u2713 Asked for {PcTimeRequests.Length(Minutes)}." : response.Error ?? "The request didn't go through.";
    }

    private async Task AllowAsync()
    {
        string? error = null;
        while (true)
        {
            using var prompt = new PinPromptDialog(error);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            var response = await PcTimeRequests.AllowAsync(Minutes, prompt.Pin);
            if (response.Ok)
            {
                Close();
                Toast.Pop("The PC stays on", $"For {PcTimeRequests.Length(Minutes)} more.");
                return;
            }
            error = response.Error;
        }
    }
}

/// <summary>
/// Covers every screen for someone who signed in outside the PC's hours, until it locks again. A parent can type the PIN
/// here. The service does the locking, so closing this window gains nothing.
/// </summary>
internal sealed class PcCover : Form
{
    private const int Wide = 460;
    private const int Side = 28;
    private readonly Countdown _countdown;
    private readonly Label _left = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Segmented _minutes = new() { Width = Wide - 2 * Side, Margin = new Padding(0, 6, 0, 14) };
    private readonly PinBox _pin = new();
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(Wide - 2 * Side, 0), Font = Theme.Body, Text = " ", Margin = new Padding(0, 0, 0, 8) };
    private readonly FlatButton _allow = new("Allow", FlatButton.Kind.Primary) { Height = 40 };
    private readonly FlatButton _ask = new("Ask a parent") { Margin = Padding.Empty };
    private readonly FlowLayoutPanel _card = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BackColor = Color.White, Padding = new Padding(Side, 24, Side, 24),
    };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };
    private bool _done;

    public PcCover(PcTimeLeft time)
    {
        _countdown = new Countdown(time.SecondsLeft);
        Text = "FocusGuard PC time";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Theme.AccentDark;
        Font = Theme.Body;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;

        _minutes.SetItems(PcTimeRequests.Choices, 0);
        var title = Theme.Label(time.OpensAt is { } at ? $"This PC can be used from {Format.When(at)}" : "This PC can't be used right now", Theme.DialogTitle);
        title.MaximumSize = new Size(Wide - 2 * Side, 0);
        _left.Margin = new Padding(0, 4, 0, 18);
        var pinRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = new Padding(0, 2, 0, 4) };
        _pin.Margin = Padding.Empty;
        _allow.Margin = new Padding(10, 0, 0, 0);
        pinRow.Controls.Add(_pin);
        pinRow.Controls.Add(_allow);
        _card.Controls.AddRange(new Control[]
        {
            title, _left, Theme.Label("More time", Theme.BodyBold), _minutes, Theme.Label("Parent PIN", Theme.BodyBold), pinRow, _result, _ask,
        });
        foreach (Control c in _card.Controls) c.Margin = new Padding(0, c.Margin.Top, 0, c.Margin.Bottom);
        Controls.Add(_card);
        Layout += (_, _) => PlaceCard();
        AcceptButton = _allow;
        _allow.Click += async (_, _) => await AllowAsync();
        _ask.Click += async (_, _) => await AskAsync();
        FormClosing += (_, e) => { if (!_done && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        ShowLeft();
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        Shown += (_, _) => { Activate(); _pin.Box.Focus(); };
        FormClosed += (_, _) => _tick.Dispose();
    }

    public void SetLeft(int seconds) => _countdown.Set(seconds);

    public void Finish()
    {
        _done = true;
        Close();
    }

    private void PlaceCard()
    {
        var main = Screen.PrimaryScreen?.Bounds ?? Bounds;
        _card.Location = new Point(main.X - Bounds.X + (main.Width - _card.Width) / 2, main.Y - Bounds.Y + (main.Height - _card.Height) / 2);
    }

    private void Tick()
    {
        if (Bounds != SystemInformation.VirtualScreen) Bounds = SystemInformation.VirtualScreen;
        if (ActiveForm != this) BringToFront(); // A game or the taskbar may have come up in front.
        ShowLeft();
    }

    private void ShowLeft() => _left.Text = _countdown.Seconds == 0 ? "Locking now" : $"It locks again in {PcTimeRequests.Left(_countdown.Seconds)}. Programs that are open stay open.";

    private int Minutes => _minutes.SelectedValue is int m ? m : 30;

    private void Say(bool ok, string text)
    {
        _result.ForeColor = ok ? Theme.Ok : Theme.Stop;
        _result.Text = text;
    }

    private async Task AskAsync()
    {
        _ask.Enabled = false;
        var response = await PcTimeRequests.AskAsync(Minutes);
        if (IsDisposed) return;
        _ask.Enabled = !response.Ok;
        Say(response.Ok, response.Ok ? $"\u2713 Asked for {PcTimeRequests.Length(Minutes)}. Sign in again once a parent allows it." : response.Error ?? "The request didn't go through.");
    }

    private async Task AllowAsync()
    {
        _allow.Enabled = false;
        var response = await PcTimeRequests.AllowAsync(Minutes, _pin.Text);
        if (IsDisposed) return;
        _allow.Enabled = true;
        if (response.Ok)
        {
            Finish();
            Toast.Pop("The PC can be used", $"For {PcTimeRequests.Length(Minutes)}.");
            return;
        }
        _pin.Text = "";
        _pin.Box.Focus();
        Say(false, response.Error ?? "That didn't work. Try again.");
    }
}
