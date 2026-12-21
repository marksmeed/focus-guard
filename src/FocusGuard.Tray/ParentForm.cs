using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The parent panel on the PC, in plain sections: what is happening now, blocking on/off, extra time,
/// requests, and the apps list. Every action is checked against the PIN by the service.
/// </summary>
internal sealed class ParentForm : Form
{
    private const int PanelWidth = 480;
    private static readonly TimeSpan IdleLock = TimeSpan.FromMinutes(10);
    private static readonly int[] Durations = { 15, 30, 45, 60, 90, 120, 180 };

    private sealed record Choice(string Label, string? Value)
    {
        public override string ToString() => Label;
    }

    private string _pin;
    private readonly System.Windows.Forms.Timer _idle = new() { Interval = 30_000 };
    private DateTime _lastActivity = DateTime.Now;
    private StatusInfo? _last;
    private List<SeenApp> _allSeen = new();
    private bool _updatingRadios;

    // Now
    // A slim strip across the top: grows only as tall as its text, always the full panel width.
    private readonly FlowLayoutPanel _banner = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
        Padding = new Padding(8, 6, 8, 6), Margin = new Padding(0, 0, 0, 8),
        MinimumSize = new Size(PanelWidth, 0), MaximumSize = new Size(PanelWidth, 0),
    };
    private readonly Label _bannerText = new() { AutoSize = true, MaximumSize = new Size(PanelWidth - 130, 0), Font = Bold(), Margin = new Padding(0, 6, 6, 0) };
    private readonly Button _bannerEnd = new() { Text = "End it now", AutoSize = true };

    // Blocking
    private readonly Label _blockingText = new() { AutoSize = true, MaximumSize = new Size(PanelWidth - 30, 0) };
    private readonly Button _toggle = new() { AutoSize = true };
    private readonly RadioButton _blockUnlisted = new() { Text = "Blocked (stricter)", AutoSize = true };
    private readonly RadioButton _allowUnlisted = new() { Text = "Allowed, except apps I block", AutoSize = true };

    // Extra time
    private readonly ComboBox _duration = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly Button _freeTime = new() { AutoSize = true };
    private readonly Button _homework = new() { AutoSize = true };
    private readonly ComboBox _item = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly Button _unlock = new() { AutoSize = true };

    // Requests
    private readonly ListBox _requests = new() { Width = PanelWidth - 30, Height = 60 };
    private readonly Button _approve = new() { Text = "Allow the selected request", AutoSize = true };

    // Apps
    private readonly TextBox _search = new() { Width = 290, PlaceholderText = "Search apps…" };
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ListView _seen = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
        Width = PanelWidth - 30, Height = 300,
    };

    // About
    private readonly Label _version = new() { AutoSize = true, MaximumSize = new Size(PanelWidth - 150, 0), Margin = new Padding(0, 8, 6, 0), ForeColor = SystemColors.GrayText };

    private readonly Label _message = new() { AutoSize = true, MaximumSize = new Size(PanelWidth, 0), Margin = new Padding(0, 6, 0, 0) };

    private static Font Bold() => new(SystemFonts.MessageBoxFont!, FontStyle.Bold);

    /// <param name="pin">The PIN the parent typed to open the panel; the service checks it again on every change.</param>
    public ParentForm(string pin)
    {
        _pin = pin;
        Text = "FocusGuard – Parent";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _idle.Tick += (_, _) => { if (DateTime.Now - _lastActivity > IdleLock) Close(); };
        _idle.Start();
        FormClosed += (_, _) => _idle.Dispose();

        // The status strip sits above two tabs, so the window stays a sensible size on any screen.
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        page.Controls.Add(BuildBanner());

        var tabs = new TabControl { Size = new Size(PanelWidth + 30, 470), Margin = new Padding(0, 0, 0, 6) };
        tabs.TabPages.Add(Tab("Rules and extra time", BuildBlockingSection(), BuildExtraTimeSection(), BuildRequestsSection()));
        tabs.TabPages.Add(Tab("Apps on this PC", BuildAppsSection()));
        page.Controls.Add(tabs);

        var changePin = new Button { Text = "Change PIN…", AutoSize = true };
        changePin.Click += async (_, _) => await ChangePinAsync();
        var checkUpdates = new Button { Text = "Check for updates", AutoSize = true };
        checkUpdates.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.CheckForUpdates }, "Checking for updates…");
        var footer = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        footer.Controls.AddRange(new Control[] { changePin, checkUpdates, _version });
        page.Controls.Add(footer);
        page.Controls.Add(_message);
        Controls.Add(page);
    }

    private static TabPage Tab(string title, params Control[] sections)
    {
        var tab = new TabPage(title) { AutoScroll = true, Padding = new Padding(6) };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Location = new Point(6, 6) };
        stack.Controls.AddRange(sections);
        tab.Controls.Add(stack);
        return tab;
    }

    private Control BuildBanner()
    {
        _banner.Controls.AddRange(new Control[] { _bannerText, _bannerEnd });
        _banner.Visible = false;
        _bannerEnd.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.ClearOverrides }, "Ended. Normal rules apply again.");
        return _banner;
    }

    private Control BuildBlockingSection()
    {
        var box = Section("Blocking");
        var body = Stack();
        _toggle.Click += async (_, _) =>
        {
            if (_last is null) return;
            var turnOn = !_last.Enabled;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetEnabled, Enabled = turnOn },
                turnOn ? "Blocking is on." : "Blocking is off. Nothing will be closed.");
        };

        async Task SetDefault(Group group)
        {
            if (_updatingRadios) return;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetDefaultGroup, Group = group },
                group == Group.Always ? "Apps on no list are now allowed." : "Apps on no list are now blocked.");
            if (_last is not null) ShowStatus(_last); // Puts the radio back if it failed.
        }
        _blockUnlisted.CheckedChanged += async (_, _) => { if (_blockUnlisted.Checked) await SetDefault(Group.Blocked); };
        _allowUnlisted.CheckedChanged += async (_, _) => { if (_allowUnlisted.Checked) await SetDefault(Group.Always); };

        var radios = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        radios.Controls.Add(new Label { Text = "Apps that aren't on any list are:", AutoSize = true, Margin = new Padding(0, 4, 6, 0) });
        var radioStack = Stack();
        radioStack.Controls.AddRange(new Control[] { _blockUnlisted, _allowUnlisted });
        radios.Controls.Add(radioStack);

        body.Controls.AddRange(new Control[] { _blockingText, _toggle, radios });
        box.Controls.Add(body);
        return box;
    }

    private Control BuildExtraTimeSection()
    {
        var box = Section("Give extra time");
        var body = Stack();

        foreach (var m in Durations) _duration.Items.Add(new Choice(m < 60 ? $"{m} minutes" : m % 60 == 0 ? $"{m / 60} hour{(m == 60 ? "" : "s")}" : $"{m / 60}h {m % 60}m", m.ToString()));
        _duration.SelectedIndex = 1;
        _duration.SelectedIndexChanged += (_, _) => UpdateDurationLabels();

        var durationRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        durationRow.Controls.Add(new Label { Text = "For how long:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        durationRow.Controls.Add(_duration);

        _freeTime.Click += async (_, _) => await StartOverrideAsync(OverrideKind.FreeTime, null);
        _homework.Click += async (_, _) => await StartOverrideAsync(OverrideKind.HomeworkMode, null);
        _unlock.Click += async (_, _) => await StartOverrideAsync(OverrideKind.UnlockItem, (_item.SelectedItem as Choice)?.Value);

        var unlockRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        unlockRow.Controls.Add(new Label { Text = "Just one app:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        unlockRow.Controls.AddRange(new Control[] { _item, _unlock });

        body.Controls.AddRange(new Control[]
        {
            durationRow,
            _freeTime,
            Hint("Every app and site works, including blocked ones."),
            _homework,
            Hint("Only always-allowed apps work, even in his usual game time."),
            unlockRow,
        });
        box.Controls.Add(body);
        UpdateDurationLabels();
        return box;
    }

    private Control BuildRequestsSection()
    {
        var box = Section("Requests for more time");
        var body = Stack();
        _approve.Click += async (_, _) => await ApproveAsync();
        body.Controls.AddRange(new Control[] { _requests, _approve });
        box.Controls.Add(body);
        return box;
    }

    private Control BuildAppsSection()
    {
        var box = Section("Programs installed or used on this PC");
        var body = Stack();

        _search.TextChanged += (_, _) => ShowSeenApps(_allSeen);
        _filter.Items.AddRange(new object[] { "All apps", "Allowed", "Scheduled", "Blocked", "Not on a list" });
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => ShowSeenApps(_allSeen);
        var searchRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        searchRow.Controls.AddRange(new Control[] { _search, _filter });

        _seen.Columns.Add("App", 170);
        _seen.Columns.Add("Status", 150);
        _seen.Columns.Add("Opened", 55);
        _seen.Columns.Add("Last used", 70);

        var allow = new Button { Text = "Always allow selected", AutoSize = true };
        allow.Click += async (_, _) => await SetSeenGroupAsync(Group.Always);
        var block = new Button { Text = "Block selected", AutoSize = true };
        block.Click += async (_, _) => await SetSeenGroupAsync(Group.Blocked);
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        buttons.Controls.AddRange(new Control[] { allow, block });

        body.Controls.AddRange(new Control[] { searchRow, _seen, Hint("Includes programs in the Start menu and Store apps, even if they haven't been opened yet. Ctrl+click to select several; hover to see the file."), buttons });
        box.Controls.Add(body);
        return box;
    }

    private static GroupBox Section(string title) => new()
    {
        Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(10, 6, 10, 8), Margin = new Padding(0, 0, 0, 10), MinimumSize = new Size(PanelWidth, 0),
        Font = Bold(),
    };

    // Children of a bold GroupBox inherit bold; this stack resets the font for the section's contents.
    private static FlowLayoutPanel Stack() => new()
    {
        FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill,
        Font = SystemFonts.MessageBoxFont, Margin = Padding.Empty,
    };

    private static Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 0, 8),
        MaximumSize = new Size(PanelWidth - 30, 0),
    };

    private int Minutes => int.Parse(((Choice)_duration.SelectedItem!).Value!);

    private string DurationText => ((Choice)_duration.SelectedItem!).Label;

    private void UpdateDurationLabels()
    {
        _freeTime.Text = $"Allow everything for {DurationText}";
        _homework.Text = $"Homework mode for {DurationText}";
        _unlock.Text = $"Allow it for {DurationText}";
    }

    public void ShowStatus(StatusInfo status)
    {
        ShowBanner(status);
        _version.Text = string.IsNullOrEmpty(status.AppVersion) ? "" : $"Version {status.AppVersion}. {status.UpdateStatus}";

        _blockingText.Text = status.Enabled
            ? "Blocking is ON. Apps are closed when they're not allowed."
            : "Blocking is OFF (setup mode). Nothing is closed; FocusGuard is only listing the apps that run.";
        _blockingText.ForeColor = status.Enabled ? Color.DarkGreen : Color.DarkOrange;
        _blockingText.Font = Bold();
        _toggle.Text = status.Enabled ? "Turn blocking off" : "Turn blocking on";

        _updatingRadios = true;
        _blockUnlisted.Checked = status.DefaultGroup != Group.Always;
        _allowUnlisted.Checked = status.DefaultGroup == Group.Always;
        _updatingRadios = false;

        var requests = status.PendingRequests.Select(r => $"{r.ItemName}: {r.Minutes} minutes (asked at {Format.When(r.At)})").ToList();
        if (requests.Count == 0) requests.Add("No requests.");
        if (!_requests.Items.Cast<string>().SequenceEqual(requests))
        {
            _requests.Items.Clear();
            _requests.Items.AddRange(requests.Cast<object>().ToArray());
        }
        _approve.Enabled = status.PendingRequests.Count > 0;

        ShowSeenApps(status.SeenApps);

        var rulesChanged = _last is null || !_last.Rules.SequenceEqual(status.Rules);
        _last = status;
        if (!rulesChanged) return;
        var selected = (_item.SelectedItem as Choice)?.Value;
        _item.Items.Clear();
        foreach (var r in status.Rules.Where(r => r.Group != Group.Always).OrderBy(r => r.Name))
            _item.Items.Add(new Choice(r.Name, r.Id));
        _item.Items.Add(new Choice("Anything not on a list", RuleEngine.UnlistedRuleId));
        _item.SelectedIndex = Math.Max(0, _item.Items.Cast<Choice>().ToList().FindIndex(c => c.Value == selected));
    }

    /// <summary>A coloured strip while free time, homework mode or an unlock is running, so it can't be missed.</summary>
    private void ShowBanner(StatusInfo status)
    {
        var lines = new List<string>();
        if (status.Mode == "FreeTime") lines.Add($"Free time until {Format.When(status.ModeUntil!.Value)}: everything is allowed, including blocked apps.");
        if (status.Mode == "HomeworkMode") lines.Add($"Homework mode until {Format.When(status.ModeUntil!.Value)}: only always-allowed apps work.");
        foreach (var o in status.ActiveOverrides.Where(o => o.Kind == OverrideKind.UnlockItem))
        {
            var name = o.RuleId == RuleEngine.UnlistedRuleId ? "Anything not on a list"
                : status.Rules.FirstOrDefault(r => r.Id == o.RuleId)?.Name ?? o.RuleId;
            lines.Add($"{name} is allowed until {Format.When(o.Until)}.");
        }
        if (lines.Count == 0) lines.Add(status.Enabled ? "Normal rules apply." : "Setup mode: nothing is being blocked.");

        var active = status.ActiveOverrides.Count > 0;
        _bannerText.Text = string.Join(Environment.NewLine, lines);
        _bannerEnd.Visible = active;
        _bannerText.MaximumSize = new Size(active ? PanelWidth - 130 : PanelWidth - 20, 0);
        _banner.BackColor = !active ? Color.Gainsboro : status.Mode == "HomeworkMode" ? Color.LightSteelBlue : Color.Khaki;
        _banner.Visible = true;
    }

    /// <summary>
    /// Updates the list in place: rows stay in a steady alphabetical order, and only changed cells are rewritten,
    /// so the list doesn't jump, lose its scroll position or drop the selection while the parent is using it.
    /// </summary>
    private void ShowSeenApps(List<SeenApp> all)
    {
        _allSeen = all;
        var term = _search.Text.Trim();
        var filter = _filter.SelectedIndex;
        var apps = all.Where(a =>
            (term.Length == 0 ||
             a.DisplayName.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             a.ExeName.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             (a.RuleName ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase)) &&
            filter switch
            {
                1 => a.Group == Group.Always,
                2 => a.Group == Group.Scheduled,
                3 => a.Group == Group.Blocked,
                4 => a.RuleId is null,
                _ => true,
            }).ToList();

        static string StatusText(SeenApp a) => (a.Group, a.RuleId is null) switch
        {
            (Group.Always, true) => "Allowed (not on a list)",
            (Group.Blocked, true) => "Blocked (not on a list)",
            (Group.Always, false) => "Always allowed",
            (Group.Scheduled, false) => "At set times",
            (Group.Blocked, false) => "Blocked",
            _ => a.Group.ToString(),
        };

        static string[] Cells(SeenApp a) => new[]
        {
            string.IsNullOrWhiteSpace(a.DisplayName) ? a.ExeName : a.DisplayName,
            StatusText(a),
            a.Starts == 0 ? "–" : a.Starts.ToString(),
            a.Starts == 0 ? "never" : Format.When(a.LastSeen),
        };

        var byPath = apps.ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        _seen.BeginUpdate();
        try
        {
            foreach (var item in _seen.Items.Cast<ListViewItem>().ToList())
                if (!byPath.ContainsKey((string)item.Tag!)) _seen.Items.Remove(item);

            var existing = _seen.Items.Cast<ListViewItem>().ToDictionary(i => (string)i.Tag!, StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps)
            {
                var cells = Cells(app);
                if (existing.TryGetValue(app.Path, out var item))
                {
                    for (var c = 0; c < cells.Length; c++)
                        if (item.SubItems[c].Text != cells[c]) item.SubItems[c].Text = cells[c];
                    continue;
                }

                var row = new ListViewItem(cells) { Tag = app.Path, ToolTipText = $"{app.ExeName}\n{app.Path}" };
                var index = 0;
                while (index < _seen.Items.Count &&
                       string.Compare(_seen.Items[index].Text, cells[0], StringComparison.CurrentCultureIgnoreCase) <= 0)
                    index++;
                _seen.Items.Insert(index, row);
            }
        }
        finally
        {
            _seen.EndUpdate();
        }
    }

    private async Task SetSeenGroupAsync(Group group)
    {
        var paths = _seen.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToList();
        if (paths.Count == 0)
        {
            ShowMessage(false, "Select one or more apps in the list first.");
            return;
        }
        _lastActivity = DateTime.Now;
        foreach (var path in paths)
        {
            var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SetAppGroup, ExePath = path, Group = group, Pin = _pin });
            if (!response.Ok)
            {
                ShowMessage(false, response.Error);
                return;
            }
            if (response.Status is not null) ShowStatus(response.Status);
        }
        var what = paths.Count == 1 ? "1 app" : $"{paths.Count} apps";
        ShowMessage(true, group == Group.Always ? $"{what} will always be allowed." : $"{what} blocked.");
    }

    private async Task StartOverrideAsync(OverrideKind kind, string? ruleId)
    {
        var done = kind switch
        {
            OverrideKind.FreeTime => $"Everything is allowed for {DurationText}.",
            OverrideKind.HomeworkMode => $"Homework mode is on for {DurationText}.",
            _ => $"{(_item.SelectedItem as Choice)?.Label} is allowed for {DurationText}.",
        };
        await SendAsync(new IpcRequest { Command = IpcCommands.StartOverride, Kind = kind, RuleId = ruleId, Minutes = Minutes }, done);
    }

    private async Task ApproveAsync()
    {
        if (_last is null || _requests.SelectedIndex < 0 || _requests.SelectedIndex >= _last.PendingRequests.Count)
        {
            ShowMessage(false, "Click a request first.");
            return;
        }
        var request = _last.PendingRequests[_requests.SelectedIndex];
        await SendAsync(
            new IpcRequest { Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem, RuleId = request.RuleId, Minutes = request.Minutes },
            $"{request.ItemName} is allowed for {request.Minutes} minutes.");
    }

    private async Task ChangePinAsync()
    {
        using var dialog = new NewPinDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (await SendAsync(new IpcRequest { Command = IpcCommands.SetPin, NewPin = dialog.NewPin }, "PIN changed."))
            _pin = dialog.NewPin;
    }

    private async Task<bool> SendAsync(IpcRequest request, string successMessage)
    {
        _lastActivity = DateTime.Now;
        UseWaitCursor = true;
        var response = await PipeClient.SendAsync(request with { Pin = _pin });
        UseWaitCursor = false;
        ShowMessage(response.Ok, response.Ok ? successMessage : response.Error);
        if (response.Ok && response.Status is not null) ShowStatus(response.Status);
        return response.Ok;
    }

    private void ShowMessage(bool ok, string? text)
    {
        _message.ForeColor = ok ? Color.DarkGreen : Color.DarkRed;
        _message.Text = text;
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

/// <summary>Asks for the parent PIN before the Parent panel opens.</summary>
internal sealed class PinPromptDialog : Form
{
    private readonly TextBox _pin = new() { UseSystemPasswordChar = true, Width = 140, MaxLength = 12 };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Color.DarkRed, MaximumSize = new Size(260, 0) };

    public string Pin => _pin.Text;

    public PinPromptDialog(string? error = null)
    {
        Text = "FocusGuard – Parent PIN";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        _error.Text = error ?? "";

        var ok = new Button { Text = "Open", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        grid.Controls.Add(new Label { Text = "Parent PIN:", AutoSize = true, Anchor = AnchorStyles.Left });
        grid.Controls.Add(_pin);
        grid.Controls.Add(_error);
        grid.SetColumnSpan(_error, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        grid.Controls.Add(buttons);
        grid.SetColumnSpan(buttons, 2);
        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
