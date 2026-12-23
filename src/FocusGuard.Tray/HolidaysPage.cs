using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The Parent panel's Holidays page: school holidays and one-off days, when weekend times apply.</summary>
internal sealed class HolidaysPage : UserControl
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;
    private readonly TextBox _name = new() { Width = 360, MaxLength = SpecialDays.MaxNameLength, Font = Theme.Body, AccessibleName = "Name", PlaceholderText = "Christmas holidays, birthday…" };
    private readonly DateTimePicker _from = Picker("First day"), _to = Picker("Last day");
    private readonly FlatButton _add = new("Add", FlatButton.Kind.Primary) { Margin = new Padding(0, 22, 0, 0) };
    private readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.CardBg };
    private string _shown = "?";

    /// <summary>A holiday was added or removed, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    private static DateTimePicker Picker(string name) => new()
    {
        Format = DateTimePickerFormat.Custom, CustomFormat = "ddd d MMM yyyy", Width = 180, Font = Theme.Body, AccessibleName = name, MinDate = DateTime.Today.AddDays(-1),
    };

    public HolidaysPage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        (_ask, _say) = (ask, say);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = new Padding(0, 0, 0, 10) };
        head.Controls.Add(new Label { Text = "Holidays", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 2) });
        var about = Theme.Label("For school holidays, or one day such as a birthday. On these days your Saturday times and limits apply, including Account hours, and homework mode doesn’t start by itself. Your usual rules come back afterwards. Blocked apps and websites stay blocked. Your child sees the name on the day.", Theme.Body, Theme.TextSecondary);
        head.Controls.Add(about);

        _from.Value = _to.Value = DateTime.Today;
        // The last day follows the first, so one day needs only one choice.
        _from.ValueChanged += (_, _) => { if (_to.Value.Date < _from.Value.Date) _to.Value = _from.Value; };
        _add.Click += async (_, _) => await AddAsync();
        // Two fixed lines rather than one wrapping row: a wrapping row doesn't tell the card it got taller,
        // so the second line was cut off at the panel's usual width.
        var dates = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(0, 8, 0, 0) };
        dates.Controls.AddRange(new Control[] { Field("First day", _from), Field("Last day", _to), _add });
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.CardBg };
        row.Controls.AddRange(new Control[] { Field("Name", _name), dates });
        var add = new Card { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 12) };
        add.Controls.Add(row);

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), Margin = Padding.Empty };
        card.Controls.Add(_list);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.WindowBg };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(head, 0, 0);
        layout.Controls.Add(add, 0, 1);
        layout.Controls.Add(card, 0, 2);
        layout.Resize += (_, _) => about.MaximumSize = new Size(Math.Max(200, layout.ClientSize.Width - LogicalToDeviceUnits(12)), 0);
        Controls.Add(layout);
        ShowDays(new());
    }

    private static Control Field(string label, Control box)
    {
        var field = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(0, 0, 14, 0) };
        field.Controls.Add(Theme.Label(label, Theme.Hint, Theme.TextSecondary));
        field.Controls.Add(box);
        return field;
    }

    public void ShowStatus(StatusInfo status) => ShowDays(status.SpecialDays);

    private void ShowDays(List<SpecialDay> days)
    {
        var shown = DateTime.Today.ToString("d") + string.Join("|", days);
        if (_shown == shown) return; // The status comes every few seconds.
        _shown = shown;
        _list.SuspendLayout();
        foreach (var old in _list.Controls.Cast<Control>().ToList()) old.Dispose();
        _list.Controls.Add(Theme.Label(days.Count == 0 ? "No holidays yet" : "Your holidays", Theme.CardTitle));
        if (days.Count == 0) _list.Controls.Add(Theme.Label("Add the next school holiday above.", Theme.Body, Theme.TextSecondary));
        foreach (var day in days)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(0, 4, 0, 4) };
            var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, MinimumSize = new Size(LogicalToDeviceUnits(360), 0) };
            var name = Theme.Label(day.Name, Theme.BodyBold);
            name.UseMnemonic = false;
            text.Controls.Add(name);
            var on = day.From <= DateOnly.FromDateTime(DateTime.Today);
            text.Controls.Add(Theme.Label(SpecialDays.Dates(day) + (on ? ". On now" : ""), Theme.Body, on ? Theme.Ok : Theme.TextSecondary));
            var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { AccessibleName = $"Remove {day.Name}" };
            remove.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.RemoveSpecialDay, SpecialDay = day }, $"{day.Name} removed.");
            row.Controls.AddRange(new Control[] { text, remove });
            _list.Controls.Add(row);
        }
        _list.ResumeLayout();
    }

    private async Task AddAsync()
    {
        var day = new SpecialDay { Name = _name.Text, From = DateOnly.FromDateTime(_from.Value), To = DateOnly.FromDateTime(_to.Value) };
        _add.Enabled = false;
        var ok = await SendAsync(new IpcRequest { Command = IpcCommands.AddSpecialDay, SpecialDay = day }, "Added. Your Saturday times apply on those days.");
        if (IsDisposed) return;
        _add.Enabled = true;
        if (ok) _name.Text = "";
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
