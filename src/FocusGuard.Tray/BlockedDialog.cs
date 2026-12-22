using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the pop-up says and which app it is about.</summary>
internal sealed record AppNotice(string Title, string Detail, string? RuleId, string ItemName)
{
    /// <summary>Set for a "closes in N minutes" warning; null when the app was already closed.</summary>
    public DateTimeOffset? ClosesAt { get; init; }
    /// <summary>The app's program file, for its icon badge, when known.</summary>
    public string? ExePath { get; init; }

    /// <summary>True when the app is already outside its time and closes when the countdown ends.</summary>
    public bool IsGrace { get; init; }

    public bool IsWarning => ClosesAt is not null && !IsGrace;

    public static AppNotice Grace(ClosingSoon c) => new(
        GraceTitle(c.ItemName, c.At),
        $"{c.Reason ?? "It isn't allowed right now"}. Save your work, or ask a parent for more time.",
        c.RuleId, c.ItemName) { ClosesAt = c.At, IsGrace = true };

    public static string GraceTitle(string name, DateTimeOffset at)
    {
        var secs = Math.Max(0, (int)Math.Ceiling((at - DateTimeOffset.Now).TotalSeconds));
        return secs >= 90 ? $"{name} closes in {(secs + 59) / 60} minutes" : $"{name} closes in {secs} seconds";
    }

    public static AppNotice Closed(BlockEvent e) => new(
        e.Site ? $"{e.ItemName} isn't allowed right now" : $"{e.ItemName} was closed",
        (e.NextAllowedAt is { } next ? $"{e.Reason}. {e.ItemName} is allowed again {Format.When(next)}." : $"{e.Reason}.") +
            (e.Site ? " A parent can always allow it on the Websites page." : ""),
        e.RuleId, e.ItemName);

    public static AppNotice ClosingSoon(ClosingSoon c, int minutesLeft) => new(
        $"{c.ItemName} closes in {(minutesLeft <= 1 ? "1 minute" : $"{minutesLeft} minutes")}",
        $"Its time ends at {Format.When(c.At)}. Save your work now.",
        c.RuleId, c.ItemName) { ClosesAt = c.At };
}

/// <summary>
/// Pops up when FocusGuard closes an app, or is about to (design spec v1, section 3): a coloured strip, an icon in a tinted circle,
/// the title and reason, and choices to ask a parent for more time or let a parent at the PC allow it with the PIN.
/// </summary>
internal sealed class BlockedDialog : ChromeForm
{
    // It pops up while the child may be typing or in a game: shown on top, but it doesn't take the keyboard.
    protected override bool TakesFocusWhenShown => false;

    private const int DialogWidth = 444;
    private static readonly (string Label, object Value)[] AskChoices = { ("15 min", 15), ("30 min", 30), ("1 hour", 60) };

    private readonly TitleBar _strip;
    private readonly GlyphBadge _badge = new(48) { Location = new Point(22, 24) };
    private readonly Label _title = new() { AutoSize = true, MaximumSize = new Size(DialogWidth - 110, 0), Font = Theme.DialogTitle, ForeColor = Theme.Text, Location = new Point(84, 22) };
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = new Size(DialogWidth - 110, 0), Font = Theme.Body, ForeColor = Theme.TextSecondary };
    private readonly CountdownBar _countdown = new() { Height = 6, Width = DialogWidth - 106 };
    private readonly Label _howLong = Theme.Label("How much more time?", Theme.BodyBold);
    private readonly Segmented _minutes = new() { Width = DialogWidth - 106 };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(DialogWidth - 110, 0), Font = Theme.Body, ForeColor = Theme.Ok };
    private readonly FlowLayoutPanel _buttons = new()
    {
        FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 58, BackColor = Theme.WindowBg, Padding = new Padding(16, 12, 16, 12),
    };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private AppNotice _event;
    private DateTimeOffset _warnedAt;
    private bool _asking;
    private bool _asked;

    public BlockedDialog(AppNotice notice)
    {
        _event = notice;
        Text = "FocusGuard";
        Icon = SystemIcons.Shield;
        _strip = new TitleBar(this, "FocusGuard", Theme.Warn);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        BackColor = Color.White;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;

        _minutes.SetItems(AskChoices, 0);
        _body.Controls.AddRange(new Control[] { _badge, _title, _detail, _countdown, _howLong, _minutes, _result });
        Controls.Add(_body);
        Controls.Add(_buttons);
        Controls.Add(_strip);
        DragFrom(_body);
        _tick.Tick += (_, _) => UpdateCountdown();
        FormClosed += (_, _) => _tick.Dispose();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Show(notice);
    }

    /// <summary>Shows a newer notice in the same window instead of stacking windows.</summary>
    public void Show(AppNotice notice)
    {
        _event = notice;
        _asking = _asked = false;
        _warnedAt = DateTimeOffset.Now;
        _result.Text = "";
        _title.Text = notice.Title;
        _detail.Text = notice.Detail;
        var badgeIcon = notice.ExePath is { } p ? AppIcons.For(p, notice.ItemName, 20) : null;
        if (notice.IsWarning || notice.IsGrace)
        {
            _strip.SetColour(Theme.Warn);
            _badge.Set(Theme.Glyph.Hourglass, Theme.Warn, Theme.WarnBg);
            _badge.Badge = null;
        }
        else
        {
            _strip.SetColour(Theme.Stop);
            _badge.Set(Theme.Glyph.Blocked, Theme.Stop, Theme.StopBg);
            _badge.Badge = badgeIcon;
        }
        _minutes.SetItems(AskChoices, 0);
        UpdateCountdown();
        if (notice.ClosesAt is not null) _tick.Start(); else _tick.Stop();
        Rebuild();
    }

    private int Minutes => _minutes.SelectedValue is int m ? m : 15;

    /// <summary>Lays out the body and the button row for the current state.</summary>
    private void Rebuild()
    {
        SuspendLayout();
        _buttons.Controls.Clear();
        var y = _title.Bottom + 6;
        _detail.Location = new Point(84, y);
        y = _detail.Bottom + 12;

        _countdown.Visible = _event.ClosesAt is not null && (!_asked || _event.IsGrace);
        if (_countdown.Visible) { _countdown.Location = new Point(84, y); y = _countdown.Bottom + 14; }

        var showChips = !_asked && (!_event.IsWarning || _asking);
        _howLong.Visible = _minutes.Visible = showChips;
        if (showChips)
        {
            _howLong.Location = new Point(84, y);
            _minutes.Location = new Point(84, _howLong.Bottom + 6);
            y = _minutes.Bottom + 12;
        }

        _result.Visible = _result.Text.Length > 0;
        if (_result.Visible) { _result.Location = new Point(84, y); y = _result.Bottom + 12; }

        if (_asked)
        {
            var ok = AddButton("OK", FlatButton.Kind.Primary);
            ok.Click += (_, _) => Close();
            AcceptButton = ok;
        }
        else if (_event.IsWarning)
        {
            if (_asking)
            {
                var send = AddButton("Send", FlatButton.Kind.Primary);
                send.Click += async (_, _) => await AskAsync();
                var cancel = AddButton("Cancel", FlatButton.Kind.Secondary);
                cancel.Click += (_, _) => { _asking = false; Rebuild(); };
                AcceptButton = send;
            }
            else
            {
                var ok = AddButton("OK", FlatButton.Kind.Primary);
                ok.Click += (_, _) => Close();
                var more = AddButton("Ask for more time", FlatButton.Kind.Secondary);
                more.Click += (_, _) => { _asking = true; Rebuild(); };
                AcceptButton = ok;
            }
        }
        else
        {
            // During the countdown, OK means "fine, close it now" rather than waiting for the countdown to end.
            var ok = AddButton(_event.IsGrace ? "OK, close it" : "OK", FlatButton.Kind.Secondary);
            ok.Click += async (_, _) => { if (_event.IsGrace) await CloseNowAsync(); Close(); };
            var parent = AddButton("Parent is here", FlatButton.Kind.Secondary, Theme.Glyph.Lock);
            parent.Click += async (_, _) => await ParentAllowAsync();
            var ask = AddButton("Ask a parent", FlatButton.Kind.Primary);
            ask.Click += async (_, _) => await AskAsync();
            AcceptButton = ask;
        }

        ClientSize = new Size(DialogWidth, Math.Max(y, _badge.Bottom + 16) + 8 + _strip.Height + _buttons.Height + 2);
        ResumeLayout();
    }

    private FlatButton AddButton(string text, FlatButton.Kind kind, string? glyph = null)
    {
        var b = new FlatButton(text, kind, glyph) { Margin = new Padding(8, 0, 0, 0) };
        _buttons.Controls.Add(b);
        return b;
    }

    /// <summary>True if this window is showing a notice about that app (and of that kind).</summary>
    public bool IsAbout(string ruleId, string itemName, bool grace) =>
        _event.RuleId == ruleId && _event.ItemName == itemName && _event.IsGrace == grace;

    /// <summary>A new close time for the countdown, e.g. extended while a parent looks at a request.</summary>
    public void UpdateDeadline(DateTimeOffset at)
    {
        if (_event.ClosesAt == at) return;
        _event = _event with { ClosesAt = at };
        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        if (_event.ClosesAt is not { } at) return;
        if (_event.IsGrace)
        {
            var title = AppNotice.GraceTitle(_event.ItemName, at);
            if (_title.Text != title) _title.Text = title;
        }
        var total = (at - _warnedAt).TotalSeconds;
        var left = (at - DateTimeOffset.Now).TotalSeconds;
        _countdown.Fraction = total <= 0 ? 0 : Math.Clamp(left / total, 0, 1);
        if (left <= 0) _tick.Stop();
    }

    private async Task CloseNowAsync()
    {
        await PipeClient.SendAsync(new IpcRequest
        {
            Command = IpcCommands.CloseNow, RuleId = _event.RuleId, ItemName = _event.ItemName,
        });
    }

    private async Task AskAsync()
    {
        var minutes = Minutes;
        var response = await PipeClient.SendAsync(new IpcRequest
        {
            Command = IpcCommands.AskForTime, RuleId = _event.RuleId, Minutes = minutes,
        });
        if (response.Ok)
        {
            _asked = true;
            _result.ForeColor = Theme.Ok;
            _result.Text = $"\u2713 Asked for {AskLabel(minutes)}. A parent can allow it from their phone or this PC.";
        }
        else
        {
            _result.ForeColor = Theme.Stop;
            _result.Text = response.Error ?? "The request didn't go through.";
        }
        Rebuild();
    }

    private async Task ParentAllowAsync()
    {
        string? error = null;
        var minutes = Minutes;
        while (true)
        {
            using var prompt = new PinPromptDialog(error);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            var response = await PipeClient.SendAsync(new IpcRequest
            {
                Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem,
                RuleId = _event.RuleId, Minutes = minutes, Pin = prompt.Pin,
            });
            if (response.Ok)
            {
                var name = _event.ItemName;
                Close();
                Toast.Pop($"{name} is allowed", $"For {AskLabel(minutes)} more.");
                return;
            }
            error = response.Error;
        }
    }

    private static string AskLabel(int minutes) => minutes switch { 60 => "1 hour", _ => $"{minutes} minutes" };
}

/// <summary>A thin amber bar that shrinks as the close time gets nearer.</summary>
internal sealed class CountdownBar : Control
{
    private double _fraction = 1;

    public CountdownBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public double Fraction
    {
        get => _fraction;
        set { _fraction = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Rounded(r, Height / 2))
        using (var back = new SolidBrush(Theme.WarnBg))
            g.FillPath(back, path);
        var w = (int)(r.Width * _fraction);
        if (w < Height) return;
        using var fill = Theme.Rounded(new Rectangle(0, 0, w, r.Height), Height / 2);
        using var bar = new SolidBrush(Theme.Warn);
        g.FillPath(bar, fill);
    }
}
