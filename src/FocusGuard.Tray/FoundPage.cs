using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel's "What we found" page: the programs on this PC with what each one does and a suggestion. One button
/// accepts every suggestion, after the parent has changed any they don't agree with. Nothing is applied before.
/// It also shows the names that are sent when the parent said yes to that.
/// </summary>
internal sealed class FoundPage : UserControl
{
    private enum View { LeftOpen, Suggestions, YouChoose, Sorted, ToSend }

    private readonly Func<IpcRequest, Task<IpcResponse>> _send;
    private readonly Action<bool, string?> _say;
    private readonly Label _title = new() { Text = "What we found", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Location = new Point(0, 4) };
    private readonly Label _summary = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly SearchBox _search = new() { Width = 260 };
    private readonly Dictionary<View, ParentForm.FilterPill> _pills = new();
    private readonly FoundList _list = new() { Dock = DockStyle.Fill };
    private readonly Label _hint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _accept = new("Accept all", FlatButton.Kind.Primary);
    private readonly FlatButton _start = new("Start blocking", FlatButton.Kind.Primary) { Visible = false, Anchor = AnchorStyles.Right };
    private readonly FlatButton _sending = new("Start sending", FlatButton.Kind.Primary) { Visible = false, Anchor = AnchorStyles.Right };
    /// <summary>Asks for help with the programs FocusGuard doesn't know, below everything else.</summary>
    private readonly Card _help = new() { Padding = new Padding(16, 8, 12, 8), Margin = new Padding(0, 10, 0, 0), Fill = Theme.AccentLight, Outline = Theme.AccentLight };
    private readonly Label _helpTitle = Theme.Label("", Theme.CardTitle);
    private readonly Label _helpText = Theme.Label("", Theme.Hint, Theme.TextSecondary);
    private readonly FlatButton _review = new("Review names", FlatButton.Kind.Secondary) { Anchor = AnchorStyles.Right };
    private readonly TableLayoutPanel _rows = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.WindowBg };
    private const int HelpHeight = 74;
    private View _view = View.Suggestions;
    private bool _chosenView;
    private bool _loading, _loadAgain;
    private List<FoundItem> _items = new();
    private StatusInfo? _status;

    /// <summary>What the parent picked, by path, until it is saved.</summary>
    private readonly Dictionary<string, (Group Group, string? GroupId)> _picked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The parent says a suggestion isn't right.</summary>
    public event EventHandler<FoundItem>? NotRight;

    /// <summary>Everything is sorted and learning is over, so the parent wants blocking on.</summary>
    public event EventHandler? StartBlocking;

    /// <param name="send">Sends a request to the service with the PIN.</param>
    /// <param name="say">Shows a message at the bottom of the panel.</param>
    public FoundPage(Func<IpcRequest, Task<IpcResponse>> send, Action<bool, string?> say)
    {
        (_send, _say) = (send, say);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var header = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };
        var searchHolder = new Panel { Dock = DockStyle.Right, Width = 270, BackColor = Theme.WindowBg };
        _search.Location = new Point(10, 4);
        _search.Box.PlaceholderText = "Search programs";
        _search.Box.TextChanged += (_, _) => Fill();
        searchHolder.Controls.Add(_search);
        header.Controls.Add(_title);
        header.Controls.Add(searchHolder);

        _summary.AutoSize = false;
        _summary.AutoEllipsis = true;
        _summary.TextAlign = ContentAlignment.MiddleLeft;


        var pills = new FlowLayoutPanel { BackColor = Theme.WindowBg, WrapContents = false, Padding = new Padding(0, 6, 0, 0), Margin = Padding.Empty };
        foreach (var view in new[] { View.LeftOpen, View.Suggestions, View.YouChoose, View.Sorted })
        {
            var pill = new ParentForm.FilterPill(NameOf(view)) { Selected = view == _view };
            pill.Click += (_, _) => { _chosenView = true; Show(view); };
            _pills[view] = pill;
            pills.Controls.Add(pill);
        }

        var listCard = new Card { Padding = new Padding(1), Margin = new Padding(0, 0, 0, 10) };
        listCard.Controls.Add(_list);
        _list.Picked += (_, e) => { _picked[e.Item.Path] = (e.Group, e.GroupId); Fill(); };
        _list.NotRight += (_, item) => NotRight?.Invoke(this, item);
        _list.SendChanged += async (_, item) => await SetSendAsync(item);

        var bar = new Card { Padding = new Padding(16, 10, 12, 10), Margin = Padding.Empty };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _hint.AutoSize = false;
        _hint.Dock = DockStyle.Fill;
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        _accept.Anchor = AnchorStyles.Right;
        _accept.Click += async (_, _) => await AcceptAsync();
        _sending.Click += async (_, _) => await ToggleSendingAsync();
        grid.Controls.Add(_hint, 0, 0);
        grid.Controls.Add(_sending, 1, 0);
        grid.Controls.Add(_accept, 3, 0);
        _start.Click += (_, _) => StartBlocking?.Invoke(this, EventArgs.Empty);
        grid.Controls.Add(_start, 2, 0);
        bar.Controls.Add(grid);

        var help = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.AccentLight, Margin = Padding.Empty };
        help.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        help.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        help.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        help.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var label in new[] { _helpTitle, _helpText })
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.Margin = Padding.Empty;
            label.BackColor = Theme.AccentLight;
        }
        _helpText.AutoEllipsis = true;
        _review.Click += (_, _) => ShowNames();
        help.Controls.Add(_helpTitle, 0, 0);
        help.Controls.Add(_helpText, 0, 1);
        help.Controls.Add(_review, 1, 0);
        help.SetRowSpan(_review, 2);
        _help.Controls.Add(help);

        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, type, size) in new (Control, SizeType, float)[]
                 {
                     (header, SizeType.Absolute, 50), (_summary, SizeType.Absolute, 26), (pills, SizeType.Absolute, 46), (listCard, SizeType.Percent, 100), (bar, SizeType.Absolute, 64), (_help, SizeType.Absolute, 0),
                 })
        {
            _rows.RowStyles.Add(new RowStyle(type, size));
            control.Dock = DockStyle.Fill;
            _rows.Controls.Add(control);
        }
        Controls.Add(_rows);
        Fill();
    }

    private static string NameOf(View view) => view switch
    {
        View.LeftOpen => "Just checked",
        View.Suggestions => "Suggestions",
        View.YouChoose => "You choose",
        _ => "Sorted",
    };

    public void ShowStatus(StatusInfo status)
    {
        _status = status;
        _list.Groups = status.Groups;
        _list.SendingNames = (status.SendUnknown, status.SendUnknownFrom);
        Fill();
    }

    /// <summary>Opens the page at the names to send, from Settings.</summary>
    public void ShowNames()
    {
        _chosenView = true;
        Show(View.ToSend);
    }

    /// <summary>Opens the page at the programs that a check of the running ones left open.</summary>
    public void ShowLeftOpen()
    {
        _chosenView = true;
        _search.Box.Text = "";
        Show(View.LeftOpen);
    }

    private void Show(View view)
    {
        _view = view;
        foreach (var (v, pill) in _pills) pill.Selected = v == view;
        Fill();
    }

    /// <summary>Asks the service what it found. The first time it looks at every program, so it can take a minute.</summary>
    public async Task LoadAsync()
    {
        if (_loading) { _loadAgain = true; return; } // Something may have changed since it was asked.
        _loading = true;
        Fill();
        var response = await _send(new IpcRequest { Command = IpcCommands.WhatWeFound });
        _loading = false;
        if (IsDisposed) return;
        if (_loadAgain)
        {
            _loadAgain = false;
            await LoadAsync();
            return;
        }
        if (response.Found is { } found) SetFound(found);
        else
        {
            _say(false, response.Error);
            Fill();
        }
    }

    internal void SetFound(List<FoundItem> found)
    {
        _items = found;
        // Start with what there is to accept, or with what to do next when there is nothing.
        if (!_chosenView && !(_view == View.LeftOpen && _items.Any(IsLeftOpen)))
            _view = View.Suggestions;
        Show(_view);
    }

    private static View ViewOf(FoundItem item) => item.Decided || item.AlwaysOpen ? View.Sorted : 
        item.Advice == Advice.YouChoose ? View.YouChoose : View.Suggestions;

    private static bool IsLeftOpen(FoundItem item) => item.LeftOpen && ViewOf(item) != View.Sorted;

    private static bool IsIn(View view, FoundItem item) => view switch
    {
        View.ToSend => item.Send is not null || item.Answered,
        View.LeftOpen => IsLeftOpen(item),
        _ => ViewOf(item) == view,
    };

    /// <summary>What the page suggests, or where a sorted program is now. Null when the parent has to choose.</summary>
    private (Group Group, string? GroupId)? Suggested(FoundItem item)
    {
        if (item.AlwaysOpen) return (Group.Always, null);
        if (item.Decided) return item.Group is { } now ? (now, now == Group.Scheduled ? item.InGroupId : null) : null;
        var group = _status?.Groups.FirstOrDefault(g => g.Id == item.GroupId);
        return item.Advice switch
        {
            Advice.LeaveOpen => group is { AlwaysAllowed: true } ? (Group.Scheduled, group.Id) : (Group.Always, null),
            Advice.SetTimes when group is not null => (Group.Scheduled, group.Id),
            Advice.Block => (Group.Blocked, null),
            _ => null,
        };
    }

    private (Group Group, string? GroupId)? ChoiceFor(FoundItem item) => _picked.TryGetValue(item.Path, out var picked) ? picked : Suggested(item);

    /// <summary>What the button would save: the choices on show that aren't how things already are.</summary>
    private List<FoundChoice> ToSave() => _view == View.ToSend ? new() : Shown()
        .Where(i => !i.AlwaysOpen && ChoiceFor(i) is not null && (!i.Decided || ChoiceFor(i) != Suggested(i)))
        .Select(i => new FoundChoice(i.Path, ChoiceFor(i)!.Value.Group, ChoiceFor(i)!.Value.GroupId)).ToList();

    private List<FoundItem> Shown()
    {
        var term = _search.Box.Text.Trim();
        return _items.Where(i => IsIn(_view, i) &&
                (term.Length == 0 || i.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || i.What.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                 (i.Company ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(i => _view is View.Suggestions or View.LeftOpen ? i.Advice : 0).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Fill()
    {
        foreach (var (view, pill) in _pills)
        {
            var n = _items.Count(i => IsIn(view, i));
            pill.Text = n > 0 ? $"{NameOf(view)} ({n})" : NameOf(view);
            pill.Visible = n > 0 || (view == _view && !(_loading && _items.Count == 0));
        }
        ShowHelp();
        var ready = _items.Count(i => ViewOf(i) == View.Suggestions);
        var open = _items.Count(i => ViewOf(i) == View.YouChoose);
        _summary.Text = _view == View.ToSend ? "Everything that is sent, and where each name has got to. Nothing says whose PC it is."
            : _loading && _items.Count == 0 ? "Looking at the programs on this PC. The first time can take a minute."
            : _items.Count == 0 ? "" :
            (ready == 0 ? "There is nothing to accept." : ready == 1 ? "1 suggestion is ready to accept." : $"{ready} suggestions are ready to accept.") +
            (open == 0 ? "" : $" {open} more {(open == 1 ? "is" : "are")} up to you.");

        _list.Sending = _view == View.ToSend;
        _list.EmptyText = _loading && _items.Count == 0 ? "Looking at each program…"
            : _search.Box.Text.Trim().Length > 0 ? "No programs match."
            : _view switch
            {
                View.ToSend => "There are no names to send.",
                View.Sorted => "Nothing is sorted yet.",
                View.Suggestions => "All done. There are no suggestions waiting for you.",
                _ => "Nothing here is waiting for you.",
            };
        _list.SetItems(Shown().Select(i => (i, ChoiceFor(i))).ToList());

        _accept.Visible = _view != View.ToSend;
        _start.Visible = false;
        _sending.Visible = _view == View.ToSend;
        if (_view == View.ToSend)
        {
            var on = _status?.SendUnknown == true;
            _sending.SetText(on ? "Stop sending" : "Start sending");
            _sending.SetKind(on ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary);
            _hint.Text = _status switch
            {
                { SendUnknown: true, SendUnknownFrom: { } from } when from > DateTimeOffset.Now => $"Sending starts {Format.When(from)}, so we can teach FocusGuard what these programs are. Take off any you’d rather keep first.",
                { SendUnknown: true } => "Sending is on, so we can find out what these programs do and teach FocusGuard. New names wait a day first, so you can take them off.",
                _ => "Send us these names and we’ll teach FocusGuard what the programs are. Take off any you’d rather keep first. New names are sent later too, until you stop it.",
            };
            return;
        }
        var save = ToSave();
        _accept.Visible = save.Count > 0;
        _accept.SetText(_view is not (View.Suggestions or View.LeftOpen) ? $"Save {save.Count} choice{(save.Count == 1 ? "" : "s")}" : save.Count == 1 ? "Accept it" : $"Accept all {save.Count}");
        var finished = _status?.Learning is { Finished: true };
        // Accepting comes first, but a parent can start without it. The question that follows says how many are waiting.
        _start.Visible = finished && _view == View.Suggestions;
        _start.SetKind(ready == 0 ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary);
        _hint.Text = _view switch
        {
            _ when _items.Count == 0 => "",
            View.LeftOpen when save.Count > 0 => "These were running, so they stay open until you choose. Not sure? Press Accept all, and leave any that have no suggestion.",
            View.LeftOpen => "These were running, so they stay open until you choose. Pick for any you know, and leave the rest.",
            View.YouChoose when _status is { SendUnknown: true, Learning: not null } => "You don’t have to choose. We look up the names sent to us, and any answer shows here. When you start blocking, programs that are running stay open until they’re sorted.",
            View.YouChoose when _status?.SendUnknown == true => "You don’t have to choose. We look up the names sent to us, and any answer shows here. The ones that blocking would close say so.",
            View.YouChoose when _status?.Learning is not null => "You can leave these for now. When you start blocking, any that are running stay open until you sort them.",
            View.YouChoose => "Choose for any you know, and leave the rest. The ones that blocking would close say so.",
            View.Sorted => "These are already on a list, or this PC needs them.",
            _ when ready == 0 => finished ? "FocusGuard has finished learning. You can start blocking when you’re ready."
                : _status?.Learning is not null ? "There is nothing to do until FocusGuard has finished learning. It will tell you." : "New suggestions will show up here.",
            _ when finished => "Not sure? Press Accept all first. You can change any of them later.",
            _ => "Not sure? Press Accept all. Change any you don’t agree with first, or later on the Apps page.",
        };
    }

    /// <summary>Says what the names are for and whether they are being sent. Gone once there is nothing to send or wait for.</summary>
    private void ShowHelp()
    {
        var left = _items.Count(i => i is { Send: not null, Sent: false, LeftOut: false });
        var sent = _items.Count(i => i is { Send: not null, Sent: true });
        var show = left + sent > 0 && _view != View.ToSend;
        var one = left + sent == 1;
        _helpTitle.Text = one ? "FocusGuard doesn’t know 1 program yet" : $"FocusGuard doesn’t know {left + sent} programs yet";
        var (names, they) = left == 1 ? ("Its name", "it is") : ("Their names", "they are");
        _helpText.Text = _status switch
        {
            _ when left == 0 => $"{(one ? "Its name was" : "Their names were")} sent to us. Any answer will show here, and you don’t have to do anything.",
            { SendUnknown: true, SendUnknownFrom: { } from } when from > DateTimeOffset.Now => $"{names} will be sent to us after {Format.When(from)}. You can take off any you’d rather keep before then.",
            { SendUnknown: true } when sent > 0 => $"{sent} sent and waiting for an answer, {left} still to send. You don’t have to do anything.",
            { SendUnknown: true } => $"{names} will be sent to us one at a time, so we can teach FocusGuard what {they}.",
            _ => $"Send us {names.ToLowerInvariant()} and we’ll teach FocusGuard what {they}. Nothing is sent until you say so.",
        };
        _help.Visible = show;
        _rows.RowStyles[5].Height = show ? HelpHeight : 0;
        _rows.RowStyles[4].Height = _view is View.ToSend or View.YouChoose ? 84 : 64; // What it says there needs a third line in a small window.
    }

    private async Task AcceptAsync()
    {
        var choices = ToSave();
        if (choices.Count == 0) return;
        _accept.SetBusy("Saving…");
        var response = await _send(new IpcRequest { Command = IpcCommands.AcceptFound, Choices = choices });
        if (IsDisposed) return;
        _accept.SetBusy(null);
        if (!response.Ok) { _say(false, response.Error); return; }
        foreach (var choice in choices) _picked.Remove(choice.Path);
        _chosenView = false;
        if (response.Found is { } found) SetFound(found);
        _say(true, choices.Count == 1 ? "1 program sorted." : $"{choices.Count} programs sorted.");
    }

    private async Task ToggleSendingAsync()
    {
        var on = _status?.SendUnknown != true;
        // The parent has the list in front of them here, so there is no need to wait a day.
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendUnknown, Enabled = on, Confirmed = on });
        _say(response.Ok, response.Ok ? on ? "Names of unknown programs will be sent. Thank you." : "No names will be sent." : response.Error);
    }

    private async Task SetSendAsync(FoundItem item)
    {
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendProgram, ExePath = item.Path, Enabled = item.LeftOut });
        if (IsDisposed) return;
        if (!response.Ok) { _say(false, response.Error); return; }
        _items = _items.Select(i => i.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) ? i with { LeftOut = !item.LeftOut } : i).ToList();
        Fill();
    }
}

/// <summary>The parent picked where one program goes.</summary>
internal sealed class FoundPickedEventArgs(FoundItem item, Group group, string? groupId) : EventArgs
{
    public FoundItem Item { get; } = item;
    public Group Group { get; } = group;
    public string? GroupId { get; } = groupId;
}

/// <summary>
/// The rows of the "What we found" page: icon, name and maker, what it does, and the choice with a menu to change it.
/// For the names to send, each row shows everything that would be sent instead.
/// </summary>
internal sealed class FoundList : Control
{
    private const int RowHeight = 68;
    private const int ChoiceWidth = 200;
    /// <summary>Added for a second and a third line of what a program does.</summary>
    private const int MoreLine = 19;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = RowHeight, LargeChange = RowHeight * 5, Visible = false };
    private readonly ToolTip _tip = new() { InitialDelay = 600, ReshowDelay = 200 };
    private List<(FoundItem Item, (Group Group, string? GroupId)? Choice)> _rows = new();
    private HashSet<string> _sameName = new();
    /// <summary>Where each row starts, and after the last one where they end.</summary>
    private int[] _tops = { 0 };
    private int _hover = -1;

    public FoundList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.CardBg;
        Font = Theme.Body;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();
    }

    public List<AppGroup> Groups { get; set; } = new();
    /// <summary>Shows what would be sent about each program.</summary>
    public bool Sending { get; set; }
    public string EmptyText { get; set; } = "";
    /// <summary>Whether names are sent, and from when.</summary>
    public (bool? On, DateTimeOffset? From) SendingNames { get; set; }

    private NameStatus StageOf(FoundItem item) => UnknownPrograms.StageOf(item, SendingNames.On, SendingNames.From);

    /// <summary>What it does, and where its name has got to when FocusGuard doesn't know it.</summary>
    private string TextFor(FoundItem item) => item.Decided && !item.Answered ? item.What : $"{item.What} {Format.Of(StageOf(item), item.Company is not null)}".TrimEnd();

    public event EventHandler<FoundPickedEventArgs>? Picked;
    public event EventHandler<FoundItem>? NotRight;
    public event EventHandler<FoundItem>? SendChanged;

    public void SetItems(List<(FoundItem Item, (Group Group, string? GroupId)? Choice)> rows)
    {
        _rows = rows;
        _sameName = rows.GroupBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        UpdateScroll();
        Invalidate();
    }

    private int ContentWidth => Width - (_scroll.Visible ? _scroll.Width : 0);

    private void UpdateScroll()
    {
        var visible = Math.Max(1, Height);
        var total = Measure(Width);
        _scroll.Visible = total > visible;
        if (_scroll.Visible) total = Measure(ContentWidth); // The scroll bar takes room, so more lines may wrap.
        _scroll.Maximum = Math.Max(0, total - 1);
        _scroll.LargeChange = visible;
        _scroll.Value = _scroll.Visible ? Math.Min(_scroll.Value, Math.Max(0, total - visible)) : 0;
    }

    /// <summary>Works out where the rows go at this width, and how tall they are together.</summary>
    private int Measure(int width)
    {
        var room = ChoiceBounds(new Rectangle(0, 0, width, RowHeight)).X - TextLeft - 12;
        _tops = new int[_rows.Count + 1];
        for (var i = 0; i < _rows.Count; i++)
        {
            var more = Sending ? 0 : TextRenderer.MeasureText(TextFor(_rows[i].Item), Theme.Body, new Size(Math.Max(1, room), 0), TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height / Theme.Body.Height - 1;
            _tops[i + 1] = _tops[i] + RowHeight + Math.Clamp(more, 0, 2) * MoreLine;
        }
        return _tops[^1];
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_scroll.Visible) _scroll.Value = Math.Clamp(_scroll.Value - Math.Sign(e.Delta) * RowHeight * 2, 0, Math.Max(0, _tops[^1] - Height));
    }

    private int RowAt(int y)
    {
        var at = y + _scroll.Value;
        for (var i = 0; i < _rows.Count; i++) if (at >= _tops[i] && at < _tops[i + 1]) return i;
        return -1;
    }

    private Rectangle RowBounds(int i) => new(0, _tops[i] - _scroll.Value, ContentWidth, _tops[i + 1] - _tops[i]);
    private static Rectangle ChoiceBounds(Rectangle row) => new(row.Right - ChoiceWidth - 12, row.Y + 8, ChoiceWidth, 30);
    private static Rectangle NotRightBounds(Rectangle row) => new(row.Right - ChoiceWidth - 12, row.Y + 42, ChoiceWidth, 18);

    private const int TextLeft = 62;

    /// <summary>What to press to choose: the box with the menu, or "Take off" in the list to send.</summary>
    private Rectangle PressBounds(int i) => Sending ? NotRightBounds(RowBounds(i)) : ChoiceBounds(RowBounds(i));

    private bool CanChoose(FoundItem item) => Sending ? !item.Sent && !item.Answered : !item.AlwaysOpen;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var i = RowAt(e.Y);
        Cursor = i >= 0 && ((PressBounds(i).Contains(e.Location) && CanChoose(_rows[i].Item)) || (!Sending && NotRightBounds(RowBounds(i)).Contains(e.Location)))
            ? Cursors.Hand : Cursors.Default;
        if (i == _hover) return;
        _hover = i;
        // Three lines may be too few in a narrow window, so the tip has all of it.
        _tip.SetToolTip(this, i < 0 ? "" : Sending ? "" : $"{TextFor(_rows[i].Item)}{Environment.NewLine}{_rows[i].Item.Path}");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        _tip.SetToolTip(this, "");
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        var i = RowAt(e.Y);
        if (i < 0) return;
        var (item, choice) = _rows[i];
        if (!Sending && e.Button == MouseButtons.Left && NotRightBounds(RowBounds(i)).Contains(e.Location)) { NotRight?.Invoke(this, item); return; }
        var button = PressBounds(i);
        if (!CanChoose(item) || (e.Button == MouseButtons.Left && !button.Contains(e.Location))) return;
        if (Sending) { SendChanged?.Invoke(this, item); return; }

        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        void Add(string text, Group group, string? groupId) => menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => Picked?.Invoke(this, new FoundPickedEventArgs(item, group, groupId)))
        {
            Font = choice == (group, groupId) ? Theme.BodyBold : Theme.Body,
        });
        Add("Leave open", Group.Always, null);
        foreach (var g in Groups) Add(g.Label, Group.Scheduled, g.Id);
        Add("Block", Group.Blocked, null);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, e.Button == MouseButtons.Right ? e.Location : new Point(button.X, button.Bottom + 2));
    }

    private (Color Fore, Color Back, string Text) Pill(FoundItem item, (Group Group, string? GroupId)? choice)
    {
        if (Sending)
            return StageOf(item) switch
            {
                { Stage: NameStage.Answered } => (Theme.Ok, Theme.OkBg, "Answered"),
                { Stage: NameStage.Waiting } => (Theme.Warn, Theme.WarnBg, "Waiting for an answer"),
                { Stage: NameStage.LeftOut } => (Theme.Neutral, Theme.NeutralBg, "Won’t be sent"),
                { Stage: NameStage.Due, Due: { } due } when due > DateTimeOffset.Now => (Theme.Ok, Theme.OkBg, $"Sends after {Format.When(due)}"),
                { Stage: NameStage.Due } => (Theme.Ok, Theme.OkBg, "Waiting to be sent"),
                _ => (Theme.Neutral, Theme.NeutralBg, "Not sent"),
            };
        if (item.AlwaysOpen) return (Theme.Ok, Theme.OkBg, "Always open");
        if (choice is not { } c) return (Theme.Neutral, Theme.NeutralBg, StageOf(item).CanWait ? "You can wait" : "Choose…");
        return c.Group switch
        {
            Group.Always => (Theme.Ok, Theme.OkBg, "Leave open"),
            Group.Blocked => (Theme.Stop, Theme.StopBg, "Block"),
            _ when Groups.FirstOrDefault(g => g.Id == c.GroupId) is { } g => g.AlwaysAllowed ? (Theme.Ok, Theme.OkBg, g.Label) : (Theme.Warn, Theme.WarnBg, g.Label),
            _ => (Theme.Warn, Theme.WarnBg, "At set times"),
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(0, 0, ContentWidth, 90), Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        const TextFormatFlags line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        const TextFormatFlags lines = TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        using var border = new Pen(Theme.Border);
        for (var i = Math.Max(0, RowAt(0)); i < _rows.Count && RowBounds(i).Y < Height; i++)
        {
            var (item, choice) = _rows[i];
            var row = RowBounds(i);
            if (i == _hover)
                using (var hover = new SolidBrush(Theme.WindowBg)) g.FillRectangle(hover, row);
            if (i < _rows.Count - 1) g.DrawLine(border, row.X + 16, row.Bottom - 1, row.Right - 16, row.Bottom - 1);

            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(AppIcons.For(item.Path, item.Name, 32), row.X + 16, row.Y + 16, 32, 32);

            var x = row.X + TextLeft;
            var width = ChoiceBounds(row).X - x - 12;
            var name = item is { Send: { } sent } && Sending ? sent.Name : item.Name;
            var company = item.Company ?? "No company has signed it";
            // Two programs of one name, such as Firefox and its private window: the file tells them apart.
            if (!Sending && _sameName.Contains(item.Name)) company = $"{Path.GetFileName(item.Path)}, {company}";
            var nameWidth = Math.Min(width, TextRenderer.MeasureText(g, name, Theme.BodyBold, Size.Empty, TextFormatFlags.NoPrefix).Width + 2);
            TextRenderer.DrawText(g, name, Theme.BodyBold, new Rectangle(x, row.Y + 5, nameWidth, 22), Theme.Text, line);
            if (width - nameWidth > 60) TextRenderer.DrawText(g, company, Theme.Hint, new Rectangle(x + nameWidth + 4, row.Y + 6, width - nameWidth - 4, 22), Theme.TextSecondary, line);
            var (what, note) = Sending && item.Send is null ? (item.What, "This is on FocusGuard’s list now")
                : Sending ? ($"{(item.Send!.Version.Length > 0 ? $"Version {item.Send.Version}. " : "")}Kind of folder: {item.Send.Folder}", $"File fingerprint: {item.Send.Sha256}")
                : (TextFor(item), item.WouldClose && !item.Decided ? "Blocking would close this one" : "");
            TextRenderer.DrawText(g, what, Theme.Body, new Rectangle(x, row.Y + 25, width, row.Height - 48), Theme.Text, row.Height > RowHeight ? lines : line);
            TextRenderer.DrawText(g, note, Theme.Hint, new Rectangle(x, row.Bottom - 23, width, 17), Sending ? Theme.TextSecondary : Theme.Warn, line);

            var (fore, back, text) = Pill(item, choice);
            var button = ChoiceBounds(row);
            if (CanChoose(item) && !Sending)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.Rounded(new Rectangle(button.X, button.Y, button.Width - 1, button.Height - 1), 6);
                using var white = new SolidBrush(Color.White);
                g.FillPath(white, path);
                g.DrawPath(border, path);
            }
            Theme.DrawPill(g, Rectangle.Inflate(button, -4, -3), fore, back, text, Theme.Hint);
            if (CanChoose(item))
            {
                if (Sending)
                    TextRenderer.DrawText(g, item.LeftOut ? "Put back" : "Take off", Theme.Hint, new Rectangle(button.X, row.Y + 42, ChoiceWidth, 18), Theme.Accent, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                else
                    using (var chevron = Theme.Icon(9f))
                        TextRenderer.DrawText(g, Theme.Glyph.ChevronDown, chevron, new Rectangle(button.Right - 28, button.Y, 24, button.Height), Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if (!Sending) TextRenderer.DrawText(g, "Not right?", Theme.Hint, NotRightBounds(row), Theme.Accent, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }
}
