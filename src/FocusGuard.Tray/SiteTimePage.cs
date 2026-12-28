using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The Parent panel's Website limits page: the most time a day for particular websites.</summary>
internal sealed class SiteTimePage : UserControl
{
    private const int Same = -2;
    private static readonly (string, int)[] Limits = { ("No limit", 0), ("30m", 30), ("1h", 60), ("1h 30m", 90), ("2h", 120), ("3h", 180) };
    private static readonly (string, int)[] WeekendLimits = { ("Same", Same), ("No limit", 0), ("1h", 60), ("2h", 120), ("3h", 180), ("4h", 240) };

    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;
    private readonly TextBox _site = new() { Font = Theme.Body, MaxLength = 250, AccessibleName = "Website", PlaceholderText = "Type a website, e.g. youtube.com" };
    private readonly LimitChooser _days = new("Most time on a school day", "School days", "The most time this website can be used on a school day.", Limits);
    private readonly LimitChooser _weekend = new("Most time on Saturdays and Sundays", "Weekends", "The most time this website can be used on a Saturday or Sunday.", WeekendLimits);
    private readonly Label _what = Theme.Label("Add a limit", Theme.CardTitle);
    private readonly FlatButton _save = new("Add limit", FlatButton.Kind.Primary) { Margin = PxPad(0, 0, 8, 0) };
    private readonly FlatButton _cancel = new("Cancel") { Visible = false, Margin = Padding.Empty };
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
    private readonly PlanPage.ScrollingPage _layout;
    /// <summary>The limit being changed, or null while a new one is being added.</summary>
    private SiteLimit? _changing;
    private string _shown = "?";

    /// <summary>A limit was saved or removed, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    public SiteTimePage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        (_ask, _say) = (ask, say);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var about = Theme.Label("The most time your child can spend on a website each day. When it’s used up, the website closes until the next day. Only the website they’re looking at counts, or one playing in the background.", Theme.Body, Theme.TextSecondary);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = PxPad(3, 4, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _save, _cancel });
        _days.Minutes = 60;
        _site.Margin = PxPad(3, 4, 0, 12);
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => Change(null);
        _site.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SaveAsync(); } };

        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout = PlanPage.Of(PlanPage.Head("Website limits", about),
            PlanPage.CardOf(_what, Theme.Label("Website", Theme.Body, Theme.TextSecondary), new FieldFrame(_site, 320), _days, _weekend, buttons), PlanPage.CardOf(_list));
        _layout.Resize += (_, _) =>
        {
            about.MaximumSize = new Size(Math.Max(Px(200), _layout.ClientSize.Width - Px(12)), 0);
            foreach (var line in _lines) line.MaximumSize = RoomForWords;
        };
        Controls.Add(_layout);
        ShowLimits(new(), new());
    }

    /// <summary>The words about each limit, beside its two buttons. Without a width of their own the list would be too short once they take two lines.</summary>
    private readonly List<Label> _lines = new();
    private Size RoomForWords => new(Math.Max(Px(120), _layout.ClientSize.Width - Px(32 + 6 + 16) - Px(200)), 0);

    public void ShowStatus(StatusInfo status) => ShowLimits(status.SiteLimits, status.SiteLimitsToday);

    private void ShowLimits(List<SiteLimit> limits, List<SiteLimitToday> today)
    {
        var shown = string.Join("|", limits) + string.Join("|", today.Select(t => t.Site + t.UsedSeconds / 60 + t.LimitMinutes));
        if (_shown == shown) return; // The status comes every few seconds.
        _shown = shown;
        if (_changing is { } open && limits.All(l => l.Site != open.Site)) Change(null);
        _list.SuspendLayout();
        foreach (var old in _list.Controls.Cast<Control>().ToList()) old.Dispose();
        _lines.Clear();
        _list.RowStyles.Clear();
        _list.RowCount = 0;
        void Row(Control control) { _list.RowStyles.Add(new RowStyle(SizeType.AutoSize)); _list.Controls.Add(control, 0, _list.RowCount++); }
        Row(Theme.Label(limits.Count == 0 ? "No limits yet" : "Your limits", Theme.CardTitle));
        if (limits.Count == 0) Row(Theme.Label("Add the first one above.", Theme.Body, Theme.TextSecondary));
        foreach (var limit in limits) Row(RowOf(limit, today.FirstOrDefault(t => t.Site == limit.Site)));
        _list.ResumeLayout();
    }

    private Control RowOf(SiteLimit limit, SiteLimitToday? today)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 1, BackColor = Theme.CardBg, Margin = PxPad(0, 4, 0, 6) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var text = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        text.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Line(string words, Font font, Color colour)
        {
            var line = Theme.Label(words, font, colour);
            line.UseMnemonic = false;
            line.MaximumSize = RoomForWords;
            text.Controls.Add(line);
            _lines.Add(line);
        }
        Line(limit.Name, Theme.BodyBold, Theme.Text);
        Line(Times(limit), Theme.Body, Theme.TextSecondary);
        if (today is not null)
        {
            var used = today is { LimitMinutes: { } most } ? $"{Format.Minutes(Math.Min(most, today.UsedSeconds / 60))} of {Format.Minutes(most)} used today" : $"{Format.Minutes(today.UsedSeconds / 60)} used today";
            Line(used, Theme.Body, today.LeftMinutes == 0 ? Theme.Warn : Theme.TextSecondary);
        }
        var change = new FlatButton("Change") { AccessibleName = $"Change {limit.Name}", Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 8, 0) };
        change.Click += (_, _) => Change(limit);
        var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { AccessibleName = $"Remove {limit.Name}", Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        remove.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.RemoveSiteLimit, SiteLimit = limit }, $"{limit.Name} has no limit now.");
        row.Controls.Add(text, 0, 0);
        row.Controls.Add(change, 1, 0);
        row.Controls.Add(remove, 2, 0);
        return row;
    }

    /// <summary>"1h every day", or "1h on school days, 2h at weekends".</summary>
    private static string Times(SiteLimit limit)
    {
        static string Say(int? minutes) => minutes is { } most and > 0 ? Format.Minutes(most) : "no limit";
        var (days, weekend) = (Say(limit.DailyLimitMinutes), Say(limit.WeekendLimitMinutes ?? limit.DailyLimitMinutes));
        if (days == weekend) return $"{days} every day";
        var both = $"{days} on school days, {weekend} at weekends";
        return char.ToUpper(both[0]) + both[1..];
    }

    /// <summary>Puts a limit in the boxes to change it, or empties them for a new one.</summary>
    private void Change(SiteLimit? limit)
    {
        _changing = limit;
        _what.Text = limit is null ? "Add a limit" : "Change the limit";
        _site.Text = limit is null ? "" : SiteNames.Display(limit.Site);
        _site.ReadOnly = limit is not null; // Another website is another limit.
        _days.Minutes = limit is null ? 60 : limit.DailyLimitMinutes ?? 0;
        _weekend.Minutes = limit?.WeekendLimitMinutes ?? Same;
        _save.SetText(limit is null ? "Add limit" : "Save changes");
        _cancel.Visible = limit is not null;
        if (limit is not null) _layout.AutoScrollPosition = Point.Empty;
    }

    private async Task SaveAsync()
    {
        if (!_save.Enabled) return;
        var limit = new SiteLimit
        {
            Site = _changing?.Site ?? _site.Text, DailyLimitMinutes = _days.Minutes > 0 ? _days.Minutes : null,
            WeekendLimitMinutes = _weekend.Minutes == Same ? null : _weekend.Minutes,
        };
        _save.Enabled = false;
        var ok = await SendAsync(new IpcRequest { Command = IpcCommands.SetSiteLimit, SiteLimit = limit }, _changing is { } changed ? $"The limit for {changed.Name} is saved." : "The limit is added. It counts from now.");
        if (IsDisposed) return;
        _save.Enabled = true;
        if (ok) Change(null);
    }

    private async Task<bool> SendAsync(IpcRequest request, string done)
    {
        var response = await _ask(request);
        if (IsDisposed) return false;
        _say(response.Ok, response.Ok ? done : response.Error);
        if (response is { Ok: true, Status: { } status }) Saved?.Invoke(this, status);
        return response.Ok;
    }
}

/// <summary>A page of cards that are as tall as what is in them, and that scrolls when they don't all fit.</summary>
internal static class PlanPage
{
    public static Control Head(string title, Label about)
    {
        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = PxPad(0, 0, 0, 10) };
        head.Controls.Add(new Label { Text = title, Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 0, 0, 2) });
        head.Controls.Add(about);
        return head;
    }

    public static Card CardOf(params Control[] rows)
    {
        var card = new Card { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var inside = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = rows.Length, BackColor = Theme.CardBg, Margin = Padding.Empty };
        inside.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < rows.Length; i++)
        {
            inside.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            inside.Controls.Add(rows[i], 0, i);
        }
        card.Controls.Add(inside);
        return card;
    }

    public static ScrollingPage Of(params Control[] cards)
    {
        var rows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = cards.Length, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < cards.Length; i++)
        {
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            cards[i].Dock = DockStyle.Fill;
            rows.Controls.Add(cards[i], 0, i);
        }
        var page = new ScrollingPage { Dock = DockStyle.Fill, BackColor = Theme.WindowBg };
        page.Controls.Add(rows);
        // Words that take another line make the cards taller while Windows is still placing them, so it measures the page again afterwards.
        rows.SizeChanged += (_, _) => { if (page.IsHandleCreated) page.BeginInvoke(() => { if (!page.IsDisposed) page.PerformLayout(); }); };
        return page;
    }

    /// <summary>Scrolls up and down when what is in it is taller than the page, and never sideways.</summary>
    internal sealed class ScrollingPage : Panel
    {
        public ScrollingPage()
        {
            HorizontalScroll.Maximum = 0; // The same as on PageRows: without this the room the scroll bar takes adds a sideways one.
            HorizontalScroll.Enabled = false;
            HorizontalScroll.Visible = false;
            AutoScroll = true;
        }

        /// <summary>Always as wide as the room there is. Left to itself, Windows keeps the width from before the window was made narrower.</summary>
        public override Rectangle DisplayRectangle => new(0, base.DisplayRectangle.Y, ClientSize.Width, base.DisplayRectangle.Height);
    }
}
