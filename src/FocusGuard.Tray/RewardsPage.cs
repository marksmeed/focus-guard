using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The Parent panel's Rewards page: so long revising on the websites a parent chooses earns extra time in an app group.</summary>
internal sealed class RewardsPage : UserControl
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;
    private readonly ToggleSwitch _on = new() { Anchor = AnchorStyles.Right, AccessibleName = "Rewards on or off", Text = "Rewards on or off" };
    private readonly Label _state = Theme.Label("Rewards are off", Theme.CardTitle);
    private readonly Label _today = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly List<(CheckBox Tick, RewardWebsite Website)> _websites = new();
    private readonly TextBox _others = new() { Font = Theme.Body, MaxLength = 500, AccessibleName = "Other websites", PlaceholderText = "e.g. senecalearning.com, bbc.co.uk/bitesize", Margin = PxPad(3, 4, 0, 0) };
    private readonly LimitChooser _earn = new("Revising for", "Revision", "How long your child revises to earn the extra time.", new[] { ("30m", 30), ("45m", 45), ("1h", 60), ("1h 30m", 90), ("2h", 120) });
    private readonly LimitChooser _reward = new("earns this much extra time", "Extra time", "The extra time your child gets each time.", new[] { ("10m", 10), ("15m", 15), ("20m", 20), ("30m", 30), ("1h", 60) });
    private readonly LimitChooser _most = new("The most they can earn in a day", "Most in a day", "The most extra time your child can earn in one day.", new[] { ("30m", 30), ("1h", 60), ("1h 30m", 90), ("2h", 120), ("3h", 180) });
    private readonly ComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(220), Font = Theme.Body, AccessibleName = "What the extra time is for", Margin = PxPad(3, 4, 0, 12) };
    private readonly ParentForm.RadioCard _askMe = new("Ask me each time", "A request comes to your phone and this panel, and you say yes.") { Dock = DockStyle.Fill };
    private readonly ParentForm.RadioCard _byItself = new("Give it straight away", "Your child can start the time as soon as it’s earned.") { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly FlatButton _save = new("Save changes", FlatButton.Kind.Primary) { Margin = PxPad(0, 0, 0, 12), Enabled = false };
    private List<AppGroup> _groups = new();
    private string _shown = "?";
    private bool _dirty, _showing;
    public bool HasUnsaved => _dirty;

    /// <summary>The rewards were changed, and this is how things stand now.</summary>
    public event EventHandler<StatusInfo>? Saved;

    public RewardsPage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        (_ask, _say) = (ask, say);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var about = Theme.Label("Your child earns extra time by revising. FocusCollie counts the time on the websites you choose, while the page is in front and being used. It can’t see their marks or which work they did.", Theme.Body, Theme.TextSecondary);

        var words = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        words.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        words.Controls.Add(_state);
        words.Controls.Add(_today);
        var switchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        switchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        switchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        switchRow.Controls.Add(words, 0, 0);
        switchRow.Controls.Add(_on, 1, 0);
        _on.Toggled += async (_, _) => await SaveAsync(!_on.Checked);

        var ticks = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = PxPad(0, 0, 0, 8) };
        foreach (var website in Rewards.Websites)
        {
            var tick = new CheckBox { Text = website.Name, AutoSize = true, Font = Theme.Body, Margin = PxPad(6, 0, 20, 0), BackColor = Theme.CardBg, Cursor = Cursors.Hand };
            tick.CheckedChanged += (_, _) => Changed();
            _websites.Add((tick, website));
            ticks.Controls.Add(tick);
        }
        _others.TextChanged += (_, _) => Changed();

        foreach (var chooser in new[] { _earn, _reward, _most }) chooser.Changed += (_, _) => Changed();
        _group.SelectedIndexChanged += (_, _) => Changed();

        var answers = new TableLayoutPanel { Dock = DockStyle.Fill, Height = Px(98), ColumnCount = 2, RowCount = 1, BackColor = Theme.CardBg, Margin = PxPad(0, 2, 0, 0) };
        answers.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        answers.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        answers.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        answers.Controls.Add(_askMe, 0, 0);
        answers.Controls.Add(_byItself, 1, 0);
        _askMe.Click += (_, _) => { Automatic = false; Changed(); };
        _byItself.Click += (_, _) => { Automatic = true; Changed(); };
        _save.Click += async (_, _) => await SaveAsync(_on.Checked);

        var saveRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        saveRow.Controls.Add(_save);

        var layout = PlanPage.Of(PlanPage.Head("Rewards", about),
            PlanPage.CardOf(switchRow),
            PlanPage.CardOf(Theme.Label("What counts as revision", Theme.CardTitle), ticks, Theme.Label("Other websites, with a comma between them", Theme.Body, Theme.TextSecondary), new FieldFrame(_others, 420)),
            PlanPage.CardOf(Theme.Label("What it earns", Theme.CardTitle), _earn, _reward, Theme.Label("to use for", Theme.Body, Theme.TextSecondary), _group, _most),
            PlanPage.CardOf(Theme.Label("When some is earned", Theme.CardTitle), answers),
            saveRow);
        layout.Resize += (_, _) =>
        {
            about.MaximumSize = new Size(Math.Max(Px(200), layout.ClientSize.Width - Px(12)), 0);
            // Beside the switch. Without this the card would be a line too short once the words take two.
            _today.MaximumSize = _state.MaximumSize = new Size(Math.Max(Px(200), layout.ClientSize.Width - Px(32 + 6 + 6) - _on.Width - Px(8)), 0);
        };
        Controls.Add(layout);
        Fill(new RewardPlan { Sites = Rewards.Websites[0].Sites.ToList() });
    }

    private bool Automatic
    {
        get => _byItself.Checked;
        set => (_byItself.Checked, _askMe.Checked) = (value, !value);
    }

    private void Changed()
    {
        if (_showing) return;
        _dirty = true;
        _save.Enabled = true;
    }

    public void ShowStatus(StatusInfo status)
    {
        var plan = status.Rewards ?? new RewardPlan();
        _on.Checked = plan.On;
        var state = plan.On ? "Rewards are on" : "Rewards are off";
        if (_state.Text != state) _state.Text = state;
        var today = !plan.On ? "Choose below what counts and what it earns, then turn it on."
            : status.Day?.Reward is not { } card ? "Nothing is being counted right now."
            : string.Join(" ", new[]
            {
                card.AllEarned ? "All of today’s extra time is earned." : $"Today: {card.DoneMinutes} of {card.EarnMinutes} minutes towards the next {ActivityLog.Duration(card.RewardMinutes)}.",
                card.WaitingMinutes > 0 ? $"{ActivityLog.Duration(card.WaitingMinutes)} of extra time is waiting for your answer." : null,
                card.ReadyMinutes > 0 ? $"{ActivityLog.Duration(card.ReadyMinutes)} is theirs to start." : null,
            }.OfType<string>());
        if (_today.Text != today) _today.Text = today;
        // The status comes every few seconds: what a parent is choosing stays as it is.
        var shown = Ipc.Serialize(plan) + string.Join("|", status.Groups.Select(g => $"{g.Id}{g.Name}{g.AlwaysAllowed}"));
        if (_dirty || _shown == shown) return;
        _shown = shown;
        _groups = status.Groups.Where(g => !g.AlwaysAllowed).ToList();
        // Nothing chosen yet: the usual start.
        Fill(plan.Sites.Count == 0 && !plan.On ? plan with { Sites = Rewards.Websites[0].Sites.ToList() } : plan);
    }

    private void Fill(RewardPlan plan)
    {
        _showing = true;
        foreach (var (tick, website) in _websites) tick.Checked = website.Sites.Any(plan.Sites.Contains);
        _others.Text = string.Join(", ", plan.Sites.Where(s => !Rewards.Websites.Any(w => w.Sites.Contains(s))).Select(SiteNames.Display));
        (_earn.Minutes, _reward.Minutes, _most.Minutes) = (plan.EarnMinutes, plan.RewardMinutes, plan.MaxMinutesADay);
        _group.Items.Clear();
        _group.Items.AddRange(_groups.Select(g => (object)g.Name).ToArray());
        var chosen = _groups.FindIndex(g => g.Id == plan.GroupId);
        if (_groups.Count > 0) _group.SelectedIndex = Math.Max(0, chosen >= 0 ? chosen : _groups.FindIndex(g => g.Id == "games"));
        Automatic = plan.Automatic;
        _showing = false;
    }

    private async Task SaveAsync(bool on)
    {
        var plan = new RewardPlan
        {
            On = on, Sites = _websites.Where(w => w.Tick.Checked).SelectMany(w => w.Website.Sites).Concat(_others.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)).ToList(),
            EarnMinutes = _earn.Minutes, RewardMinutes = _reward.Minutes, MaxMinutesADay = _most.Minutes,
            GroupId = _group.SelectedIndex >= 0 ? _groups[_group.SelectedIndex].Id : "", Automatic = Automatic,
        };
        _on.Enabled = _save.Enabled = false;
        var response = await _ask(new IpcRequest { Command = IpcCommands.SetRewards, Rewards = plan });
        if (IsDisposed) return;
        _on.Enabled = true;
        _save.Enabled = !response.Ok;
        _dirty = !response.Ok;
        _say(response.Ok, !response.Ok ? response.Error : on == _on.Checked ? "Saved." : on ? "Rewards are on. Your child sees them on their page." : "Rewards are off.");
        if (response is { Ok: true, Status: { } status }) Saved?.Invoke(this, status);
    }
}
