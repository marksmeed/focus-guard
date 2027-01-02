using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// What clicking the icon by the clock opens: the child's day, with a way in for a parent. It needs no PIN, so it only shows
/// <see cref="StatusInfo.Day"/>, never the rest of the status.
/// </summary>
internal sealed class DayWindow : ChromeForm
{
    private readonly Label _name = new() { AutoSize = true, Font = Theme.DialogTitle, ForeColor = Color.White, BackColor = Theme.Accent, UseMnemonic = false };
    private readonly Label _date = new() { AutoSize = true, Font = Theme.Hint, ForeColor = Color.White, BackColor = Theme.Accent };
    private readonly GlyphBadge _badge = new(54) { BackColor = Theme.CardBg };
    private readonly Label _title = Theme.Label("", Theme.DialogTitle);
    private readonly Label _detail = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly GroupRows _groups = new() { Dock = DockStyle.Top };
    private readonly ComingRows _coming = new() { Dock = DockStyle.Top };
    private readonly Label _sees = new() { AutoSize = false, Dock = DockStyle.Fill, Font = Theme.Hint, ForeColor = Theme.TextSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Panel _header, _footer, _page, _askBelow;
    private readonly Card _mode, _left, _right;
    private readonly FlatButton _ask = new("Ask for more time", FlatButton.Kind.Primary) { Dock = DockStyle.Fill };
    /// <summary>Holds that button under the time left, while the page is wide.</summary>
    private readonly Panel _askBeside = new() { Dock = DockStyle.Bottom, Height = Px(50), BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 4), Visible = false };
    private readonly HomeworkCardView _homework;
    private readonly RewardView _reward;
    /// <summary>Which child's homework is showing, when more than one uses this account. It says nothing about the rules.</summary>
    private readonly Panel _who = new() { Size = PxSize(740, 34), BackColor = Theme.WindowBg, Visible = false };
    private readonly Segmented _children = new() { FitWords = true, Location = PxPoint(82, 0), AccessibleName = "Whose homework" };
    private string _child = LastChild();
    private readonly Card _lessons = new() { Padding = PxPad(18, 14, 18, 10), Visible = false };
    private readonly LessonRows _lessonRows = new() { Dock = DockStyle.Top };
    private readonly Label _lessonsFrom = new() { AutoSize = true, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, Anchor = AnchorStyles.Right, Margin = Padding.Empty, UseMnemonic = false };
    /// <summary>Why today has no lessons, beside the heading, when the next two school days show instead.</summary>
    private readonly Label _lessonsNote = new() { Dock = DockStyle.Fill, Font = Theme.Body, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, TextAlign = ContentAlignment.MiddleLeft, Margin = PxPad(8, 0, 8, 0), AutoEllipsis = true, UseMnemonic = false };
    private bool _wide, _fitLater;
    private StatusInfo? _status;
    private string _shown = "";

    /// <param name="signIn">Opens the parent PIN box, then the Parent panel.</param>
    /// <param name="ask">Shows what more time can be asked for, below the button.</param>
    /// <param name="startReward">Starts the extra time the child earned.</param>
    public DayWindow(Func<Task> signIn, Action<Control> ask, Func<Task> startReward, HomeworkActions homework)
    {
        _reward = new RewardView(startReward) { Visible = false };
        _homework = new HomeworkCardView(homework);
        Text = "FocusCollie – Your day";
        Icon = SystemIcons.Shield;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.WindowBg;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        _header = new Panel { Dock = DockStyle.Top, Height = Px(62), BackColor = Theme.Accent };
        var shield = new Label { Text = Theme.Mark is null ? Theme.Glyph.Shield : "", Image = Theme.Mark is { } mark ? new Bitmap(mark, PxSize(34, 34)) : null, ImageAlign = ContentAlignment.MiddleCenter, Font = Theme.Icon(18f), ForeColor = Color.White, BackColor = Theme.Accent, AutoSize = false, Size = PxSize(44, 62), Location = PxPoint(14, 0), TextAlign = ContentAlignment.MiddleCenter };
        _name.Location = PxPoint(60, 9);
        _date.Location = PxPoint(62, 35);
        var close = new CaptionButton(CaptionButton.Close, Theme.Accent, Color.White);
        var minimise = new CaptionButton(CaptionButton.Minimise, Theme.Accent, Color.White);
        close.Click += (_, _) => Close();
        minimise.Click += (_, _) => WindowState = FormWindowState.Minimized;
        var parent = new FlatButton("Parent sign-in", FlatButton.Kind.Secondary, Theme.Glyph.Lock) { Margin = PxPad(0, 14, 10, 0) };
        parent.Click += async (_, _) => await signIn();
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.Accent };
        right.Controls.AddRange(new Control[] { parent, minimise, close });
        _header.Controls.AddRange(new Control[] { right, shield, _name, _date });

        _mode = new Card { Height = Px(92) };
        _badge.Location = PxPoint(18, 19);
        var now = Theme.Label("Right now", Theme.Hint, Theme.TextSecondary);
        now.Location = PxPoint(86, 12);
        _title.Location = PxPoint(86, 29);
        _detail.Location = PxPoint(86, 57);
        _title.UseMnemonic = _detail.UseMnemonic = false;
        _mode.Controls.AddRange(new Control[] { _badge, now, _title, _detail });

        _left = CardOf("Time left today", _groups);
        _right = CardOf("Coming up", _coming);
        _left.Controls.Add(_askBeside);

        var schoolFor = Theme.Label("School for", Theme.Body, Theme.TextSecondary);
        schoolFor.Location = PxPoint(2, 7);
        _who.Controls.AddRange(new Control[] { schoolFor, _children });
        _children.SelectionChanged += (_, _) => Choose(_children.SelectedValue as string ?? "");

        var lessonsHead = new TableLayoutPanel { Dock = DockStyle.Top, Height = Px(28), ColumnCount = 3, RowCount = 1, BackColor = Theme.CardBg };
        lessonsHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        lessonsHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lessonsHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        lessonsHead.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lessonsHead.Controls.Add(new Label { Text = "Lessons", AutoSize = true, Font = Theme.CardTitle, ForeColor = Theme.Text, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left, Margin = Padding.Empty }, 0, 0);
        lessonsHead.Controls.Add(_lessonsNote, 1, 0);
        lessonsHead.Controls.Add(_lessonsFrom, 2, 0);
        _lessons.Controls.Add(_lessonRows);
        _lessons.Controls.Add(lessonsHead);

        // Arrange() puts these where they go.
        _page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, Padding = PxPad(20, 20, 20, 16), AutoScroll = true };
        _page.Controls.AddRange(new Control[] { _mode, _who, _reward, _homework, _lessons, _left, _right });

        _footer = new Panel { Dock = DockStyle.Bottom, Height = Px(60), BackColor = Theme.NavBg, Padding = PxPad(20, 12, 20, 12) };
        _askBelow = new Panel { Dock = DockStyle.Right, Width = _ask.Width, BackColor = Theme.NavBg };
        _ask.Click += (_, _) => ask(_ask);
        _askBelow.Controls.Add(_ask);
        _footer.Controls.Add(_sees);
        _footer.Controls.Add(_askBelow);

        Controls.Add(_page);
        Controls.Add(_footer);
        Controls.Add(_header);
        ClientSize = PxSize(Narrow, 520);
        DragFrom(_header, shield, _name, _date, _page, _mode);
        Load += (_, _) => { _homework.Start(); Redraw(_status); CenterToScreen(); };
        SizeChanged += (_, _) =>
        {
            if (!_fitLater || WindowState == FormWindowState.Minimized) return;
            _fitLater = false;
            BeginInvoke(Fit);
        };
    }

    private static Card CardOf(string title, Control rows)
    {
        var card = new Card { Padding = PxPad(18, 14, 18, 10) };
        // Scrolls on its own when a family has many groups, or the screen is small.
        var room = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CardBg };
        room.Controls.Add(rows);
        card.Controls.Add(room);
        card.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = Px(28), Font = Theme.CardTitle, ForeColor = Theme.Text, BackColor = Theme.CardBg });
        return card;
    }

    /// <summary>Shows how things stand. Null when FocusGuard isn't answering.</summary>
    public void ShowStatus(StatusInfo? status)
    {
        _status = status;
        var day = status?.Day ?? new DaySummary { Kind = "Off", Title = "Your day can’t be shown right now", Detail = "Try again in a minute." };
        var child = status is null ? null : FirstLook.Child(status);
        var all = status?.HomeworkToDo;
        var children = all?.Children ?? new();
        // With two children on the account, its name is only one of them.
        var name = child is null || children.Count > 1 ? "Today" : $"{FirstLook.Whose(child)} day";
        var date = DateTime.Now.ToString("dddd d MMMM, HH:mm", System.Globalization.CultureInfo.GetCultureInfo("en-GB"));
        if (_date.Text != date) _date.Text = date;
        // The status comes every few seconds: only redraw what has changed.
        if (children.Count > 0 && children.All(c => c.Id != _child)) _child = children[0].Id;
        // One child on their own has everything there is, also when the other was removed.
        var card = children.Count > 1 ? all?.For(_child) : all;
        var shown = name + _child + string.Join("|", children.Select(c => c.Id + c.Name)) + Ipc.Serialize(day) + (card is null ? "" : Ipc.Serialize(card) + ChildHomework.CheckedText(card, DateTimeOffset.Now));
        if (_shown == shown) return;
        _shown = shown;
        _name.Text = name;
        var (glyph, tint, circle) = day.Kind switch
        {
            "HomeworkMode" => (Theme.Glyph.Book, Theme.Accent, Theme.AccentLight),
            "FreeTime" => (Theme.Glyph.Party, Theme.Accent, Theme.AccentLight),
            "Learning" => (Theme.Glyph.Search, Theme.Accent, Theme.AccentLight),
            _ => (Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight),
        };
        _badge.Set(glyph, tint, circle);
        _title.Text = day.Title;
        _detail.Text = day.Detail;
        _groups.Set(day.Groups.Concat(day.Websites.Select(AsRow)).ToList(), day.Note);
        _reward.Set(day.Reward);
        _reward.Visible = day.Reward is not null;
        _coming.Set(day.Coming);
        _who.Visible = children.Count > 1;
        _children.SetNames(children.Select(c => (c.Name, (object)c.Id)).ToList(), children.FindIndex(c => c.Id == _child), Px(740) - _children.Left - SystemInformation.VerticalScrollBarWidth);
        _homework.Set(card, children.Count > 1 ? _child : all?.OnlyChild?.Id ?? "");
        _lessonRows.Set(card?.Lessons ?? new());
        _lessons.Visible = _lessonRows.Any;
        _lessonsNote.Text = _lessonRows.Note ?? "";
        _lessonsFrom.Text = string.Join(", ", card?.Lessons.Select(l => l.From) ?? Array.Empty<string>());
        _sees.Text = day.ParentSees;
        _ask.Enabled = status?.Enabled == true;
        if (IsHandleCreated) Fit();
    }

    /// <summary>A website's own limit, as a row among the app groups.</summary>
    private static DayGroup AsRow(SiteLimitToday site) =>
        new(SiteLimit.UsageKey(site.Site), site.Name, site.LeftMinutes > 0, site.LeftMinutes > 0 ? "Website" : "Used up for today", site.LeftMinutes, site.LimitMinutes);

    /// <summary>Shows one child's homework.</summary>
    public void Choose(string child)
    {
        _child = child;
        KeepChild(child);
        Redraw(_status);
    }

    /// <summary>With the sign-ins, so it goes when they do.</summary>
    public const string ChildFileName = "child.txt";
    private static readonly string ChildFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard", "Homework", ChildFileName);

    private static string LastChild()
    {
        try { return File.Exists(ChildFile) ? File.ReadAllText(ChildFile).Trim() : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static void KeepChild(string id)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ChildFile)!);
            File.WriteAllText(ChildFile, id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // It starts with the first child next time.
    }

    /// <summary>Shows it again although nothing changed, so a button that said it was busy is ready again.</summary>
    public void Redraw(StatusInfo? status)
    {
        _shown = "";
        ShowStatus(status);
    }

    /// <summary>How wide the page is in one column, and with the homework beside the time left.</summary>
    private const int Narrow = 780, Wide = 1080, Side = 364;
    private const int Gap = 12;

    private int S(int size) => Px(size);

    /// <summary>As tall as what is in it, as far as the screen has room.</summary>
    private void Fit()
    {
        // A minimised window has no size to go by.
        if (WindowState == FormWindowState.Minimized) { _fitLater = true; return; }
        var most = Screen.FromControl(this).WorkingArea;
        SuspendLayout();
        _page.SuspendLayout();
        // Without homework there is nothing for the left side.
        SetWide(_homework.Shown && most.Width >= S(Wide));
        var width = S(_wide ? Wide : Narrow);
        var around = _header.Height + _footer.Height;
        var inside = width - _page.Padding.Horizontal;
        var places = Arrange(inside, most.Height - around, out var tall);
        // The scroll bar takes some of the width, which can put a line of text on two.
        if (around + tall > most.Height) places = Arrange(inside - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi), most.Height - around, out tall);
        var middle = Left + Width / 2;
        var wider = ClientSize.Width != width;
        ClientSize = new Size(width, Math.Min(around + tall, most.Height));
        ResumeLayout(true);
        _page.AutoScrollMinSize = around + tall > most.Height ? new Size(0, tall) : Size.Empty;
        var scrolled = _page.AutoScrollPosition;
        foreach (var (control, place) in places) control.Bounds = place with { X = place.X + scrolled.X, Y = place.Y + scrolled.Y };
        _page.ResumeLayout(true);
        if (wider) Left = Math.Clamp(middle - Width / 2, most.Left, Math.Max(most.Left, most.Right - Width));
        if (Bottom > most.Bottom) Top = Math.Max(most.Top, most.Bottom - Height);
    }

    private void SetWide(bool wide)
    {
        // Next to what is happening now, unless there are too many names for that.
        var beside = wide && _children.Right <= S(460);
        if (beside != (_who.Parent == _mode))
        {
            (beside ? (Control)_mode : _page).Controls.Add(_who);
            _who.BackColor = beside ? Theme.CardBg : Theme.WindowBg;
        }
        if (wide == _wide) return;
        _wide = wide;
        (wide ? _askBeside : _askBelow).Controls.Add(_ask);
        _askBeside.Visible = wide;
        _askBelow.Visible = !wide;
        // Only a line of text is left in it.
        _footer.Padding = new Padding(S(20), S(wide ? 4 : 12), S(20), S(wide ? 4 : 12));
        _footer.Height = S(wide ? 36 : 60);
    }

    /// <summary>Where everything goes on the page.</summary>
    /// <param name="width">What there is between the page's edges.</param>
    /// <param name="room">The tallest the page can be without scrolling.</param>
    /// <param name="tall">How tall the page is. It scrolls when that is more than there is room for.</param>
    private List<(Control Control, Rectangle Place)> Arrange(int width, int room, out int tall)
    {
        var places = new List<(Control, Rectangle)>();
        var (x, y, gap) = (_page.Padding.Left, _page.Padding.Top, S(Gap));
        var children = _children.Count > 1;
        var beside = children && _who.Parent == _mode;

        var words = width - _detail.Left - S(16);
        if (beside) words -= _children.Right + S(32);
        _detail.MaximumSize = _title.MaximumSize = new Size(Math.Max(100, words), 0);
        _detail.Top = _title.Bottom + S(2);
        var mode = Math.Max(S(92), _detail.Bottom + S(14));
        if (beside) _who.SetBounds(width - S(18) - _children.Right, (mode - S(34)) / 2, _children.Right, S(34));
        places.Add((_mode, new(x, y, width, mode)));
        y += mode + gap;
        if (children && !beside)
        {
            places.Add((_who, new(x, y, width, S(34))));
            y += S(34) + gap;
        }

        if (_reward.Card is not null)
        {
            var reward = _reward.HeightAt(width);
            places.Add((_reward, new(x, y, width, reward)));
            y += reward + gap;
        }

        // What a card has besides its rows.
        var around = S(28) + _left.Padding.Vertical + S(4);
        var lessons = _lessonRows.Any ? around + _lessonRows.Height : 0;
        var above = lessons > 0 ? lessons + gap : 0;
        var left = room - y - _page.Padding.Bottom;
        if (_wide)
        {
            var side = S(Side);
            var main = width - side - gap;
            var ask = _askBeside.Height;
            var coming = around + _coming.HeightAt(side - _right.Padding.Horizontal);
            var comingLeast = Math.Min(coming, around + S(50));
            var time = around + ask + _groups.HeightAt(side - _left.Padding.Horizontal);
            var timeLeast = Math.Min(time, around + ask + S(128));
            // On a small screen the lists in the cards scroll first, then the page.
            var all = Math.Max(_homework.Wanted + above, time + gap + coming);
            var least = Math.Max(_homework.Least + above, timeLeast + gap + comingLeast);
            var body = Math.Clamp(left, least, all);
            var homework = lessons > 0 ? Math.Min(_homework.Wanted, body - above) : body;
            time = Math.Min(time, body - gap - comingLeast);
            places.Add((_homework, new(x, y, main, homework)));
            // Both sides end on the same line.
            if (lessons > 0) places.Add((_lessons, new(x, y + homework + gap, main, body - homework - gap)));
            places.Add((_left, new(x + main + gap, y, side, time)));
            places.Add((_right, new(x + main + gap, y + time + gap, side, body - time - gap)));
            tall = y + body + _page.Padding.Bottom;
            return places;
        }

        var first = (width - gap) * 57 / 100;
        var second = width - gap - first;
        var rows = Math.Max(S(150), Math.Max(_groups.HeightAt(first - _left.Padding.Horizontal), _coming.HeightAt(second - _right.Padding.Horizontal)));
        var cards = around + rows;
        if (_homework.Shown)
        {
            // It scrolls when there is more than the screen has room for. On a small screen the cards below scroll first.
            var free = left - above - gap - cards;
            // With lessons on it as well, the whole page scrolls.
            var least = lessons > 0 ? _homework.Comfortable : Math.Min(_homework.Comfortable, Math.Max(_homework.Least, free + rows - S(150)));
            var homework = Math.Clamp(free, least, _homework.Wanted);
            places.Add((_homework, new(x, y, width, homework)));
            y += homework + gap;
            if (lessons > 0) places.Add((_lessons, new(x, y, width, lessons)));
            y += above;
        }
        if (lessons == 0) cards = Math.Clamp(room - y - _page.Padding.Bottom, Math.Min(cards, around + S(64)), cards);
        places.Add((_left, new(x, y, first, cards)));
        places.Add((_right, new(x + first + gap, y, second, cards)));
        tall = y + cards + _page.Padding.Bottom;
        return places;
    }

    /// <summary>Rows drawn as one control, so they don't flicker. It is as tall as its rows.</summary>
    private abstract class Rows : DrawnControl
    {
        protected Rows()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.CardBg;
            Font = Theme.Body;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected int S(int size) => Px(size);
        protected const TextFormatFlags Line = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        protected const TextFormatFlags Wrap = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

        /// <summary>How tall its rows are when it is this wide.</summary>
        public abstract int HeightAt(int width);

        protected void Changed()
        {
            Resized();
            Invalidate();
        }

        private void Resized()
        {
            var needed = HeightAt(Width);
            if (Height != needed) Height = needed;
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Resized(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Changed(); }

        protected void Separator(Graphics g, int y)
        {
            using var pen = new Pen(Theme.NavBg);
            g.DrawLine(pen, 0, y, Width, y);
        }
    }

    private sealed class GroupRows : Rows
    {
        private List<DayGroup> _list = new();
        private string? _note;

        public void Set(List<DayGroup> groups, string? note)
        {
            (_list, _note) = (groups, note);
            AccessibleName = groups.Count == 0 ? "No app groups have set times"
                : string.Join(". ", groups.Select(g => $"{g.Name}: {g.When}, {TimeLeft(g)}").Append(note).OfType<string>());
            Changed();
        }

        private static string TimeLeft(DayGroup g) => g is { LeftMinutes: { } left, LimitMinutes: { } limit } ? $"{Format.Minutes(left)} left of {Format.Minutes(limit)}" : "No daily limit";

        public override int HeightAt(int width) => S(64) * Math.Max(1, _list.Count) + (_note is null ? 0 : S(30));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_list.Count == 0)
            {
                TextRenderer.DrawText(g, "No app groups have set times.", Font, new Rectangle(0, S(8), Width, S(40)), Theme.TextSecondary, Wrap);
                return;
            }
            var bar = Math.Min(S(150), Width * 2 / 5);
            for (var i = 0; i < _list.Count; i++)
            {
                var (group, y) = (_list[i], i * S(64));
                if (i > 0) Separator(g, y);
                var text = Width - bar - S(12);
                TextRenderer.DrawText(g, group.Name, Theme.BodyBold, new Rectangle(0, y + S(8), text, S(22)), Theme.Text, Line);
                var (fore, back) = group.Open ? (Theme.Ok, Theme.OkBg) : (Theme.Warn, Theme.WarnBg);
                Theme.DrawPill(g, new Rectangle(0, y + S(30), text, S(28)), fore, back, group.When, Theme.Hint);
                var x = Width - bar;
                if (group is { LeftMinutes: { } left, LimitMinutes: > 0 and var limit })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Bar(g, new Rectangle(x, y + S(18), bar - 1, S(8)), Theme.Border);
                    var part = (int)Math.Round((bar - 1) * Math.Min(1, left / (double)limit));
                    if (part > 0) Bar(g, new Rectangle(x, y + S(18), Math.Max(part, S(8)), S(8)), Theme.Accent);
                    g.SmoothingMode = SmoothingMode.Default;
                }
                TextRenderer.DrawText(g, TimeLeft(group), Theme.Hint, new Rectangle(x, y + S(32), bar, S(22)), Theme.TextSecondary, Line);
            }
            if (_note is { } note) TextRenderer.DrawText(g, note, Theme.Hint, new Rectangle(0, _list.Count * S(64) + S(6), Width, S(22)), Theme.TextSecondary, Line);
        }

        private static void Bar(Graphics g, Rectangle r, Color colour)
        {
            using var path = Theme.Rounded(r, r.Height / 2);
            using var fill = new SolidBrush(colour);
            g.FillPath(fill, path);
        }
    }

    /// <summary>Today, and beside it a later day, with arrows to look further ahead. The next two school days when there is no school today.</summary>
    private sealed class LessonRows : Rows
    {
        private List<LessonsCard> _list = new();
        /// <summary>The day each card shows beside today, once the child has chosen one, and its arrows.</summary>
        private readonly List<DateOnly?> _chosen = new();
        private readonly List<(FlatButton Back, FlatButton On)> _arrows = new();

        public bool Any => _list.Count > 0;
        /// <summary>Why today doesn't show. Null when it does.</summary>
        public string? Note => _list.Count == 1 && _list[0].Later.Count > 1 ? _list[0].NoSchool : null;
        /// <summary>How many of the later days show side by side.</summary>
        private int Showing => Note is null ? 1 : 2;

        public void Set(List<LessonsCard> list)
        {
            // Another child starts at their own next school day.
            if (!list.Select(c => c.Child).SequenceEqual(_list.Select(c => c.Child)))
            {
                _chosen.Clear();
                _chosen.AddRange(list.Select(_ => (DateOnly?)null));
                foreach (var button in _arrows.SelectMany(a => new[] { a.Back, a.On })) button.Dispose();
                _arrows.Clear();
                for (var i = 0; i < list.Count; i++) _arrows.Add((Arrow("‹", "Earlier school day", i, -1), Arrow("›", "Later school day", i, 1)));
            }
            _list = list;
            Say();
            Changed();
            PlaceArrows();
        }

        private FlatButton Arrow(string text, string name, int card, int step)
        {
            var arrow = new FlatButton(text) { Font = Theme.CardTitle, AccessibleName = name };
            arrow.Click += (_, _) =>
            {
                var later = _list[card].Later;
                var at = Shown(card) + step;
                if (at < 0 || at > later.Count - Showing) return;
                // Back at the first one, it moves on by itself again as the days go by.
                _chosen[card] = at == 0 ? null : later[at].Date;
                Say();
                PlaceArrows();
                Invalidate();
            };
            Controls.Add(arrow);
            return arrow;
        }

        /// <summary>Which of the later days shows, or the first of two. The first one, once the chosen one has gone by.</summary>
        private int Shown(int card) => _chosen[card] is { } date ? Math.Clamp(_list[card].Later.FindIndex(d => d.Date == date), 0, Math.Max(0, _list[card].Later.Count - Showing)) : 0;
        private (LessonsDay Left, LessonsDay Right) Pair(int card)
        {
            var (later, at) = (_list[card].Later, Shown(card));
            if (Showing == 2) return (later[at], later[at + 1]);
            return (_list[card].Today, later.Count > 0 ? later[at] : _list[card].Next);
        }

        private void PlaceArrows()
        {
            var y = 0;
            for (var i = 0; i < _list.Count; i++)
            {
                var ((back, on), days) = (_arrows[i], _list[i].Later.Count);
                back.Visible = Shown(i) > 0;
                on.Visible = Shown(i) < days - Showing;
                back.Size = on.Size = new Size(S(36), S(28));
                on.Location = new Point(Width - on.Width, y);
                back.Location = new Point(on.Left - S(4) - back.Width, y);
                y += Tall(_list[i]);
            }
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PlaceArrows(); }

        private void Say()
        {
            AccessibleName = string.Join(". ", _list.SelectMany((_, i) => new[] { Pair(i).Left, Pair(i).Right }).Select(d => $"{d.Title}: {d.Text ?? string.Join(", ", d.Lessons.Select(l => $"{l.At} {l.Subject} {l.Room}".TrimEnd()))}"));
        }

        private const int Head = 32, Row = 28;
        /// <summary>With room for the fullest day, so nothing moves while the child looks through them.</summary>
        private int Tall(LessonsCard card) => S(Head) + S(Row) * card.Later.Append(card.Today).Max(d => Math.Max(1, d.Lessons.Count));

        public override int HeightAt(int width) => _list.Sum(Tall);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var y = 0;
            for (var i = 0; i < _list.Count; i++)
            {
                var wide = (Width - S(28)) / 2;
                var (left, right) = Pair(i);
                DrawDay(g, left, 0, y, wide);
                DrawDay(g, right, Width - wide, y, wide);
                y += Tall(_list[i]);
            }
        }

        private void DrawDay(Graphics g, LessonsDay day, int x, int y, int wide)
        {
            const TextFormatFlags middle = Line | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(g, day.Title, Theme.BodyBold, new Rectangle(x, y, wide, S(Head)), Theme.Text, middle);
            y += S(Head);
            using var pen = new Pen(Theme.NavBg);
            g.DrawLine(pen, x, y, x + wide, y);
            if (day.Text is { } text) TextRenderer.DrawText(g, text, Font, new Rectangle(x, y, wide, S(Row)), Theme.TextSecondary, middle);
            for (var i = 0; i < day.Lessons.Count; i++, y += S(Row))
            {
                var lesson = day.Lessons[i];
                if (i > 0) g.DrawLine(pen, x, y, x + wide, y);
                var (time, colour, font) = lesson.Over ? (Theme.TextSecondary, Theme.TextSecondary, Font) : (Theme.Accent, Theme.Text, Theme.BodyBold);
                var room = Math.Min(wide / 3, TextRenderer.MeasureText(g, lesson.Room, Theme.Hint, new Size(int.MaxValue, S(Row)), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + S(4));
                TextRenderer.DrawText(g, lesson.At, font, new Rectangle(x, y, S(52), S(Row)), time, middle);
                TextRenderer.DrawText(g, lesson.Subject, font, new Rectangle(x + S(56), y, Math.Max(S(30), wide - S(64) - room), S(Row)), colour, middle);
                TextRenderer.DrawText(g, lesson.Room, Theme.Hint, new Rectangle(x + wide - room, y, room, S(Row)), Theme.TextSecondary, middle | TextFormatFlags.Right);
            }
        }
    }

    private sealed class ComingRows : Rows
    {
        private List<DayChange> _list = new();

        public void Set(List<DayChange> list)
        {
            _list = list;
            AccessibleName = list.Count == 0 ? "Nothing else changes today" : string.Join(". ", list.Select(c => $"{c.At}: {c.Text}"));
            Changed();
        }

        private int TextHeight(string text, int width) => TextRenderer.MeasureText(text, Font, new Size(Math.Max(40, width - S(56)), 0), Wrap).Height;

        public override int HeightAt(int width) => _list.Count == 0 ? S(50) : _list.Sum(c => TextHeight(c.Text, width) + S(17));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_list.Count == 0) TextRenderer.DrawText(g, "Nothing else changes today.", Font, new Rectangle(0, S(8), Width, S(40)), Theme.TextSecondary, Wrap);
            var y = 0;
            foreach (var change in _list)
            {
                if (y > 0) Separator(g, y);
                var height = TextHeight(change.Text, Width);
                TextRenderer.DrawText(g, change.At, Theme.BodyBold, new Rectangle(0, y + S(8), S(52), height), Theme.Accent, Line);
                TextRenderer.DrawText(g, change.Text, Font, new Rectangle(S(56), y + S(8), Width - S(56), height), Theme.Text, Wrap);
                y += height + S(17);
            }
        }
    }
}
