using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The Parent panel's Account hours page: when the child's account can be used, and whether it locks at other times.</summary>
internal sealed class PcTimePage : UserControl
{
    /// <summary>Asks the service with the PIN and returns its answer.</summary>
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;

    private readonly ToggleSwitch _on = new() { Margin = PxPad(0, 3, 10, 0) };
    private readonly WeekGrid _grid = new() { Dock = DockStyle.Fill };
    private readonly Label _summary = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(3, 0, 3, 4) };
    private readonly Label _about = Theme.Label(PcHours.About(Array.Empty<string>(), others: false), Theme.Body, Theme.TextSecondary);
    private readonly Label _hint = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary };
    private readonly FlatButton _save = new("Save changes", FlatButton.Kind.Primary);
    private StatusInfo? _last;
    private bool _dirty;
    public bool HasUnsaved => _dirty;

    /// <summary>The hours were saved, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    public PcTimePage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        _ask = ask;
        _say = say;
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = PxPad(0, 0, 0, 10) };
        head.Controls.Add(new Label { Text = PcHours.Name, Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 0, 0, 2) });
        head.Controls.Add(_about);

        var onRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(38), WrapContents = false, BackColor = Theme.CardBg };
        var onText = new Label { Text = "Lock the account at other times", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(0, 8, 0, 0) };
        _on.AccessibleName = onText.Text;
        _on.Toggled += (_, _) => { _on.Checked = !_on.Checked; Change(); };
        onRow.Controls.AddRange(new Control[] { _on, onText });
        const string help = "At other times your child's account is locked. It isn't signed out, so nothing they had open is lost. Accounts FocusCollie doesn't limit aren't affected.";
        var tip = new ToolTip();
        tip.SetToolTip(_on, help);
        tip.SetToolTip(onText, help);

        var presets = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(40), FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.CardBg };
        var afterSchool = new FlatButton("After school");
        var weekends = new FlatButton("Weekends");
        var clear = new FlatButton("Clear");
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        afterSchool.Click += (_, _) => _grid.Fill(weekdays, new TimeOnly(16, 0), new TimeOnly(19, 30));
        weekends.Click += (_, _) => _grid.Fill(new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new TimeOnly(9, 0), new TimeOnly(20, 0));
        clear.Click += (_, _) => _grid.ClearAll();
        tip.SetToolTip(afterSchool, "Adds Monday to Friday, 16:00 to 19:30");
        tip.SetToolTip(weekends, "Adds Saturday and Sunday, 09:00 to 20:00");
        presets.Controls.AddRange(new Control[] { clear, weekends, afterSchool });

        var info = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(64), FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        info.Controls.AddRange(new Control[] { _summary, _hint });
        // As tall as its text, which takes more lines in a small window or with many times.
        info.Layout += (_, _) =>
        {
            var room = new Size(Math.Max(Px(200), info.ClientSize.Width - Px(8)), 0);
            _summary.MaximumSize = _hint.MaximumSize = room;
            var height = info.Padding.Vertical + new[] { _summary, _hint }.Sum(l => l.GetPreferredSize(room).Height + l.Margin.Vertical) + LogicalToDeviceUnits(6);
            if (info.Height == height) return;
            info.Height = height;
            // A page shown while its parent's layout is held (ParentForm.ShowPage) misses this change, so the grid above
            // would keep its old height and run under these lines. Lay the card out again once that is over.
            if (info.IsHandleCreated) info.BeginInvoke(() => info.Parent?.PerformLayout());
        };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        buttons.Controls.Add(_save);
        _save.Click += async (_, _) => await SaveAsync();

        var gridHolder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.CardBg, Padding = PxPad(0, 10, 0, 0) };
        gridHolder.Controls.Add(_grid);
        _grid.Changed += (_, _) => Change();

        var card = new Card { Dock = DockStyle.Fill, Padding = PxPad(16, 12, 16, 12), Margin = Padding.Empty };
        card.Controls.AddRange(new Control[] { gridHolder, info, buttons, presets, onRow });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.WindowBg };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(head, 0, 0);
        layout.Controls.Add(card, 0, 1);
        Controls.Add(layout);

        ShowHours(PcHours.Starter);
    }

    /// <summary>Shows the saved hours, unless there are changes here that aren't saved yet.</summary>
    public void ShowStatus(StatusInfo status)
    {
        _last = status;
        _about.Text = PcHours.About(status.LimitedAccounts, status.OtherAccounts);
        if (_dirty) ShowSummary();
        else ShowHours(status.PcHours ?? PcHours.Starter);
    }

    private void ShowHours(PcHours hours)
    {
        _on.Checked = hours.On;
        _grid.SetWindows(hours.Schedule);
        ShowSummary();
    }

    private void Change()
    {
        _dirty = true;
        ShowSummary();
    }

    private void ShowSummary()
    {
        var windows = _grid.GetWindows();
        _grid.Dimmed = !_on.Checked;
        _save.SetText(_dirty ? "Save changes" : "Saved");
        _save.Enabled = _dirty;
        _summary.Text = windows.Count == 0 ? "Paint at least one time when the account can be used."
            : (_on.Checked ? "The account can be used: " : "Off, so the account can be used at any time. Times chosen: ") + string.Join(" · ", windows.Select(Format.Times));
        _hint.Text = _on.Checked && _last is { Enabled: false } ? "This starts once blocking is turned on, on the Now page."
            : "Your child gets a warning 10 minutes and 1 minute before it locks, and can ask you for more time.";
    }

    private async Task SaveAsync()
    {
        var hours = new PcHours { On = _on.Checked, Schedule = _grid.GetWindows() };
        var request = new IpcRequest { Command = IpcCommands.SetPcHours, PcHours = hours };
        var response = await _ask(request);
        if (response.Confirm is { } question && !IsDisposed)
        {
            if (MessageBox.Show(this, question, "FocusCollie", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            response = await _ask(request with { Confirmed = true });
        }
        if (IsDisposed) return;
        if (!response.Ok) { _say(false, response.Error); return; }
        _dirty = false;
        if (response.Status is { } status) Saved?.Invoke(this, status);
        _say(true, hours.On ? "Account hours saved. Outside these times your child's account is locked." : "Account hours saved. They are off, so the account can be used at any time.");
    }
}
