using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// Everything that is sent about the programs FocusGuard doesn't know, and where each name has got to. Opened from the
/// Apps page and from Settings.
/// </summary>
internal sealed class NamesPage : UserControl
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _send;
    private readonly Action<bool, string?> _say;
    private readonly AppsPage _apps;
    private readonly NamesList _list = new() { Dock = DockStyle.Fill };
    private Action? _fit;
    private readonly Label _hint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _sending = new("Start sending", FlatButton.Kind.Primary) { Anchor = AnchorStyles.Right };
    private readonly FlatButton _now = new("Send them now", FlatButton.Kind.Primary) { Anchor = AnchorStyles.Right, Visible = false };
    private StatusInfo? _status;

    /// <summary>The parent wants to go back to the unsorted apps.</summary>
    public event EventHandler? Back;

    /// <param name="send">Sends a request to the service with the PIN.</param>
    /// <param name="say">Shows a message at the bottom of the panel.</param>
    /// <param name="apps">Holds what is known about each program.</param>
    public NamesPage(Func<IpcRequest, Task<IpcResponse>> send, Action<bool, string?> say, AppsPage apps)
    {
        (_send, _say, _apps) = (send, say, apps);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var back = new LinkLabel { Text = "Back to unsorted apps", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        back.LinkClicked += (_, _) => Back?.Invoke(this, EventArgs.Empty);
        var title = new Label { Text = "What’s sent", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = Padding.Empty };
        var about = Theme.Label("Everything that is sent, and where each name has got to. Nothing says whose PC it is.", Theme.Body, Theme.TextSecondary);
        about.AutoSize = false;
        about.TextAlign = ContentAlignment.MiddleLeft;

        var listCard = new Card { Padding = new Padding(1), Margin = PxPad(0, 0, 0, 10) };
        listCard.Controls.Add(_list);
        _list.SendChanged += async (_, item) => await _apps.SetSendAsync(item);
        _apps.FoundChanged += (_, _) => Fill();

        var bar = new Card { Padding = PxPad(16, 10, 12, 10), Margin = Padding.Empty };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _hint.AutoSize = false;
        _hint.Dock = DockStyle.Fill;
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        _sending.Click += async (_, _) => await ToggleSendingAsync();
        grid.Controls.Add(_hint, 0, 0);
        _now.Click += async (_, _) => await _apps.SendNowAsync();
        grid.Controls.Add(_now, 1, 0);
        grid.Controls.Add(_sending, 2, 0);
        bar.Controls.Add(grid);

        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Theme.WindowBg };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, type, size) in new (Control, SizeType, int)[]
                 {
                     (back, SizeType.Absolute, Px(24)), (title, SizeType.Absolute, Px(40)), (about, SizeType.Absolute, Px(40)), (listCard, SizeType.Percent, 100), (bar, SizeType.Absolute, Px(84)),
                 })
        {
            rows.RowStyles.Add(new RowStyle(type, type == SizeType.Absolute ? Px(size) : size));
            if (control is not LinkLabel) control.Dock = DockStyle.Fill;
            rows.Controls.Add(control);
        }
        // Taller when the words need more lines beside the buttons.
        _fit = () =>
        {
            var room = bar.Width - bar.Padding.Horizontal - _sending.Width - _sending.Margin.Horizontal - (_apps.WaitingADay > 0 ? _now.Width + _now.Margin.Horizontal : 0) - _hint.Margin.Horizontal;
            var tall = TextRenderer.MeasureText(_hint.Text, _hint.Font, new Size(Math.Max(Px(100), room - Px(4)), 0), TextFormatFlags.WordBreak).Height + bar.Padding.Vertical + Px(4);
            rows.RowStyles[4].Height = Math.Max(Px(84), tall);
        };
        bar.SizeChanged += (_, _) => _fit();
        Controls.Add(rows);
        Fill();
    }

    public void ShowStatus(StatusInfo status)
    {
        _status = status;
        _list.SendingNames = (status.SendUnknown, status.SendUnknownFrom, status.SendSoon);
        Fill();
    }

    private void Fill()
    {
        _list.EmptyText = _apps.Loading ? "Looking at each program. The first time can take a minute." : "There are no names to send.";
        _list.SetItems(_apps.Found.Where(i => i.Send is not null || i.Answered)
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList());
        var on = _status?.SendUnknown == true;
        var waiting = _apps.WaitingADay;
        _now.Visible = waiting > 0;
        _sending.SetText(on ? "Stop sending" : "Start sending");
        _sending.SetKind(on ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary);
        _hint.Text = _status switch
        {
            { SendUnknown: true, SendUnknownFrom: { } from } when from > DateTimeOffset.Now => $"Sending starts {Format.When(from)}, so we can teach FocusCollie what these programs are. Take off any you’d rather keep first.",
            { SendUnknown: true, SendSoon: true } => "Sending is on, so we can find out what these programs do and teach FocusCollie. New names are sent within a few minutes.",
            { SendUnknown: true } when waiting > 0 => "Each name waits a day first. Take off any you’d rather keep, then send the rest now.",
            { SendUnknown: true } => "Sending is on, and each new name waits a day first.",
            _ => "Send us these names and we’ll teach FocusCollie what the programs are. Take off any you’d rather keep first. New ones are sent within minutes too, until you stop it.",
        };
        _fit?.Invoke();
    }

    private async Task ToggleSendingAsync()
    {
        var on = _status?.SendUnknown != true;
        // The parent has the list in front of them here, so there is no need to wait.
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendUnknown, Enabled = on, Confirmed = on });
        if (IsDisposed) return;
        _say(response.Ok, response.Ok ? on ? "Names of unknown programs will be sent. Thank you." : "No names will be sent." : response.Error);
    }
}

/// <summary>One row for each name: everything that is sent about the program, how far it has got, and "Take off".</summary>
internal sealed class NamesList : DrawnControl
{
    private static readonly int RowHeight = Px(106);
    private static readonly int StageWidth = Px(200);
    private static readonly int TextLeft = Px(62);

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = RowHeight, LargeChange = RowHeight * 5, Visible = false };
    private List<FoundItem> _rows = new();
    private readonly ToolTip _tip = new() { AutoPopDelay = 30_000 };
    private int _hover = -1;

    public NamesList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.CardBg;
        Font = Theme.Body;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();
    }

    public string EmptyText { get; set; } = "";
    /// <summary>Whether names are sent, and from when.</summary>
    public (bool? On, DateTimeOffset? From, bool Soon) SendingNames { get; set; }

    public event EventHandler<FoundItem>? SendChanged;

    public void SetItems(List<FoundItem> rows)
    {
        _rows = rows;
        UpdateScroll();
        Invalidate();
    }

    private int ContentWidth => Width - (_scroll.Visible ? _scroll.Width : 0);

    private void UpdateScroll()
    {
        var visible = Math.Max(1, Height);
        var total = _rows.Count * RowHeight;
        _scroll.Visible = total > visible;
        _scroll.Maximum = Math.Max(0, total - 1);
        _scroll.LargeChange = visible;
        _scroll.Value = _scroll.Visible ? Math.Min(_scroll.Value, Math.Max(0, total - visible)) : 0;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_scroll.Visible) _scroll.Value = Math.Clamp(_scroll.Value - Math.Sign(e.Delta) * RowHeight * 2, 0, Math.Max(0, _rows.Count * RowHeight - Height));
    }

    private int RowAt(int y) => (y + _scroll.Value) / RowHeight is var i && i >= 0 && i < _rows.Count ? i : -1;
    private Rectangle RowBounds(int i) => new(0, i * RowHeight - _scroll.Value, ContentWidth, RowHeight);
    private static Rectangle StageBounds(Rectangle row) => new(row.Right - StageWidth - Px(12), row.Y + Px(8), StageWidth, Px(30));
    private static Rectangle TakeOffBounds(Rectangle row) => new(row.Right - StageWidth - Px(12), row.Y + Px(42), StageWidth, Px(18));

    /// <summary>The facts that newer versions send too, on up to two lines.</summary>
    private static IEnumerable<string> MoreLines(UnknownProgram? sent)
    {
        if (sent is null) yield break;
        string Join(params (string Label, string Value)[] facts) => string.Join(". ", facts.Where(f => f.Value.Length > 0).Select(f => $"{f.Label}: {f.Value}"));
        if (Join(("Product", sent.Product), ("Original file name", sent.Original)) is { Length: > 0 } file) yield return file;
        if (Join(("Folder names", sent.Folders), ("Opened by", sent.Opener)) is { Length: > 0 } place) yield return place;
    }

    /// <summary>Everything that is sent about it in full, for where a line is too narrow.</summary>
    private static string TipFor(FoundItem item) => item.Send is not { } sent ? "" : string.Join(Environment.NewLine,
        new[] { sent.Name, sent.Company, sent.Version.Length > 0 ? $"Version {sent.Version}" : "", $"Kind of folder: {sent.Folder}" }.Concat(MoreLines(sent)).Append($"File fingerprint: {sent.Sha256}").Where(l => l.Length > 0));

    /// <summary>What has been sent can't be called back.</summary>
    private static bool CanTakeOff(FoundItem item) => item is { Sent: false, Answered: false } or { Again: true };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var i = RowAt(e.Y);
        Cursor = i >= 0 && CanTakeOff(_rows[i]) && TakeOffBounds(RowBounds(i)).Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        if (i == _hover) return;
        _hover = i;
        _tip.SetToolTip(this, i >= 0 ? TipFor(_rows[i]) : "");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        var i = RowAt(e.Y);
        if (i >= 0 && e.Button == MouseButtons.Left && CanTakeOff(_rows[i]) && TakeOffBounds(RowBounds(i)).Contains(e.Location)) SendChanged?.Invoke(this, _rows[i]);
    }

    private (Color Fore, Color Back, string Text) Pill(FoundItem item) => UnknownPrograms.StageOf(item, SendingNames.On, SendingNames.From, SendingNames.Soon) switch
    {
        { Stage: NameStage.Answered } => (Theme.Ok, Theme.OkBg, "Answered"),
        { Stage: NameStage.NotFound } when item is { Again: true, LeftOut: false } && SendingNames.On == true => (Theme.Ok, Theme.OkBg, "To be sent once more"),
        { Stage: NameStage.NotFound } => (Theme.Neutral, Theme.NeutralBg, "Couldn’t find out"),
        { Stage: NameStage.Waiting } => (Theme.Warn, Theme.WarnBg, "Waiting for an answer"),
        { Stage: NameStage.LeftOut } => (Theme.Neutral, Theme.NeutralBg, "Won’t be sent"),
        { Stage: NameStage.Due, Due: { } due } when due > DateTimeOffset.Now => (Theme.Ok, Theme.OkBg, $"Sends after {Format.When(due)}"),
        { Stage: NameStage.Due } => (Theme.Ok, Theme.OkBg, "Waiting to be sent"),
        _ => (Theme.Neutral, Theme.NeutralBg, "Not sent"),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(0, 0, ContentWidth, Px(90)), Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        const TextFormatFlags line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        using var border = new Pen(Theme.Border);
        for (var i = _scroll.Value / RowHeight; i < _rows.Count && RowBounds(i).Y < Height; i++)
        {
            var item = _rows[i];
            var row = RowBounds(i);
            if (i == _hover)
                using (var hover = new SolidBrush(Theme.WindowBg)) g.FillRectangle(hover, row);
            if (i < _rows.Count - 1) g.DrawLine(border, row.X + Px(16), row.Bottom - 1, row.Right - Px(16), row.Bottom - 1);

            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(AppIcons.Soon(item.Path, item.Name, this), row.X + Px(16), row.Y + Px(16), Px(32), Px(32));

            var x = row.X + TextLeft;
            var width = StageBounds(row).X - x - Px(12);
            var name = item.Send?.Name ?? item.Name;
            var nameWidth = Math.Min(width, TextRenderer.MeasureText(g, name, Theme.BodyBold, Size.Empty, TextFormatFlags.NoPrefix).Width + 2);
            TextRenderer.DrawText(g, name, Theme.BodyBold, new Rectangle(x, row.Y + Px(5), nameWidth, Px(22)), Theme.Text, line);
            if (width - nameWidth > Px(60)) TextRenderer.DrawText(g, item.Company ?? "", Theme.Hint, new Rectangle(x + nameWidth + Px(4), row.Y + Px(6), width - nameWidth - Px(4), Px(22)), Theme.TextSecondary, line);
            var (what, note) = item.Send is { } sent
                ? ($"{(sent.Version.Length > 0 ? $"Version {sent.Version}. " : "")}Kind of folder: {sent.Folder}", $"File fingerprint: {sent.Sha256}")
                : (item.What, item.What != ProgramGuide.NotFoundOutText ? "This is on FocusCollie’s list now" : item.Decided ? "You’ve chosen where it goes" : "You can choose where it goes on the Apps page");
            TextRenderer.DrawText(g, what, Theme.Body, new Rectangle(x, row.Y + Px(25), width, Px(20)), Theme.Text, line);
            var y = row.Y + Px(45);
            foreach (var more in MoreLines(item.Send).Append(note))
            {
                TextRenderer.DrawText(g, more, Theme.Hint, new Rectangle(x, y, width, Px(18)), Theme.TextSecondary, line);
                y += Px(19);
            }

            var (fore, back, text) = Pill(item);
            Theme.DrawPill(g, Rectangle.Inflate(StageBounds(row), -Px(4), -Px(3)), fore, back, text, Theme.Hint);
            if (CanTakeOff(item)) TextRenderer.DrawText(g, item.LeftOut ? "Put back" : "Take off", Theme.Hint, TakeOffBounds(row), Theme.Accent, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }
}
