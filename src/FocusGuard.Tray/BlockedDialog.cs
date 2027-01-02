using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the pop-up says when it is about one app or website.</summary>
internal static class NoticeText
{
    public static string Title(NoticeItem item, DateTimeOffset now) => item switch
    {
        { Kind: NoticeKind.Closed, Site: true } => $"{item.Name} isn't allowed right now",
        { Kind: NoticeKind.Closed } => $"{item.Name} was closed",
        _ => $"{item.Name} closes in {NoticeGroup.Left(item.ClosesAt!.Value, now)}",
    };

    public static string Detail(NoticeItem item) => item.Kind switch
    {
        NoticeKind.EndingSoon => $"Its time ends at {Format.When(item.ClosesAt!.Value)}. If you need longer, ask a parent now. Save your work too.",
        NoticeKind.Countdown => $"{item.Reason ?? "It isn't allowed right now"}. Save your work, or ask a parent for more time.",
        _ => (item.NextAllowedAt is { } next ? $"{item.Reason}. {item.Name} is allowed again {Format.When(next)}." : $"{item.Reason}.") +
            (item.Site ? " A parent can always allow it on the Websites page." : ""),
    };

    public static string Detail(NoticeGroup group)
    {
        if (group.OnlyEndingSoon) return "Their time is nearly up. If you need longer, ask a parent now. Save your work too.";
        var reason = group.SharedReason is { } r ? r + ". " : "";
        return reason + (group.NextClose is null ? "Tick the ones you need and ask a parent." : "Save your work, or tick the ones you need and ask a parent.");
    }
}

/// <summary>
/// Pops up when FocusGuard closes an app, or is about to (design spec v1, section 3): a coloured strip, an icon in a tinted circle,
/// the title and reason, and choices to ask a parent for more time or let a parent at the PC allow it with the PIN.
/// Apps that open together share the window, each on its own line with a tick, so nothing is asked for or allowed unseen.
/// </summary>
internal sealed class BlockedDialog : ChromeForm
{
    // It pops up while the child may be typing or in a game: shown on top, but it doesn't take the keyboard.
    protected override bool TakesFocusWhenShown => false;

    private const int DialogWidth = 444;
    private const int LinesShown = 6;
    /// <summary>The PIN box names each app being allowed, and this many fit.</summary>
    private const int MostToAllow = 12;
    private static readonly (string Label, object Value)[] AskChoices = { ("15 min", 15), ("30 min", 30), ("1 hour", 60) };

    private readonly TitleBar _strip;
    private readonly GlyphBadge _badge = new(48) { Location = PxPoint(22, 24) };
    private readonly Label _title = new() { AutoSize = true, MaximumSize = PxSize(DialogWidth - 110, 0), Font = Theme.DialogTitle, ForeColor = Theme.Text, Location = PxPoint(84, 22) };
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = PxSize(DialogWidth - 110, 0), Font = Theme.Body, ForeColor = Theme.TextSecondary };
    private readonly Panel _lines = new() { Width = Px(DialogWidth - 106), AutoScroll = true, BackColor = Color.White };
    private readonly CountdownBar _countdown = new() { Height = Px(6), Width = Px(DialogWidth - 106) };
    private readonly Label _howLong = Theme.Label("How much more time?", Theme.BodyBold);
    private readonly Segmented _minutes = new() { Width = Px(DialogWidth - 106) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = PxSize(DialogWidth - 110, 0), Font = Theme.Body, ForeColor = Theme.Ok };
    private readonly ButtonRow _buttons = new(16);
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly NoticeGroup _group = new();
    private readonly HashSet<string> _unticked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string RuleId, Label State)> _states = new();
    private DateTimeOffset? _closesAt;
    private DateTimeOffset _warnedAt;
    private bool _asking;
    private bool _asked;
    private bool _promptOpen;

    /// <summary>Set for the example a parent can look at from Setup: its buttons only say what they would do.</summary>
    private readonly bool _example;

    /// <summary>"See it work" at the end of Setup: the message the child would get, about a program that isn't being closed.</summary>
    public static BlockedDialog Example(StatusInfo? status)
    {
        var dialog = new BlockedDialog($"Example: this is what {(status is null ? null : FirstLook.Child(status)) ?? "your child"} sees");
        dialog.Add(new[] { FirstLook.Example(status) });
        return dialog;
    }

    public BlockedDialog(string? example = null)
    {
        _example = example is not null;
        Text = "FocusCollie";
        Icon = Theme.AppIcon;
        _strip = new TitleBar(this, example ?? "FocusCollie", Theme.Warn);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Color.White;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;

        _minutes.SetItems(AskChoices, 0);
        _body.Controls.AddRange(new Control[] { _badge, _title, _detail, _lines, _countdown, _howLong, _minutes, _result });
        Controls.Add(_body);
        Controls.Add(_buttons);
        Controls.Add(_strip);
        DragFrom(_body);
        _tick.Tick += (_, _) => UpdateCountdown();
        FormClosed += (_, _) => _tick.Dispose();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    private bool Several => _group.Items.Count > 1;
    private bool IsWarning => _group.OnlyEndingSoon;
    private bool HasCountdown => _group.Items.Any(i => i.Kind == NoticeKind.Countdown);

    /// <summary>
    /// Adds notices to this window instead of stacking windows. Returns the ones that have to wait (see <see cref="NoticeGroup.Add"/>).
    /// </summary>
    public List<NoticeItem> Add(IEnumerable<NoticeItem> items)
    {
        var now = DateTimeOffset.Now;
        var wait = items.Where(i => !_group.Add(i, now)).ToList();
        if (_group.Items.Count == 0) return wait;
        // Asked already, unless something new has come that wasn't part of it.
        var asked = _group.Items.Any(i => i.Asked) && _group.Items.All(i => i.Asked || _unticked.Contains(i.RuleId));
        if (_asked && !asked) { _result.Text = ""; _minutes.SetItems(AskChoices, 0); }
        _asked = asked;
        if (!asked) _asking = false;
        ShowGroup();
        return wait;
    }

    /// <summary>Takes in the latest countdowns. Closes the window when a parent has allowed everything in it.</summary>
    /// <param name="allowed">What a parent has allowed for longer than its own times.</param>
    public void Update(List<ClosingSoon> closing, DateTimeOffset now, IReadOnlyCollection<string>? allowed = null)
    {
        var changed = _group.Update(closing, now, allowed);
        if (_group.Items.Count == 0) { if (!_promptOpen) Close(); return; }
        if (changed) ShowGroup();
        else StartCountdown();
    }

    private void ShowGroup()
    {
        var amber = _group.NextClose is not null;
        _strip.SetColour(amber ? Theme.Warn : Theme.Stop);
        if (amber) _badge.Set(Theme.Glyph.Hourglass, Theme.Warn, Theme.WarnBg);
        else _badge.Set(Theme.Glyph.Blocked, Theme.Stop, Theme.StopBg);
        _detail.Text = Several ? NoticeText.Detail(_group) : NoticeText.Detail(_group.Items[0]);
        StartCountdown();
        Rebuild();
    }

    private void StartCountdown()
    {
        if (_group.NextClose != _closesAt)
        {
            // The bar starts full for a new closing time, but not when the same one is only extended or another app joins.
            if (_closesAt is null || _closesAt <= DateTimeOffset.Now) _warnedAt = DateTimeOffset.Now;
            _closesAt = _group.NextClose;
        }
        if (_closesAt is not null) _tick.Start(); else _tick.Stop();
        UpdateCountdown();
    }

    private int Minutes => _minutes.SelectedValue is int m ? m : 15;

    /// <summary>Lays out the body and the button row for the current state.</summary>
    private void Rebuild()
    {
        SuspendLayout();
        _buttons.Controls.Clear();
        var y = _title.Bottom + Px(6);
        _detail.Location = new Point(Px(84), y);
        y = _detail.Bottom + Px(12);

        var choosing = !_asked && (!IsWarning || _asking);
        _lines.Visible = Several;
        if (Several) { FillLines(choosing); _lines.Location = new Point(Px(84), y); y = _lines.Bottom + Px(12); }

        // Not read back from Visible, which is false for everything until the window itself is showing.
        var counting = _group.NextClose is not null && (!_asked || HasCountdown);
        _countdown.Visible = counting;
        if (counting) { _countdown.Location = new Point(Px(84), y); y = _countdown.Bottom + Px(14); }

        _howLong.Visible = _minutes.Visible = choosing;
        if (choosing)
        {
            _howLong.Location = new Point(Px(84), y);
            _minutes.Location = new Point(Px(84), _howLong.Bottom + Px(6));
            y = _minutes.Bottom + Px(12);
        }

        var answered = _result.Text.Length > 0;
        _result.Visible = answered;
        if (answered) { _result.Location = new Point(Px(84), y); y = _result.Bottom + Px(12); }

        if (_asked)
        {
            var ok = AddButton("OK", FlatButton.Kind.Primary);
            ok.Click += (_, _) => Close();
            AcceptButton = ok;
        }
        else if (IsWarning)
        {
            if (_asking)
            {
                var send = AddButton("Send", FlatButton.Kind.Primary);
                send.Click += async (_, _) => await AskAsync();
                AddParentIsHere();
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
            var ok = AddButton(!HasCountdown ? "OK" : Several ? "Close them" : "OK, close it", FlatButton.Kind.Secondary);
            ok.Click += async (_, _) => { if (HasCountdown) await CloseNowAsync(); Close(); };
            AddParentIsHere();
            var ask = AddButton("Ask a parent", FlatButton.Kind.Primary);
            ask.Click += async (_, _) => await AskAsync();
            AcceptButton = ask;
        }

        _buttons.FitTo(Px(DialogWidth));
        ClientSize = new Size(Px(DialogWidth), Math.Max(y, _badge.Bottom + Px(16)) + Px(8) + _strip.Height + _buttons.Height + Px(2));
        ResumeLayout();
    }

    private void AddParentIsHere()
    {
        var parent = AddButton("Parent is here", FlatButton.Kind.Secondary, Theme.Glyph.Lock);
        parent.Click += async (_, _) => await ParentAllowAsync();
    }

    private FlatButton AddButton(string text, FlatButton.Kind kind, string? glyph = null)
    {
        var b = new FlatButton(text, kind, glyph);
        _buttons.Add(b);
        return b;
    }

    /// <summary>One line for each app: its name, what is happening to it and, while choosing, a tick.</summary>
    private void FillLines(bool choosing)
    {
        var top = _lines.AutoScrollPosition.Y;
        _lines.SuspendLayout();
        foreach (var old in _lines.Controls.Cast<Control>().ToList()) old.Dispose();
        _states.Clear();
        var now = DateTimeOffset.Now;
        var rowHeight = Math.Max(Px(26), _title.Font.Height + Px(4));
        var width = _lines.Width - (_group.Items.Count > LinesShown ? SystemInformation.VerticalScrollBarWidth : 0);
        // Two lines where the longest state there can be, which changes every second, needs them.
        var stateWidth = Px(140);
        if (HasCountdown) rowHeight = Math.Max(rowHeight, TextRenderer.MeasureText($"closes in {PcTimeRequests.Left(28)}", Theme.Body, new Size(stateWidth, 0), TextFormatFlags.WordBreak).Height + Px(2));
        var y = 0;
        foreach (var item in _group.Items)
        {
            var state = new Label
            {
                AutoSize = false, Font = Theme.Body, ForeColor = Theme.TextSecondary, TextAlign = ContentAlignment.MiddleRight,
                Size = new Size(stateWidth, rowHeight), Location = new Point(width - stateWidth, y), Text = StateOf(item, now),
            };
            Control name;
            if (choosing && !item.Asked)
            {
                var tick = new CheckBox { Checked = !_unticked.Contains(item.RuleId), Cursor = Cursors.Hand };
                tick.CheckedChanged += (_, _) =>
                {
                    if (tick.Checked) _unticked.Remove(item.RuleId); else _unticked.Add(item.RuleId);
                };
                name = tick;
            }
            else name = new Label { TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            name.AutoSize = false;
            name.Font = Theme.BodyBold;
            name.ForeColor = Theme.Text;
            name.Text = item.Name.Replace("&", "&&");
            name.Bounds = new Rectangle(0, y, width - stateWidth - Px(4), rowHeight);
            if (name is CheckBox box) box.AutoEllipsis = true;
            _lines.Controls.Add(name);
            _lines.Controls.Add(state);
            _states.Add((item.RuleId, state));
            y += rowHeight;
        }
        _lines.Height = rowHeight * Math.Min(LinesShown, _group.Items.Count);
        _lines.ResumeLayout();
        _lines.AutoScrollPosition = new Point(0, -top);
    }

    private static string StateOf(NoticeItem item, DateTimeOffset now) => item.Asked ? "asked" : NoticeGroup.State(item, now);

    private void UpdateCountdown()
    {
        var now = DateTimeOffset.Now;
        var title = Several ? _group.Title(now) : NoticeText.Title(_group.Items[0], now);
        if (_title.Text != title) _title.Text = title;
        if (Several)
            foreach (var (ruleId, label) in _states)
                if (_group.Items.FirstOrDefault(i => i.RuleId == ruleId) is { } item) label.Text = StateOf(item, now);
        if (_closesAt is not { } at) return;
        var total = (at - _warnedAt).TotalSeconds;
        var left = (at - now).TotalSeconds;
        _countdown.Fraction = total <= 0 ? 0 : Math.Clamp(left / total, 0, 1);
        if (left <= 0) _tick.Stop();
    }

    private async Task CloseNowAsync()
    {
        foreach (var item in _group.Items.Where(i => i.Kind == NoticeKind.Countdown).ToList())
            await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.CloseNow, RuleId = item.RuleId, ItemName = item.Name });
    }

    /// <summary>The ticked items, as they are at this moment: something that joins later isn't part of the choice.</summary>
    private List<NoticeItem> Chosen() =>
        Several ? _group.Items.Where(i => !i.Asked && !_unticked.Contains(i.RuleId)).ToList() : _group.Items.ToList();

    private void Say(string problem)
    {
        _result.ForeColor = Theme.Stop;
        _result.Text = problem;
        Rebuild();
    }

    private async Task AskAsync()
    {
        if (_example)
        {
            ShowExample("This would ask you for more time, on this PC and on your phone if you connect one. Nothing was sent, as this is only an example.");
            return;
        }
        var minutes = Minutes;
        var chosen = Chosen();
        if (chosen.Count == 0) { Say("Tick at least one first."); return; }
        var before = _group.Items.Select(i => i.RuleId).ToList();
        var ids = chosen.Select(i => i.RuleId).ToList();
        var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.AskForTime, RuleIds = ids, Minutes = minutes });
        if (IsDisposed) return;
        if (response.Ok)
        {
            _group.MarkAsked(ids);
            _asked = _group.Items.All(i => before.Contains(i.RuleId)); // Something may have joined while it was sent.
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

    private void ShowExample(string text)
    {
        _result.ForeColor = Theme.Ok;
        _result.Text = text;
        Rebuild();
    }

    private async Task ParentAllowAsync()
    {
        if (_example)
        {
            ShowExample("You would type your PIN here to allow it for that long. Nothing was changed, as this is only an example.");
            return;
        }
        string? error = null;
        var minutes = Minutes;
        var chosen = Chosen();
        if (chosen.Count == 0) { Say("Tick at least one first."); return; }
        if (chosen.Count > MostToAllow) { Say($"Tick {MostToAllow} or fewer to allow them here."); return; }
        var before = _group.Items.Select(i => i.RuleId).ToList();
        var what = $"This allows {(chosen.Count == 1 ? "" : $"{chosen.Count} things ")}for {AskLabel(minutes)}: {string.Join(", ", chosen.Select(i => i.Name.Length <= 40 ? i.Name : i.Name[..39] + "…"))}.";
        while (true)
        {
            using var prompt = new PinPromptDialog(what, error);
            _promptOpen = true;
            var answer = prompt.ShowDialog(this);
            _promptOpen = false;
            if (answer != DialogResult.OK)
            {
                if (_group.Items.Count == 0) Close();
                return;
            }
            var response = await PipeClient.SendAsync(new IpcRequest
            {
                Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem,
                RuleIds = chosen.Select(i => i.RuleId).ToList(), Minutes = minutes, Pin = prompt.Pin, AfterItsTime = true,
            });
            if (response.Ok)
            {
                _group.Remove(before);
                if (_group.Items.Count == 0) Close();
                else ShowGroup(); // Something joined while the PIN was typed.
                Toast.Pop($"{Asks.Names(chosen.Select(i => i.Name))} {(chosen.Count == 1 ? "is" : "are")} allowed", $"For {AskLabel(minutes)} more.");
                return;
            }
            error = response.Error;
        }
    }

    private static string AskLabel(int minutes) => minutes switch { 60 => "1 hour", _ => $"{minutes} minutes" };
}

/// <summary>A thin amber bar that shrinks as the close time gets nearer.</summary>
internal sealed class CountdownBar : DrawnControl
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
