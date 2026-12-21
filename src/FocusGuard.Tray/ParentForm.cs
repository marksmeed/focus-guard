using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The parent panel on the PC. Every action is checked against the PIN by the service.</summary>
internal sealed class ParentForm : Form
{
    private sealed record Choice(string Label, string? RuleId)
    {
        public override string ToString() => Label;
    }

    private readonly Label _status = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly ListBox _requests = new() { Height = 70, Dock = DockStyle.Fill };
    private readonly TextBox _pin = new() { UseSystemPasswordChar = true, Width = 120, MaxLength = 12 };
    private readonly ComboBox _action = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly ComboBox _item = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly NumericUpDown _minutes = new() { Minimum = 5, Maximum = 720, Increment = 15, Value = 30, Width = 80 };
    private readonly Button _toggle = new() { AutoSize = true };
    private readonly RadioButton _blockUnlisted = new() { Text = "Block everything not on a list (stricter)", AutoSize = true };
    private readonly RadioButton _allowUnlisted = new() { Text = "Allow everything except what I block", AutoSize = true };
    private bool _updatingRadios;
    private readonly ListView _seen = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
        Width = 420, Height = 180,
    };
    private readonly Label _message = new() { AutoSize = true, ForeColor = Color.DarkRed, MaximumSize = new Size(380, 0) };
    private StatusInfo? _last;

    public ParentForm()
    {
        Text = "FocusGuard – Parent";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _action.Items.AddRange(new object[] { "Free time (allow everything)", "Homework mode (school apps only)", "Unlock one app or site" });
        _action.SelectedIndex = 0;
        _action.SelectedIndexChanged += (_, _) => _item.Enabled = _action.SelectedIndex == 2;
        _item.Enabled = false;

        _seen.Columns.Add("App", 150);
        _seen.Columns.Add("Group now", 120);
        _seen.Columns.Add("Starts", 50);
        _seen.Columns.Add("Last seen", 80);
        _toggle.Click += async (_, _) =>
        {
            if (_last is null) return;
            var turnOn = !_last.Enabled;
            await SendWithPinAsync(new IpcRequest { Command = IpcCommands.SetEnabled, Enabled = turnOn },
                turnOn ? "Blocking is on." : "Blocking is off (setup mode).");
        };
        async Task SetDefault(Group group)
        {
            if (_updatingRadios) return;
            await SendWithPinAsync(new IpcRequest { Command = IpcCommands.SetDefaultGroup, Group = group },
                group == Group.Always ? "Apps on no list are now allowed." : "Apps on no list are now blocked.");
            if (_last is not null) ShowStatus(_last); // Puts the radio back if the PIN was wrong.
        }
        _blockUnlisted.CheckedChanged += async (_, _) => { if (_blockUnlisted.Checked) await SetDefault(Group.Blocked); };
        _allowUnlisted.CheckedChanged += async (_, _) => { if (_allowUnlisted.Checked) await SetDefault(Group.Always); };

        var allowSeen = new Button { Text = "Always allow", AutoSize = true };
        allowSeen.Click += async (_, _) => await SetSeenGroupAsync(Group.Always);
        var blockSeen = new Button { Text = "Block", AutoSize = true };
        blockSeen.Click += async (_, _) => await SetSeenGroupAsync(Group.Blocked);

        var approve = new Button { Text = "Approve selected request", AutoSize = true };
        approve.Click += async (_, _) => await ApproveAsync();
        var start = new Button { Text = "Start", AutoSize = true };
        start.Click += async (_, _) => await StartAsync();
        var endAll = new Button { Text = "End all overrides", AutoSize = true };
        endAll.Click += async (_, _) => await SendWithPinAsync(new IpcRequest { Command = IpcCommands.ClearOverrides }, "All overrides ended.");
        var changePin = new Button { Text = "Change PIN…", AutoSize = true };
        changePin.Click += async (_, _) => await ChangePinAsync();

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(string label, Control control)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 0) });
            grid.Controls.Add(control);
        }

        grid.Controls.Add(_status);
        grid.SetColumnSpan(_status, 2);
        grid.Controls.Add(_toggle);
        grid.SetColumnSpan(_toggle, 2);
        var defaults = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 6, 0, 0) };
        defaults.Controls.Add(new Label { Text = "Apps and sites on no list (enter PIN first):", AutoSize = true });
        defaults.Controls.AddRange(new Control[] { _blockUnlisted, _allowUnlisted });
        grid.Controls.Add(defaults);
        grid.SetColumnSpan(defaults, 2);
        var seenLabel = new Label { Text = "Apps seen on this PC (newest first). Select some, then:", AutoSize = true, Margin = new Padding(0, 8, 0, 2) };
        grid.Controls.Add(seenLabel);
        grid.SetColumnSpan(seenLabel, 2);
        grid.Controls.Add(_seen);
        grid.SetColumnSpan(_seen, 2);
        var seenButtons = new FlowLayoutPanel { AutoSize = true };
        seenButtons.Controls.AddRange(new Control[] { allowSeen, blockSeen });
        grid.Controls.Add(seenButtons);
        grid.SetColumnSpan(seenButtons, 2);
        Row("Requests:", _requests);
        grid.Controls.Add(new Label());
        grid.Controls.Add(approve);
        Row("Parent PIN:", _pin);
        Row("Allow:", _action);
        Row("App or site:", _item);
        Row("For (minutes):", _minutes);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange(new Control[] { start, endAll, changePin });
        grid.Controls.Add(buttons);
        grid.SetColumnSpan(buttons, 2);
        grid.Controls.Add(_message);
        grid.SetColumnSpan(_message, 2);
        Controls.Add(grid);
        AcceptButton = start;
    }

    public void ShowStatus(StatusInfo status)
    {
        _status.Text = Format.Status(status);
        _toggle.Text = status.Enabled ? "Turn blocking off (setup mode)" : "Turn blocking on";
        _updatingRadios = true;
        _blockUnlisted.Checked = status.DefaultGroup != Group.Always;
        _allowUnlisted.Checked = status.DefaultGroup == Group.Always;
        _updatingRadios = false;
        ShowSeenApps(status.SeenApps);
        if (!status.PinSet) _message.Text = "No parent PIN yet. Use Change PIN to set one.";

        var requests = status.PendingRequests.Select(r => $"{r.ItemName}: {r.Minutes} min (asked {Format.When(r.At)})").ToList();
        if (!_requests.Items.Cast<string>().SequenceEqual(requests))
        {
            _requests.Items.Clear();
            _requests.Items.AddRange(requests.Cast<object>().ToArray());
        }

        var rulesChanged = _last is null || !_last.Rules.SequenceEqual(status.Rules);
        _last = status;
        if (!rulesChanged) return;
        _item.Items.Clear();
        foreach (var r in status.Rules.Where(r => r.Group != Group.Always))
            _item.Items.Add(new Choice(r.Name, r.Id));
        _item.Items.Add(new Choice("Everything not on a list", RuleEngine.UnlistedRuleId));
        _item.SelectedIndex = 0;
    }

    private void ShowSeenApps(List<SeenApp> apps)
    {
        var selected = _seen.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = apps.Select(a => new ListViewItem(new[]
        {
            a.ExeName,
            a.RuleName is { Length: > 0 } name ? $"{a.Group} ({name})" : $"{a.Group} (not listed)",
            a.Starts.ToString(),
            Format.When(a.LastSeen),
        }) { Tag = a.Path, ToolTipText = a.Path }).ToArray();

        var current = _seen.Items.Cast<ListViewItem>().Select(i => string.Join("|", i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x => x.Text)));
        var next = rows.Select(i => string.Join("|", i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x => x.Text)));
        if (current.SequenceEqual(next)) return;

        _seen.BeginUpdate();
        _seen.Items.Clear();
        _seen.Items.AddRange(rows);
        foreach (ListViewItem item in _seen.Items) item.Selected = selected.Contains((string)item.Tag!);
        _seen.EndUpdate();
    }

    private async Task SetSeenGroupAsync(Group group)
    {
        var paths = _seen.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToList();
        if (paths.Count == 0)
        {
            _message.Text = "Select one or more apps in the list first.";
            return;
        }
        var pin = _pin.Text;
        foreach (var path in paths)
        {
            var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SetAppGroup, ExePath = path, Group = group, Pin = pin });
            if (!response.Ok)
            {
                _message.ForeColor = Color.DarkRed;
                _message.Text = response.Error;
                return;
            }
            if (response.Status is not null) ShowStatus(response.Status);
        }
        _message.ForeColor = Color.DarkGreen;
        _message.Text = group == Group.Always ? $"{paths.Count} app(s) always allowed." : $"{paths.Count} app(s) blocked.";
        _pin.Clear();
    }

    private async Task StartAsync()
    {
        var kind = _action.SelectedIndex switch
        {
            0 => OverrideKind.FreeTime,
            1 => OverrideKind.HomeworkMode,
            _ => OverrideKind.UnlockItem,
        };
        var ruleId = kind == OverrideKind.UnlockItem ? (_item.SelectedItem as Choice)?.RuleId : null;
        await SendWithPinAsync(
            new IpcRequest { Command = IpcCommands.StartOverride, Kind = kind, RuleId = ruleId, Minutes = (int)_minutes.Value },
            "Done.");
    }

    private async Task ApproveAsync()
    {
        if (_last is null || _requests.SelectedIndex < 0 || _requests.SelectedIndex >= _last.PendingRequests.Count)
        {
            _message.Text = "Pick a request first.";
            return;
        }
        var request = _last.PendingRequests[_requests.SelectedIndex];
        await SendWithPinAsync(
            new IpcRequest { Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem, RuleId = request.RuleId, Minutes = request.Minutes },
            $"{request.ItemName} allowed for {request.Minutes} minutes.");
    }

    private async Task ChangePinAsync()
    {
        using var dialog = new NewPinDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await SendWithPinAsync(new IpcRequest { Command = IpcCommands.SetPin, NewPin = dialog.NewPin }, "PIN changed.");
    }

    private async Task SendWithPinAsync(IpcRequest request, string successMessage)
    {
        UseWaitCursor = true;
        var response = await PipeClient.SendAsync(request with { Pin = _pin.Text });
        UseWaitCursor = false;
        _message.ForeColor = response.Ok ? Color.DarkGreen : Color.DarkRed;
        _message.Text = response.Ok ? successMessage : response.Error;
        if (response.Ok)
        {
            _pin.Clear();
            if (response.Status is not null) ShowStatus(response.Status);
        }
    }
}

internal sealed class NewPinDialog : Form
{
    private readonly TextBox _first = new() { UseSystemPasswordChar = true, Width = 120, MaxLength = 12 };
    private readonly TextBox _second = new() { UseSystemPasswordChar = true, Width = 120, MaxLength = 12 };

    public string NewPin => _first.Text;

    public NewPinDialog()
    {
        Text = "New parent PIN";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var ok = new Button { Text = "OK", AutoSize = true };
        ok.Click += (_, _) =>
        {
            if (_first.Text != _second.Text) { MessageBox.Show(this, "The PINs don't match."); return; }
            try { PinHasher.ValidatePin(_first.Text); }
            catch (ArgumentException ex) { MessageBox.Show(this, ex.Message); return; }
            DialogResult = DialogResult.OK;
        };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        grid.Controls.Add(new Label { Text = "New PIN (4–12 digits):", AutoSize = true });
        grid.Controls.Add(_first);
        grid.Controls.Add(new Label { Text = "Repeat it:", AutoSize = true });
        grid.Controls.Add(_second);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        grid.Controls.Add(buttons);
        grid.SetColumnSpan(buttons, 2);
        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
