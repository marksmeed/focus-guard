using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// What is in one ready-made group of websites, opened from "See what's in it" on the Websites page. A short list is shown in
/// full. The downloaded ones are far too long for that, so there a parent types a website to see whether it is in the group.
/// Either way, one website can be allowed, blocked or given times of its own from here.
/// </summary>
internal sealed class SiteGroupPage : UserControl
{
    /// <summary>Asks the service, with the PIN.</summary>
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    /// <summary>Sends a change to the service with the PIN and shows the message. Returns false if it was refused.</summary>
    private readonly Func<IpcRequest, string, Task<bool>> _send;

    private readonly Label _title = new() { Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _about = new() { Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly Label _answer = new() { Font = Theme.BodyBold, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly TextBox _box = new() { Font = Theme.Body, Margin = new Padding(0, 0, 8, 0) };
    private readonly FlatButton _check = new("Check", FlatButton.Kind.Primary) { Margin = Padding.Empty };
    private readonly AppList _list = new() { Dock = DockStyle.Fill, Websites = true, InsideGroup = true };
    private readonly Card _listCard = new() { Padding = new Padding(1), Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel _rows = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.WindowBg, Margin = Padding.Empty };

    private SiteListGroup _group = SiteListGroups.Ai;
    private int _count;
    private SiteListContents _contents = new();
    /// <summary>For a long list: the website that was last checked.</summary>
    private string? _asked;
    /// <summary>Counts up with each question, so a late answer to an earlier one is dropped.</summary>
    private int _question;
    private StatusInfo? _status;

    public event EventHandler? Back;

    public SiteGroupPage(Func<IpcRequest, Task<IpcResponse>> ask, Func<IpcRequest, string, Task<bool>> send)
    {
        (_ask, _send) = (ask, send);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var back = new LinkLabel { Text = "Back to websites", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.WindowBg, Margin = new Padding(0, 0, 0, 4) };
        back.LinkClicked += (_, _) => Back?.Invoke(this, EventArgs.Empty);

        var frame = new FieldFrame(_box, 300);
        _check.Height = frame.Height;
        var find = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = new Padding(0, 0, 0, 10) };
        find.Controls.AddRange(new Control[] { frame, _check });
        _box.TextChanged += (_, _) => { if (IsShort) Fill(); };
        _box.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (!IsShort) await CheckAsync();
        };
        _check.Click += async (_, _) => await CheckAsync();

        _listCard.Controls.Add(_list);
        _list.GroupChosen += async (_, e) => await SetAsync(e.App, e.Group, e.GroupId);
        _list.RemoveChosen += async (_, site) =>
        {
            if (await _send(new IpcRequest { Command = IpcCommands.RemoveSite, RuleId = site.RuleId }, $"{site.DisplayName} now uses the group’s setting.")) await LoadAsync();
        };

        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var control in new Control[] { back, _title, _about, find, _answer, _listCard })
        {
            _rows.RowStyles.Add(control == _listCard ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            // Each in a row of its own, or a hidden one's row is taken by the next.
            _rows.Controls.Add(control, 0, _rows.RowStyles.Count - 1);
        }
        // The text wraps at the page's width, however wide the panel is.
        _rows.SizeChanged += (_, _) => _about.MaximumSize = _answer.MaximumSize = new Size(Math.Max(200, _rows.ClientSize.Width), 0);
        Controls.Add(_rows);
    }

    private bool IsShort => SiteListLook.IsShort(_group);

    /// <summary>Shows a ready-made group, from its row on the Websites page.</summary>
    public async void Open(SeenApp row)
    {
        if (SiteListGroups.FromId(row.Path) is not { } group) return;
        _group = group;
        _asked = null;
        _contents = new();
        _box.Clear();
        _box.PlaceholderText = _box.AccessibleName = IsShort ? "Search this group" : "Type a website, e.g. example.com";
        _check.Visible = !IsShort;
        _title.Text = group.Name;
        ShowAbout();
        Fill();
        await LoadAsync();
    }

    public void ShowStatus(StatusInfo status)
    {
        _status = status;
        _list.SetGroups(status.Groups);
        var count = status.SiteLists.FirstOrDefault(l => l.Id == SiteListGroups.IdFor(_group))?.Count ?? 0;
        if (count == _count) return;
        _count = count;
        ShowAbout();
    }

    private void ShowAbout()
    {
        _count = _status?.SiteLists.FirstOrDefault(l => l.Id == SiteListGroups.IdFor(_group))?.Count ?? 0;
        var apps = _contents.Apps;
        _about.Text = _group == SiteListGroups.School ? "The websites schools often set homework on. If you choose something for one of them, that is used instead of the group’s setting."
            : _group == SiteListGroups.Ai ? "If you choose something for one of these websites, that is used instead of the group’s setting." +
                (apps.Count == 0 ? "" : $" The {string.Join(", ", apps.SkipLast(1))} and {apps[^1]} apps go with the group too, and you can change those on the Apps page.")
            : _count == 0 ? "This list downloads when website rules are on."
            : $"There are {_count:N0} websites in this group, which is too many to show. Type one to see if it’s here. The check is made on this PC, so nothing you type is sent anywhere.";
    }

    private async Task CheckAsync()
    {
        _asked = _box.Text.Trim();
        if (_asked.Length > 0) await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var question = ++_question;
        var response = await _ask(new IpcRequest { Command = IpcCommands.LookInGroup, Site = SiteListGroups.IdFor(_group), ItemName = _asked });
        if (IsDisposed || question != _question) return;
        _contents = response.Contents ?? new() { Answer = response.Error };
        ShowAbout();
        Fill();
    }

    private void Fill()
    {
        var term = IsShort ? _box.Text.Trim() : "";
        _answer.Text = _contents.Answer ?? "";
        _answer.Visible = _answer.Text.Length > 0;
        // A long group with nothing to show yet has no use for an empty box.
        _listCard.Visible = IsShort || _contents.Sites.Count > 0;
        _list.SetApps(_contents.Sites.Where(s => term.Length == 0 || s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Domains.Any(d => d.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Select(AsRow).ToList());
    }

    private static SeenApp AsRow(SiteSummary s)
    {
        var addresses = string.Join(", ", s.Domains);
        // A website whose name is its address doesn't need it twice.
        var named = addresses == s.Name;
        var about = s.ListName is not null ? named ? "Uses the group’s setting" : addresses
            : s.RuleId is null ? $"Goes by your setting for {addresses}"
            : named ? "Has its own setting" : s.Domains.Count > 1 ? $"One setting for {addresses}" : $"Has its own setting · {addresses}";
        return new()
        {
            Path = s.Site, DisplayName = s.Name, ExeName = about, RuleId = s.RuleId ?? WebsitesPage.InList, RuleName = s.Name,
            Group = s.Group, GroupId = s.GroupId, GroupName = s.GroupName, GroupAlways = s.GroupAlways, InHomework = s.InHomework,
        };
    }

    private async Task SetAsync(SeenApp site, Group group, string? groupId)
    {
        var how = (_status ?? new StatusInfo()).Choice(group, groupId);
        // The group is off in homework mode until a parent allows it, so a parent should know that this one isn't.
        var keptOut = WebsitesPage.CanRemove(site) && site is { Group: Group.Always, InHomework: false };
        var homework = _group == SiteListGroups.Ai && group == Group.Always && !keptOut ? ", in homework mode too" : "";
        if (await _send(new IpcRequest { Command = IpcCommands.SetSiteGroup, Site = site.Path, Group = group, GroupId = groupId }, $"{site.DisplayName}: {how}{homework}.")) await LoadAsync();
    }
}
