using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The part of the Homework page where a parent turns on the child's homework list and chooses its websites.</summary>
internal sealed class HomeworkListPage : Card
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;
    private readonly ToggleSwitch _on = new() { Margin = new Padding(0, 3, 10, 0) };
    private readonly Label _about = Theme.Label("Shows your child’s homework on their own page, the one that opens from the shield icon. They can add their own, and it can also come from a website their school uses, such as GO 4 Schools. It stays on this PC, and everyone who uses this PC sees the same list.", Theme.Body, Theme.TextSecondary);
    private readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.CardBg };
    private readonly Lazy<bool> _webView = new(HomeworkWeb.Installed);
    private string _shown = "?";

    /// <summary>Something changed, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    public HomeworkListPage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        (_ask, _say) = (ask, say);
        Dock = DockStyle.Fill;
        Padding = new Padding(16, 12, 16, 12);
        Margin = Padding.Empty;
        var onRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(0, 0, 0, 6) };
        var onText = new Label { Text = "Show a homework list to your child", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 8, 0, 0) };
        _on.AccessibleName = onText.Text;
        _on.Toggled += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.SetHomeworkList, Enabled = !_on.Checked },
            _on.Checked ? "The homework list is off and was deleted." : "The homework list is on. Your child sees it when they click the shield icon.");
        onRow.Controls.AddRange(new Control[] { _on, onText });
        _list.Controls.Add(onRow);
        _list.Controls.Add(_about);
        _list.Resize += (_, _) => FitText();
        Controls.Add(_list);
    }

    private void FitText()
    {
        var wide = Math.Max(LogicalToDeviceUnits(200), _list.ClientSize.Width - LogicalToDeviceUnits(24));
        _about.MaximumSize = new Size(wide, 0);
        // Every row's text is as wide as the next one's, so the buttons line up.
        var text = wide - LogicalToDeviceUnits(262);
        foreach (var words in _list.Controls.OfType<TableLayoutPanel>().Select(r => r.GetControlFromPosition(0, 0)).OfType<FlowLayoutPanel>())
        {
            words.MinimumSize = new Size(text, 0);
            foreach (var label in words.Controls.OfType<Label>()) label.MaximumSize = new Size(text - LogicalToDeviceUnits(8), 0);
        }
    }

    public void ShowStatus(StatusInfo status)
    {
        var card = status.HomeworkToDo;
        var shown = Ipc.Serialize(status.HomeworkWebsites) + (card is null ? "off" : string.Join("|", card.Sources.Select(s => $"{s.Stamp} {s.Day} {s.ParentNeeded}")));
        if (_shown == shown) return; // The status comes every few seconds.
        _shown = shown;
        _on.Checked = card is not null;
        _list.SuspendLayout();
        foreach (var old in _list.Controls.Cast<Control>().Skip(2).ToList()) old.Dispose();
        if (card is not null)
        {
            var heading = Theme.Label("Homework websites", Theme.CardTitle);
            heading.Margin = new Padding(3, 14, 3, 2);
            _list.Controls.Add(heading);
            foreach (var website in status.HomeworkWebsites) _list.Controls.Add(Row(website, card.Sources.FirstOrDefault(s => s.Provider.Id == website.Id)));
        }
        FitText();
        _list.ResumeLayout();
    }

    private Control Row(HomeworkProvider website, HomeworkSourceInfo? used)
    {
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Theme.CardBg, Margin = new Padding(0, 8, 0, 8) };
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = Padding.Empty };
        var name = Theme.Label(website.Name + (used is null ? "" : "  (in use)"), Theme.BodyBold, used is null ? Theme.Text : Theme.Ok);
        name.UseMnemonic = false;
        text.Controls.Add(name);
        var missing = website.IsRead && !_webView.Value;
        text.Controls.Add(Theme.Label(
            used?.ParentNeeded == true ? $"This has changed since you added it. {(website.IsRead ? $"FocusGuard would read it, and open {string.Join(", ", website.AllAddresses())}" : "It would be a weekly reminder")}. Nothing happens until you allow that."
            : missing ? "This PC needs Microsoft Edge WebView2 to read this website. It is free, from Microsoft. Open this page again afterwards."
            : website.IsRead ? "FocusGuard reads the list about once an hour. Your child signs in once, from their own page, on the website itself. FocusGuard doesn’t keep the password, and it can’t change anything there."
            : "A reminder every week, on the day it is due. FocusGuard doesn’t look at this website.", Theme.Body, Theme.TextSecondary));
        row.Controls.Add(text, 0, 0);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(LogicalToDeviceUnits(12), 0, 0, 0) };
        ComboBox? days = null;
        if (!website.IsRead)
        {
            days = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 126, Font = Theme.Body, AccessibleName = $"{website.Name}: due every", Margin = new Padding(0, 4, 8, 0) };
            var names = System.Globalization.CultureInfo.GetCultureInfo("en-GB").DateTimeFormat;
            foreach (var day in Week) days.Items.Add(names.GetDayName(day));
            days.SelectedIndex = Array.IndexOf(Week, used?.Day ?? DayOfWeek.Wednesday);
            if (used is not null) days.SelectionChangeCommitted += async (_, _) => await AddAsync(website, Week[days.SelectedIndex], $"{website.Name} is due every {days.SelectedItem}.");
            buttons.Controls.Add(days);
        }
        if (missing)
        {
            var get = new FlatButton("Get it from Microsoft");
            get.Click += (_, _) => TrayContext.OpenInBrowser(HomeworkWeb.GetWebView);
            buttons.Controls.Add(get);
        }
        if (used?.ParentNeeded == true)
        {
            var allow = new FlatButton("Allow", FlatButton.Kind.Primary);
            allow.Click += async (_, _) => await AddAsync(website, used.Day ?? (days is null ? null : Week[days.SelectedIndex]), $"{website.Name} is allowed.");
            buttons.Controls.Add(allow);
        }
        if (used is null && !missing)
        {
            var add = new FlatButton("Add", FlatButton.Kind.Primary) { AccessibleName = $"Add {website.Name}" };
            add.Click += async (_, _) => await AddAsync(website, days is null ? null : Week[days.SelectedIndex],
                website.IsRead ? $"{website.Name} added. Next, your child clicks the shield icon and signs in." : $"{website.Name} added.");
            buttons.Controls.Add(add);
        }
        if (used is not null)
        {
            var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { AccessibleName = $"Remove {website.Name}" };
            remove.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.RemoveHomeworkSource, HomeworkSource = new() { Id = website.Id } },
                website.IsRead ? $"{website.Name} removed. Its homework and sign-in are deleted from this PC." : $"{website.Name} removed.");
            buttons.Controls.Add(remove);
        }
        row.Controls.Add(buttons, 1, 0);
        return row;
    }

    private static readonly DayOfWeek[] Week = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

    private Task AddAsync(HomeworkProvider website, DayOfWeek? day, string done) =>
        SendAsync(new IpcRequest { Command = IpcCommands.AddHomeworkSource, HomeworkSource = new() { Id = website.Id, Day = day } }, done);

    private async Task SendAsync(IpcRequest request, string done)
    {
        var response = await _ask(request);
        if (response.Confirm is { } question && !IsDisposed)
        {
            if (MessageBox.Show(this, question, "FocusGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            response = await _ask(request with { Confirmed = true });
        }
        if (IsDisposed) return;
        _say(response.Ok, response.Ok ? done : response.Error);
        if (response is { Ok: true, Status: { } status }) Saved?.Invoke(this, status);
    }
}
