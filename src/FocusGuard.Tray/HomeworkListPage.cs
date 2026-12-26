using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The part of the Homework page where a parent turns on the child's homework list and chooses its websites.</summary>
internal sealed class HomeworkListPage : Card
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;
    private readonly ToggleSwitch _on = new() { Margin = new Padding(0, 3, 10, 0) };
    private readonly Label _about = Theme.Label("Shows homework on your child’s own page, the one that opens from the shield icon. They can add their own, and it can also come from a website their school uses, such as GO 4 Schools, with their lessons too. It stays on this PC, and anyone who uses this PC can see it.", Theme.Body, Theme.TextSecondary);
    private readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.CardBg };
    private readonly Lazy<bool> _webView = new(HomeworkWeb.Installed);
    private string _shown = "?";
    /// <summary>Whose websites are showing, when there is more than one child.</summary>
    private string _child = "";
    private StatusInfo? _status;

    /// <summary>Something changed, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    /// <summary>The parent wants to see a child's own page. It has the child's id, their name if they have one, and the status with them in it.</summary>
    public event Action<string, string?, StatusInfo?>? PageWanted;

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
        foreach (var row in _list.Controls.OfType<TableLayoutPanel>())
        {
            var inside = row.Padding.Horizontal;
            if (inside > 0) row.MinimumSize = new Size(wide, 0);
            if (row.GetControlFromPosition(0, 0) is not FlowLayoutPanel words) continue;
            words.MinimumSize = new Size(text - inside, 0);
            foreach (var label in words.Controls.OfType<Label>()) label.MaximumSize = new Size(text - inside - LogicalToDeviceUnits(8), 0);
        }
    }

    public void ShowStatus(StatusInfo status)
    {
        var card = status.HomeworkToDo;
        _status = status;
        if (card is { Children.Count: > 0 } && card.Children.All(c => c.Id != _child)) _child = card.Children[0].Id;
        var shown = _child + Ipc.Serialize(status.HomeworkWebsites) + (card is null ? "off" : string.Join("|", card.Sources.Select(s => $"{s.Stamp} {s.Day} {s.ParentNeeded} {ChildHomework.StateText(s, DateTimeOffset.Now)}")) + Ipc.Serialize(card.Children) + card.OnlyChild?.Name);
        if (_shown == shown) return; // The status comes every few seconds.
        _shown = shown;
        _on.Checked = card is not null;
        var at = _list.AutoScrollPosition;
        _list.SuspendLayout();
        foreach (var old in _list.Controls.Cast<Control>().Skip(2).ToList()) old.Dispose();
        if (card is not null)
        {
            var child = card.Children.FirstOrDefault(c => c.Id == _child);
            _list.Controls.Add(WhoRow(status, card));
            if (child is not null) _list.Controls.Add(NameRow(child));
            var (id, name) = child is null ? (card.OnlyChild?.Id ?? "", card.OnlyChild?.Name) : (child.Id, child.Name);
            if (ChildHomework.NextStep(card, id, name) is { } next) _list.Controls.Add(NextRow(next.Text, next.OnTheirPage, id, name));
            foreach (var website in status.HomeworkWebsites) _list.Controls.Add(Row(website, card.Sources.FirstOrDefault(s => s.Provider.Id == website.Id && s.Child == id), id, child?.Name));
        }
        FitText();
        _list.ResumeLayout();
        _list.AutoScrollPosition = new Point(-at.X, -at.Y);
    }

    /// <summary>Shows one child's websites, from the top.</summary>
    private void Choose(string child)
    {
        _child = child;
        _shown = "?";
        _list.AutoScrollPosition = Point.Empty;
        if (_status is not null) ShowStatus(_status);
    }

    /// <summary>The children to choose from, and the way to add another, where both can be seen without scrolling.</summary>
    private TableLayoutPanel WhoRow(StatusInfo status, HomeworkCard card)
    {
        Control who;
        if (card.Children.Count == 0) (who = Theme.Label(card.OnlyChild?.Name ?? "Homework websites", Theme.CardTitle)).Margin = new Padding(3, 7, 3, 0);
        else
        {
            var names = new Segmented { FitWords = true, Margin = new Padding(3, 0, 0, 0), AccessibleName = "Whose homework" };
            names.SetNames(card.Children.Select(c => (c.Name, (object)c.Id)).ToList(), card.Children.FindIndex(c => c.Id == _child), LogicalToDeviceUnits(410));
            // Later, because it takes this control away.
            names.SelectionChanged += (_, _) => BeginInvoke(() => Choose(names.SelectedValue as string ?? ""));
            who = names;
        }
        if (who is Label label) label.UseMnemonic = false;
        var add = new FlatButton("Add another child") { Visible = card.Children.Count < ChildHomework.MostChildren };
        add.Click += (_, _) =>
        {
            using var dialog = new AddChildDialog(status.HomeworkWebsites.Where(w => !w.IsRead || _webView.Value).ToList(), card, AddChildAsync);
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK && !IsDisposed) Choose(dialog.Added);
        };
        return TwoColumns(new[] { who }, new Control[] { add }, top: 12);
    }

    /// <summary>Adds a child and the websites ticked for them.</summary>
    /// <returns>The child's id, or what went wrong.</returns>
    private async Task<(string? Id, string? Error)> AddChildAsync(string name, string? first, List<HomeworkSource> websites)
    {
        var before = _status?.HomeworkToDo is { } card ? card.Children.Select(c => c.Id).Append(card.OnlyChild?.Id ?? "").ToHashSet() : new();
        var response = await _ask(new IpcRequest { Command = IpcCommands.SetHomeworkChild, ChildName = name, FirstChildName = first });
        if (!response.Ok || response.Status?.HomeworkToDo?.Children.FirstOrDefault(c => !before.Contains(c.Id)) is not { } added) return (null, response.Error ?? "That didn’t work. Try again.");
        string? wrong = null;
        foreach (var website in websites)
        {
            var next = await _ask(new IpcRequest { Command = IpcCommands.AddHomeworkSource, HomeworkSource = website with { Child = added.Id } });
            if (next.Ok) response = next;
            else wrong = next.Error;
        }
        if (IsDisposed) return (added.Id, null);
        // They are on the list now, so a website that failed is added from there.
        _say(wrong is null, wrong ?? $"{added.Name} was added.");
        if (response.Status is { } status) Saved?.Invoke(this, status);
        return (added.Id, null);
    }

    private TableLayoutPanel NameRow(HomeworkChild child)
    {
        var heading = Theme.Label(child.Name, Theme.CardTitle);
        heading.UseMnemonic = false;
        var rename = new FlatButton("Rename") { AccessibleName = $"Rename {child.Name}" };
        rename.Click += async (_, _) =>
        {
            using var dialog = new RenameChildDialog(child.Name);
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK && dialog.ChildName != child.Name)
                await SendAsync(new IpcRequest { Command = IpcCommands.SetHomeworkChild, HomeworkChildId = child.Id, ChildName = dialog.ChildName }, $"{child.Name} is now {dialog.ChildName}.");
        };
        var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { AccessibleName = $"Remove {child.Name}" };
        remove.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.RemoveHomeworkChild, HomeworkChildId = child.Id }, $"{child.Name} was removed, and their homework and sign-in deleted from this PC.");
        return TwoColumns(new[] { heading }, new Control[] { rename, remove }, top: 10);
    }

    /// <summary>What still has to happen before a child's homework shows.</summary>
    private TableLayoutPanel NextRow(string text, bool onTheirPage, string child, string? name)
    {
        var words = Theme.Label(text, Theme.Body);
        words.UseMnemonic = false;
        words.Margin = new Padding(3, onTheirPage ? 7 : 3, 3, 3);
        var open = new FlatButton(name is null ? "Open their page" : $"Open {FirstLook.Whose(name)} page", FlatButton.Kind.Primary);
        open.Click += (_, _) => PageWanted?.Invoke(child, name, _status);
        var row = TwoColumns(new Control[] { words }, onTheirPage ? new Control[] { open } : Array.Empty<Control>(), top: 8);
        row.Padding = new Padding(LogicalToDeviceUnits(8), LogicalToDeviceUnits(6), LogicalToDeviceUnits(8), LogicalToDeviceUnits(6));
        foreach (var part in new Control[] { row, words }.Concat(row.Controls.Cast<Control>())) part.BackColor = Theme.AccentLight;
        return row;
    }

    /// <summary>Words on the left and buttons on the right, as in every row of this page.</summary>
    private TableLayoutPanel TwoColumns(Control[] words, Control[] buttons, int top)
    {
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Theme.CardBg, Margin = new Padding(0, top, 0, 4) };
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = Padding.Empty };
        text.Controls.AddRange(words);
        row.Controls.Add(text, 0, 0);
        var right = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(LogicalToDeviceUnits(12), 0, 0, 0) };
        right.Controls.AddRange(buttons);
        row.Controls.Add(right, 1, 0);
        return row;
    }

    /// <param name="who">The child's name, when there is more than one.</param>
    private Control Row(HomeworkProvider website, HomeworkSourceInfo? used, string child, string? who)
    {
        var whose = who is null ? "" : $" for {who}";
        var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Theme.CardBg, Margin = new Padding(0, 8, 0, 8) };
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = Padding.Empty };
        var name = Theme.Label(website.Name + (used is null ? "" : "  (in use)"), Theme.BodyBold, used is null ? Theme.Text : Theme.Ok);
        name.UseMnemonic = false;
        text.Controls.Add(name);
        var missing = website.IsRead && !_webView.Value;
        text.Controls.Add(Theme.Label(
            used?.ParentNeeded == true ? $"This has changed since you added it. {(website.IsRead ? $"FocusGuard would read it, and open {string.Join(", ", website.AllAddresses())}" : website.IsLink ? "It would be a button that opens it" : "It would be a weekly reminder")}. Nothing happens until you allow that."
            : missing ? "This PC needs Microsoft Edge WebView2 to read this website. It is free, from Microsoft. Open this page again afterwards."
            : used is not null ? (website.IsRead ? ChildHomework.StateText(used, DateTimeOffset.Now) : website.IsLink ? "A button on your child’s page opens it. FocusGuard doesn’t look at this website." : "A reminder every week, on the day it is due.")
            : website.IsRead ? $"FocusGuard reads the homework{(website.Reading?.Lessons is null ? "" : " and lessons")} about once an hour. Your child signs in once, from their own page, on the website itself. FocusGuard doesn’t keep the password, and it can’t change anything there."
            : website.IsLink ? "A button on your child’s page opens it in their browser. FocusGuard can’t read this website, so it can’t say what is due."
            : "A reminder every week, on the day it is due. FocusGuard doesn’t look at this website.", Theme.Body, Theme.TextSecondary));
        row.Controls.Add(text, 0, 0);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = new Padding(LogicalToDeviceUnits(12), 0, 0, 0) };
        ComboBox? days = null;
        if (website.IsReminder)
        {
            days = Days(used?.Day);
            days.AccessibleName = $"{website.Name}{whose}: due every";
            if (used is not null) days.SelectionChangeCommitted += async (_, _) => await AddAsync(website, child, Week[days.SelectedIndex], $"{website.Name} is due every {days.SelectedItem}.");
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
            allow.Click += async (_, _) => await AddAsync(website, child, used.Day ?? (days is null ? null : Week[days.SelectedIndex]), $"{website.Name} is allowed.");
            buttons.Controls.Add(allow);
        }
        if (used is null && !missing)
        {
            var add = new FlatButton("Add", FlatButton.Kind.Primary) { AccessibleName = $"Add {website.Name}{whose}" };
            add.Click += async (_, _) => await AddAsync(website, child, days is null ? null : Week[days.SelectedIndex],
                website.IsRead ? $"{website.Name} added. Next, {who ?? "your child"} signs in." : $"{website.Name} added.");
            buttons.Controls.Add(add);
        }
        if (used is not null)
        {
            var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { AccessibleName = $"Remove {website.Name}{whose}" };
            remove.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.RemoveHomeworkSource, HomeworkSource = new() { Id = website.Id, Child = child } },
                website.IsRead ? $"{website.Name} removed. Its homework and sign-in are deleted from this PC." : $"{website.Name} removed.");
            buttons.Controls.Add(remove);
        }
        row.Controls.Add(buttons, 1, 0);
        return row;
    }

    /// <summary>The days of the week to choose from.</summary>
    internal static ComboBox Days(DayOfWeek? chosen)
    {
        var days = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 126, Font = Theme.Body, Margin = new Padding(0, 4, 8, 4) };
        var names = System.Globalization.CultureInfo.GetCultureInfo("en-GB").DateTimeFormat;
        foreach (var day in Week) days.Items.Add(names.GetDayName(day));
        days.SelectedIndex = Array.IndexOf(Week, chosen ?? DayOfWeek.Wednesday);
        return days;
    }

    internal static readonly DayOfWeek[] Week = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

    private Task AddAsync(HomeworkProvider website, string child, DayOfWeek? day, string done) =>
        SendAsync(new IpcRequest { Command = IpcCommands.AddHomeworkSource, HomeworkSource = new() { Id = website.Id, Child = child, Day = day } }, done);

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

/// <summary>Adds a child who shares the account, with the websites their school uses, all in one go.</summary>
internal sealed class AddChildDialog : StyledDialog
{
    private readonly TextBox _name = new() { Font = Theme.Body, MaxLength = ChildHomework.MaxChildName, AccessibleName = "Name of the child to add" };
    private readonly TextBox _first = new() { Font = Theme.Body, MaxLength = ChildHomework.MaxChildName, AccessibleName = "Name of the child already on the list" };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    /// <summary>The new child's id.</summary>
    public string Added { get; private set; } = "";

    /// <param name="add">Adds them, and gives back their id or what went wrong.</param>
    public AddChildDialog(List<HomeworkProvider> websites, HomeworkCard card, Func<string, string?, List<HomeworkSource>, Task<(string? Id, string? Error)>> add)
        : base("FocusGuard", "Add another child", Theme.Glyph.Book, Theme.Accent, Theme.AccentLight, 380)
    {
        const int wide = 332;
        StartPosition = FormStartPosition.CenterParent;
        void Words(string text, Font font, int below)
        {
            var label = Theme.Label(text, font, Theme.TextSecondary);
            label.MaximumSize = new Size(wide, 0);
            label.Margin = new Padding(0, 0, 0, below);
            Body.Controls.Add(label);
        }
        void Field(TextBox box)
        {
            Words(box.AccessibleName!, Theme.Hint, 2);
            Body.Controls.Add(new FieldFrame(box, wide) { Margin = new Padding(0, 0, 0, 10) });
        }
        Words("They get their own homework, lessons and school sign-in. Rules and time limits stay the same for everyone who uses this account.", Theme.Body, 12);
        Field(_name);
        // Until now there was no need for a name.
        var unnamed = card.Children.Count == 0 && card.OnlyChild is null;
        if (unnamed) Field(_first);

        var ticks = new List<(CheckBox Tick, ComboBox? Days, HomeworkProvider Website)>();
        if (websites.Count > 0) Words("Websites their school uses", Theme.Hint, 2);
        foreach (var website in websites)
        {
            // Children on one PC often go to the same school.
            var other = card.Sources.FirstOrDefault(s => s.Provider.Id == website.Id && !s.ParentNeeded);
            var tick = new CheckBox { Text = (website.IsReminder ? $"{website.Name}, due every" : website.Name).Replace("&", "&&"), Checked = other is not null, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Cursor = Cursors.Hand, Margin = new Padding(0, 5, 0, 0) };
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = new Padding(0, 0, 0, 2) };
            row.Controls.Add(tick);
            ComboBox? days = null;
            if (website.IsReminder)
            {
                days = HomeworkListPage.Days(other?.Day);
                days.AccessibleName = $"{website.Name}: due every";
                days.SelectionChangeCommitted += (_, _) => tick.Checked = true;
                row.Controls.Add(days);
            }
            ticks.Add((tick, days, website));
            Body.Controls.Add(row);
        }
        _error.MaximumSize = new Size(wide, 0);
        Body.Controls.Add(_error);
        var ok = AddButton("Add", FlatButton.Kind.Primary);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        ok.Click += async (_, _) =>
        {
            var (name, first) = (_name.Text.Trim(), _first.Text.Trim());
            if (name.Length == 0 || (unnamed && first.Length == 0)) { _error.Text = unnamed ? "Type both names, so it’s clear whose homework is whose." : "Type a name."; Fit(); return; }
            ok.Enabled = false;
            var (id, error) = await add(name, unnamed ? first : null, ticks.Where(t => t.Tick.Checked)
                .Select(t => new HomeworkSource { Id = t.Website.Id, Day = t.Days is null ? null : HomeworkListPage.Week[t.Days.SelectedIndex] }).ToList());
            if (IsDisposed) return;
            if (id is not null) { Added = id; DialogResult = DialogResult.OK; return; }
            ok.Enabled = true;
            _error.Text = error;
            Fit();
        };
        Shown += (_, _) => _name.Focus();
    }
}

internal sealed class RenameChildDialog : StyledDialog
{
    private readonly TextBox _name = new() { Font = Theme.Body, MaxLength = ChildHomework.MaxChildName, AccessibleName = "Name" };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public string ChildName => _name.Text.Trim();

    public RenameChildDialog(string name) : base("FocusGuard", "Rename", Theme.Glyph.Book, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        _name.Text = name;
        Body.Controls.Add(Theme.Label("Name", Theme.Hint, Theme.TextSecondary));
        Body.Controls.Add(new FieldFrame(_name, 292) { Margin = new Padding(0, 2, 0, 10) });
        Body.Controls.Add(_error);
        var ok = AddButton("Save", FlatButton.Kind.Primary);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        ok.Click += (_, _) =>
        {
            if (ChildName.Length == 0) { _error.Text = "Type a name."; return; }
            DialogResult = DialogResult.OK;
        };
        Shown += (_, _) => _name.Focus();
    }
}
