using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// What clicking the shield icon opens: the child's day, with a way in for a parent. It needs no PIN, so it only shows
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
    private readonly Panel _header, _footer, _page;
    private readonly Card _mode, _left, _right;
    private readonly FlatButton _ask = new("Ask for more time", FlatButton.Kind.Primary) { Anchor = AnchorStyles.Right };
    private readonly HomeworkCardView _homework;
    private readonly Panel _gap = new() { Dock = DockStyle.Top, Height = 12, BackColor = Theme.WindowBg, Visible = false };
    /// <summary>Which child's homework is showing, when more than one uses this account. It says nothing about the rules.</summary>
    private readonly Panel _who = new() { Location = new Point(0, 12), Size = new Size(740, 46), BackColor = Theme.WindowBg, Visible = false };
    private readonly Segmented _children = new() { FitWords = true, Location = new Point(82, 0), AccessibleName = "Whose homework" };
    private string _child = LastChild();
    /// <summary>The lessons, with the space above them. It has no height while there are none.</summary>
    private readonly Panel _lessons = new() { Dock = DockStyle.Top, Height = 0, BackColor = Theme.WindowBg, Padding = new Padding(0, 12, 0, 0) };
    private readonly LessonRows _lessonRows = new() { Dock = DockStyle.Top };
    private readonly Label _lessonsFrom = new() { AutoSize = true, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, Anchor = AnchorStyles.Right, Margin = Padding.Empty, UseMnemonic = false };
    private StatusInfo? _status;
    private string _shown = "";

    /// <param name="signIn">Opens the parent PIN box, then the Parent panel.</param>
    /// <param name="ask">Shows what more time can be asked for, below the button.</param>
    public DayWindow(Func<Task> signIn, Action<Control> ask, HomeworkActions homework)
    {
        _homework = new HomeworkCardView(homework);
        Text = "FocusGuard – Your day";
        Icon = SystemIcons.Shield;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.WindowBg;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        _header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Theme.Accent };
        var shield = new Label { Text = Theme.Glyph.Shield, Font = Theme.Icon(18f), ForeColor = Color.White, BackColor = Theme.Accent, AutoSize = false, Size = new Size(44, 62), Location = new Point(14, 0), TextAlign = ContentAlignment.MiddleCenter };
        _name.Location = new Point(60, 9);
        _date.Location = new Point(62, 35);
        var close = new CaptionButton(CaptionButton.Close, Theme.Accent, Color.White);
        var minimise = new CaptionButton(CaptionButton.Minimise, Theme.Accent, Color.White);
        close.Click += (_, _) => Close();
        minimise.Click += (_, _) => WindowState = FormWindowState.Minimized;
        var parent = new FlatButton("Parent sign-in", FlatButton.Kind.Secondary, Theme.Glyph.Lock) { Margin = new Padding(0, 14, 10, 0) };
        parent.Click += async (_, _) => await signIn();
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.Accent };
        right.Controls.AddRange(new Control[] { parent, minimise, close });
        _header.Controls.AddRange(new Control[] { right, shield, _name, _date });

        _mode = new Card { Dock = DockStyle.Top, Height = 92 };
        _badge.Location = new Point(18, 19);
        var now = Theme.Label("Right now", Theme.Hint, Theme.TextSecondary);
        now.Location = new Point(86, 12);
        _title.Location = new Point(86, 29);
        _detail.Location = new Point(86, 57);
        _title.UseMnemonic = _detail.UseMnemonic = false;
        _mode.Controls.AddRange(new Control[] { _badge, now, _title, _detail });

        _left = CardOf("Time left today", _groups);
        _right = CardOf("Coming up", _coming);
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.WindowBg };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _left.Margin = new Padding(0, 12, 12, 0);
        _right.Margin = new Padding(0, 12, 0, 0);
        columns.Controls.Add(_left, 0, 0);
        columns.Controls.Add(_right, 1, 0);

        var schoolFor = Theme.Label("School for", Theme.Body, Theme.TextSecondary);
        schoolFor.Location = new Point(2, 7);
        _who.Controls.AddRange(new Control[] { schoolFor, _children });
        // Inside the gap, because a docked panel that shows up later can end up on the wrong side of its neighbour.
        _gap.Controls.Add(_who);
        _children.SelectionChanged += (_, _) => Choose(_children.SelectedValue as string ?? "");

        var lessons = new Card { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 10) };
        var lessonsHead = new TableLayoutPanel { Dock = DockStyle.Top, Height = 28, ColumnCount = 2, RowCount = 1, BackColor = Theme.CardBg };
        lessonsHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lessonsHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        lessonsHead.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lessonsHead.Controls.Add(new Label { Text = "Lessons", AutoSize = true, Font = Theme.CardTitle, ForeColor = Theme.Text, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left, Margin = Padding.Empty }, 0, 0);
        lessonsHead.Controls.Add(_lessonsFrom, 1, 0);
        lessons.Controls.Add(_lessonRows);
        lessons.Controls.Add(lessonsHead);
        _lessons.Controls.Add(lessons);

        _page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, Padding = new Padding(20, 20, 20, 16), AutoScroll = true };
        _page.Controls.Add(columns);
        _page.Controls.Add(_lessons);
        _page.Controls.Add(_homework);
        _page.Controls.Add(_gap);
        _page.Controls.Add(_mode);

        _footer = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = Theme.NavBg, Padding = new Padding(20, 12, 20, 12) };
        var ends = new Panel { Dock = DockStyle.Right, Width = _ask.Width, BackColor = Theme.NavBg };
        _ask.Dock = DockStyle.Fill;
        _ask.Click += (_, _) => ask(_ask);
        ends.Controls.Add(_ask);
        _footer.Controls.Add(_sees);
        _footer.Controls.Add(ends);

        Controls.Add(_page);
        Controls.Add(_footer);
        Controls.Add(_header);
        ClientSize = new Size(780, 520);
        DragFrom(_header, shield, _name, _date, _page, _mode);
        // Its lines are made once the window has been scaled for the screen, so they aren't scaled twice.
        Load += (_, _) => { _homework.Start(); Fit(); };
    }

    private static Card CardOf(string title, Control rows)
    {
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 10) };
        // Scrolls on its own when a family has many groups, or the screen is small.
        var room = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CardBg };
        room.Controls.Add(rows);
        card.Controls.Add(room);
        card.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 28, Font = Theme.CardTitle, ForeColor = Theme.Text, BackColor = Theme.CardBg });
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
        _groups.Set(day.Groups, day.Note);
        _coming.Set(day.Coming);
        _who.Visible = children.Count > 1;
        _children.SetNames(children.Select(c => (c.Name, (object)c.Id)).ToList(), children.FindIndex(c => c.Id == _child), _who.Width - _children.Left);
        _homework.Set(card, children.Count > 1 ? _child : all?.OnlyChild?.Id ?? "");
        _gap.Visible = card is not null;
        _lessonRows.Set(card?.Lessons ?? new());
        _lessonsFrom.Text = string.Join(", ", card?.Lessons.Select(l => l.From) ?? Array.Empty<string>());
        _sees.Text = day.ParentSees;
        _ask.Enabled = status?.Enabled == true;
        if (IsHandleCreated) Fit();
    }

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

    /// <summary>As tall as what is in it, as far as the screen has room.</summary>
    private void Fit()
    {
        var scrolled = _page.VerticalScroll.Visible;
        FitOnce();
        // The bar takes some of the width, which can put a line of text on two.
        if (_page.VerticalScroll.Visible != scrolled) FitOnce();
    }

    private void FitOnce()
    {
        PerformLayout();
        var wide = _mode.ClientSize.Width - _detail.Left - LogicalToDeviceUnits(16);
        _detail.MaximumSize = _title.MaximumSize = new Size(Math.Max(100, wide), 0);
        _detail.Top = _title.Bottom + LogicalToDeviceUnits(2);
        _mode.Height = Math.Max(LogicalToDeviceUnits(92), _detail.Bottom + LogicalToDeviceUnits(14));
        var rows = Math.Max(LogicalToDeviceUnits(150), Math.Max(_groups.Height, _coming.Height));
        var chrome = LogicalToDeviceUnits(28) + _left.Padding.Vertical + _left.Margin.Vertical + LogicalToDeviceUnits(4);
        var height = _header.Height + _footer.Height + _page.Padding.Vertical + _mode.Height + chrome + rows;
        var most = Screen.FromControl(this).WorkingArea;
        if (_homework.Shown)
        {
            _gap.Height = _who.Top + (_children.Count > 1 ? _who.Height : 0);
            // It scrolls when there is more than the screen has room for. On a small screen the cards below scroll first.
            _lessons.Height = _lessonRows.Any ? _lessons.Padding.Vertical + LogicalToDeviceUnits(28 + 24 + 4) + _lessonRows.Height : 0;
            height += _lessons.Height;
            var room = most.Height - height - _gap.Height;
            // With lessons on it as well, the whole page scrolls.
            var least = _lessonRows.Any ? _homework.Comfortable : Math.Min(_homework.Comfortable, Math.Max(_homework.Least, room + rows - LogicalToDeviceUnits(150)));
            _homework.Height = Math.Clamp(room, least, _homework.Wanted);
            height += _homework.Height + _gap.Height;
        }
        else _lessons.Height = 0;
        _page.AutoScrollMinSize = _lessonRows.Any && height > most.Height ? new Size(0, height - _header.Height - _footer.Height) : Size.Empty;
        ClientSize = new Size(ClientSize.Width, Math.Min(height, most.Height));
        if (Bottom > most.Bottom) Top = Math.Max(most.Top, most.Bottom - Height);
    }

    /// <summary>Rows drawn as one control, so they don't flicker. It is as tall as its rows.</summary>
    private abstract class Rows : Control
    {
        protected Rows()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.CardBg;
            Font = Theme.Body;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected int S(int size) => LogicalToDeviceUnits(size);
        protected const TextFormatFlags Line = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        protected const TextFormatFlags Wrap = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

        protected abstract int Needed();

        protected void Changed()
        {
            Resized();
            Invalidate();
        }

        private void Resized()
        {
            var needed = Needed();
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

        protected override int Needed() => S(64) * Math.Max(1, _list.Count) + (_note is null ? 0 : S(30));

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

    /// <summary>Today, and beside it a later day, with arrows to look further ahead.</summary>
    private sealed class LessonRows : Rows
    {
        private List<LessonsCard> _list = new();
        /// <summary>The day each card shows beside today, once the child has chosen one, and its arrows.</summary>
        private readonly List<DateOnly?> _chosen = new();
        private readonly List<(FlatButton Back, FlatButton On)> _arrows = new();

        public bool Any => _list.Count > 0;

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
                if (at < 0 || at >= later.Count) return;
                // Back at the first one, it moves on by itself again as the days go by.
                _chosen[card] = at == 0 ? null : later[at].Date;
                Say();
                PlaceArrows();
                Invalidate();
            };
            Controls.Add(arrow);
            return arrow;
        }

        /// <summary>Which of the later days shows. The first one, once the chosen one has gone by.</summary>
        private int Shown(int card) => _chosen[card] is { } date ? Math.Max(0, _list[card].Later.FindIndex(d => d.Date == date)) : 0;
        private LessonsDay Beside(int card) => _list[card].Later is { Count: > 0 } later ? later[Shown(card)] : _list[card].Next;

        private void PlaceArrows()
        {
            var y = 0;
            for (var i = 0; i < _list.Count; i++)
            {
                var ((back, on), days) = (_arrows[i], _list[i].Later.Count);
                back.Visible = on.Visible = days > 1;
                back.Enabled = Shown(i) > 0;
                on.Enabled = Shown(i) < days - 1;
                back.Size = on.Size = new Size(S(36), S(28)); // Here, because the window may have been scaled since.
                on.Location = new Point(Width - on.Width, y);
                back.Location = new Point(on.Left - S(4) - back.Width, y);
                y += Tall(_list[i]);
            }
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PlaceArrows(); }

        private void Say()
        {
            AccessibleName = string.Join(". ", _list.SelectMany((c, i) => new[] { c.Today, Beside(i) }).Select(d => $"{d.Title}: {d.Text ?? string.Join(", ", d.Lessons.Select(l => $"{l.At} {l.Subject} {l.Room}".TrimEnd()))}"));
        }

        private const int Head = 32, Row = 28;
        /// <summary>With room for the fullest day, so nothing moves while the child looks through them.</summary>
        private int Tall(LessonsCard card) => S(Head) + S(Row) * card.Later.Append(card.Today).Max(d => Math.Max(1, d.Lessons.Count));

        protected override int Needed() => _list.Sum(Tall);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var y = 0;
            for (var i = 0; i < _list.Count; i++)
            {
                var wide = (Width - S(28)) / 2;
                DrawDay(g, _list[i].Today, 0, y, wide);
                DrawDay(g, Beside(i), Width - wide, y, wide);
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

        private int TextHeight(string text) => TextRenderer.MeasureText(text, Font, new Size(Math.Max(40, Width - S(56)), 0), Wrap).Height;

        protected override int Needed() => _list.Count == 0 ? S(50) : _list.Sum(c => TextHeight(c.Text) + S(17));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_list.Count == 0) TextRenderer.DrawText(g, "Nothing else changes today.", Font, new Rectangle(0, S(8), Width, S(40)), Theme.TextSecondary, Wrap);
            var y = 0;
            foreach (var change in _list)
            {
                if (y > 0) Separator(g, y);
                var height = TextHeight(change.Text);
                TextRenderer.DrawText(g, change.At, Theme.BodyBold, new Rectangle(0, y + S(8), S(52), height), Theme.Accent, Line);
                TextRenderer.DrawText(g, change.Text, Font, new Rectangle(S(56), y + S(8), Width - S(56), height), Theme.Text, Wrap);
                y += height + S(17);
            }
        }
    }
}
