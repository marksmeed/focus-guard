using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the child can do on the "Homework to do" card.</summary>
internal sealed record HomeworkActions(Func<IpcRequest, Task<string?>> Send, Action<HomeworkSourceInfo> SignIn, Action<HomeworkSourceInfo> TryAgain, Func<string, HomeworkStep> Step, Action<HomeworkSourceInfo> Open);

/// <summary>"Homework to do" on the child's page. It is hidden while a parent has the list off.</summary>
internal sealed class HomeworkCardView : Card
{
    private readonly HomeworkActions _do;
    private readonly Label _checked = new() { AutoSize = true, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, Anchor = AnchorStyles.Right, Margin = PxPad(0, 0, 12, 0) };
    private readonly FlatButton _add = new("Add your own") { Anchor = AnchorStyles.Right, Margin = Padding.Empty };
    private readonly TableLayoutPanel _head = new() { Dock = DockStyle.Top, Height = Px(38), ColumnCount = 3, RowCount = 1, BackColor = Theme.CardBg };
    private readonly Panel _bars = new() { Dock = DockStyle.Top, BackColor = Theme.CardBg };
    private readonly Panel _rows = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CardBg };
    /// <summary>Websites this list can't show the homework of. They stay in view, or a full list would look like all of it.</summary>
    private readonly Panel _links = new() { Dock = DockStyle.Bottom, Height = 0, BackColor = Theme.CardBg };
    private HomeworkCard? _card;
    private string _child = "";
    private bool _started;

    public HomeworkCardView(HomeworkActions actions)
    {
        _do = actions;
        Visible = false;
        Padding = PxPad(18, 12, 18, 10);
        _head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _head.Controls.Add(new Label { Text = "Homework to do", AutoSize = true, Font = Theme.CardTitle, ForeColor = Theme.Text, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left, Margin = Padding.Empty }, 0, 0);
        _head.Controls.Add(_checked, 1, 0);
        _head.Controls.Add(_add, 2, 0);
        _add.Click += (_, _) => { using var dialog = new AddHomeworkDialog(_do.Send, _child); dialog.ShowDialog(FindForm()); };
        Controls.Add(_rows);
        Controls.Add(_links);
        Controls.Add(_bars);
        Controls.Add(_head);
    }

    private const int RowHeight = 54, BarHeight = 46;
    private int S(int size) => Px(size);
    private int Lines => _card?.Rows.Count(r => !r.Link) ?? 0;
    private int Around => Padding.Vertical + _head.Height + _bars.Height + _links.Height + S(4);

    /// <summary>As tall as all of it.</summary>
    public int Wanted => Around + S(RowHeight) * Math.Max(1, Lines);
    /// <summary>With at least two lines showing. The rest scrolls.</summary>
    public int Least => Around + S(RowHeight) * Math.Clamp(Lines, 1, 2);

    public bool Shown => _card is not null;

    /// <summary>The window has its real size now.</summary>
    public void Start()
    {
        _started = true;
        Set(_card, _child);
    }

    /// <summary>Four lines, which is what it gets before the cards below it get all of theirs.</summary>
    public int Comfortable => Around + S(RowHeight) * Math.Clamp(Lines, 1, 4);

    /// <param name="child">Whose it is, for homework they add.</param>
    public void Set(HomeworkCard? card, string child)
    {
        _child = child;
        _card = card;
        Visible = card is not null;
        if (!_started) return;
        SuspendLayout();
        foreach (var old in _bars.Controls.Cast<Control>().Concat(_rows.Controls.Cast<Control>()).Concat(_links.Controls.Cast<Control>()).ToList()) old.Dispose();
        if (card is not null) FillIn(card);
        ResumeLayout(true);
    }

    private void FillIn(HomeworkCard card)
    {
        _checked.Text = ChildHomework.CheckedText(card, DateTimeOffset.Now) ?? "";
        var problems = card.Read.Select(s => (Source: s, Text: ChildHomework.ProblemText(s, _do.Step(s.Stamp)))).Where(p => p.Text is not null).ToList();
        _bars.Height = problems.Count * S(BarHeight + 6);
        foreach (var (source, text) in Enumerable.Reverse(problems)) _bars.Controls.Add(Bar(source, text!));
        var links = card.Rows.Where(r => r.Link).ToList();
        var rows = card.Rows.Where(r => !r.Link).ToList();
        _links.Height = links.Count * S(RowHeight);
        foreach (var link in Enumerable.Reverse(links)) _links.Controls.Add(Row(card, link, true));
        if (rows.Count == 0)
        {
            // Only ever about this list: homework may well be set somewhere it can't see.
            _rows.Controls.Add(new Label { Text = problems.Count > 0 ? "Nothing on this list yet." : "Nothing on this list right now.", Dock = DockStyle.Top, Height = S(RowHeight), Font = Theme.Body, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, TextAlign = ContentAlignment.MiddleLeft });
            return;
        }
        for (var i = rows.Count - 1; i >= 0; i--) _rows.Controls.Add(Row(card, rows[i], i > 0));
    }

    private Control Bar(HomeworkSourceInfo source, string text)
    {
        var busy = !source.ParentNeeded && _do.Step(source.Stamp) is HomeworkStep.SignedIn or HomeworkStep.Checking;
        var back = busy ? Theme.AccentLight : Theme.WarnBg;
        var bar = new Panel { Dock = DockStyle.Top, Height = S(BarHeight + 6), BackColor = Theme.CardBg, Padding = new Padding(0, 0, 0, S(6)) };
        var inner = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = back, Padding = new Padding(S(10), 0, S(6), 0) };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inner.Controls.Add(new Label { Text = text, Dock = DockStyle.Fill, Font = Theme.Hint, ForeColor = Theme.Text, BackColor = back, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Margin = Padding.Empty }, 0, 0);
        if (!source.ParentNeeded && !busy)
        {
            var signIn = source.Problem == HomeworkProblem.SignIn;
            var button = new FlatButton(signIn ? "Sign in" : "Try again", signIn ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary) { Height = S(34), Anchor = AnchorStyles.Right, Margin = Padding.Empty, AccessibleName = $"{(signIn ? "Sign in to" : "Try again:")} {source.Provider.Name}" };
            button.Click += (_, _) =>
            {
                if (signIn) { _do.SignIn(source); return; }
                BeginInvoke(() => _do.TryAgain(source)); // It takes this button away.
            };
            inner.Controls.Add(button, 1, 0);
        }
        bar.Controls.Add(inner);
        return bar;
    }

    private Control Row(HomeworkCard card, HomeworkRow row, bool line)
    {
        var panel = new Panel { Dock = DockStyle.Top, Height = S(RowHeight), BackColor = Theme.CardBg, AccessibleRole = AccessibleRole.ListItem, AccessibleName = $"{row.Subject}: {row.Title}. {row.Due ?? "No date"}. {row.From}{(row.Done ? ". Done" : "")}" };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Padding = new Padding(0, S(10), 0, 0) };
        if (card.Sources.FirstOrDefault(s => s.Provider.Id == row.Source) is { } source)
        {
            var open = new FlatButton("Open") { Height = S(34), Margin = PxPad(8, 0, 0, 0), AccessibleName = $"Open {source.Provider.Name}" };
            open.Click += (_, _) => _do.Open(source);
            buttons.Controls.Add(open);
        }
        if (row.CanTick)
        {
            var tick = new FlatButton(row.Done ? "Undo" : "Done") { Height = S(34), Margin = PxPad(8, 0, 0, 0), AccessibleName = $"{(row.Done ? "Undo" : "Done")}: {row.Subject} {row.Title}" };
            tick.Click += async (_, _) =>
            {
                tick.Enabled = false;
                await _do.Send(new IpcRequest { Command = IpcCommands.TickHomework, ItemId = row.Id, Enabled = !row.Done });
                if (!tick.IsDisposed) tick.Enabled = true;
            };
            buttons.Controls.Add(tick);
        }
        panel.Controls.Add(buttons);
        panel.Resize += (_, _) => panel.Invalidate();
        panel.Paint += (_, e) =>
        {
            const TextFormatFlags one = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            var g = e.Graphics;
            if (line) using (var pen = new Pen(Theme.NavBg)) g.DrawLine(pen, 0, 0, panel.Width, 0);
            // Beside the time left there is less room, so each line then goes up to its own buttons.
            var tight = panel.Width < S(650);
            var (due, from) = (S(tight ? 146 : 150), S(tight ? 104 : 112));
            var (fore, back) = row.Done ? (Theme.Ok, Theme.OkBg) : row.Late ? (Theme.Stop, Theme.StopBg) : row.Soon ? (Theme.Warn, Theme.WarnBg) : (Theme.Neutral, Theme.NeutralBg);
            Theme.DrawPill(g, new Rectangle(0, 0, due, panel.Height), fore, back, row.Done ? "Done" : row.Due ?? "No date", Theme.Hint);
            // The same for every line, whichever buttons it has, so the columns line up.
            var right = tight ? buttons.Left - S(4) : panel.Width - S(192);
            var text = Math.Max(S(60), right - due - from - S(8));
            var colour = row.Done ? Theme.TextSecondary : Theme.Text;
            if (row.Title.Length == 0) TextRenderer.DrawText(g, Words.Theirs(row.Subject), Theme.BodyBold, new Rectangle(due, 0, text, panel.Height), colour, one);
            else
            {
                TextRenderer.DrawText(g, Words.Theirs(row.Subject), Theme.BodyBold, new Rectangle(due, S(6), text, S(21)), colour, one);
                TextRenderer.DrawText(g, Words.Theirs(row.Title), Theme.Body, new Rectangle(due, S(27), text, S(21)), Theme.TextSecondary, one);
            }
            // On two lines when it doesn't fit on one.
            const TextFormatFlags two = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
            var tall = Math.Min(panel.Height, TextRenderer.MeasureText(g, row.From, Theme.Hint, new Size(from, 0), two).Height);
            TextRenderer.DrawText(g, row.From, Theme.Hint, new Rectangle(due + text + S(8), (panel.Height - tall) / 2, from, tall), Theme.TextSecondary, two | TextFormatFlags.EndEllipsis);
        };
        // The whole of a long one.
        if (row.Title.Length > 30) new ToolTip().SetToolTip(panel, Words.Theirs(row.Title));
        return panel;
    }
}

/// <summary>The child types in homework that isn't on any website.</summary>
internal sealed class AddHomeworkDialog : StyledDialog
{
    private readonly TextBox _subject = new() { Font = Theme.Body, MaxLength = ChildHomework.MaxSubject, AccessibleName = "Subject", PlaceholderText = "French" };
    private readonly TextBox _title = new() { Font = Theme.Body, MaxLength = ChildHomework.MaxTitle, AccessibleName = "What to do", PlaceholderText = "Learn the words on page 12" };
    private readonly DateBox _due = new() { Width = Px(200), AccessibleName = "Due", ShowCheckBox = true };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    /// <param name="send">Sends it, and gives back what went wrong.</param>
    public AddHomeworkDialog(Func<IpcRequest, Task<string?>> send, string child)
        : base("FocusCollie", "Add homework", Theme.Glyph.Book, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        _due.MinDate = DateTime.Today;
        _due.MaxDate = DateTime.Today.AddYears(1);
        _due.Value = DateTime.Today.AddDays(1);
        void Field(string label, Control box)
        {
            Body.Controls.Add(Theme.Label(label, Theme.Hint, Theme.TextSecondary));
            box.Margin = PxPad(0, 2, 0, 10);
            Body.Controls.Add(box);
        }
        Field("Subject", new FieldFrame(_subject, 292));
        Field("What to do", new FieldFrame(_title, 292));
        Field("Due (untick for no date)", _due);
        _error.MaximumSize = PxSize(292, 0);
        Body.Controls.Add(_error);
        var add = AddButton("Add", FlatButton.Kind.Primary);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = add;
        add.Click += async (_, _) =>
        {
            add.Enabled = false;
            var wrong = await send(new IpcRequest
            {
                Command = IpcCommands.AddHomework,
                HomeworkTask = new HomeworkTask { Child = child, Subject = _subject.Text, Title = _title.Text, Due = _due.Checked ? DateOnly.FromDateTime(_due.Value) : null },
            });
            if (IsDisposed) return;
            if (wrong is null) { DialogResult = DialogResult.OK; return; }
            add.Enabled = true;
            _error.Text = wrong;
            Fit();
        };
        Shown += (_, _) => _subject.Focus();
    }
}
