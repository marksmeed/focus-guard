namespace FocusGuard.Tray;

/// <summary>A question above a row of ready-made times, whose last choice asks for any other.</summary>
internal sealed class LimitChooser : TableLayoutPanel
{
    private readonly Segmented _times = new() { Margin = PxPad(3, 4, 0, 10), Anchor = AnchorStyles.Left };
    private readonly (string Label, int Minutes)[] _ready;
    private readonly int _most;

    public event EventHandler? Changed;

    /// <param name="title">The heading of the box that asks for another time.</param>
    /// <param name="explanation">What that box says the time is for.</param>
    /// <param name="most">How wide the times can get, at 100% display scaling.</param>
    public LimitChooser(string label, string title, string explanation, (string Label, int Minutes)[] ready, int most = 490)
    {
        (_ready, _most) = (ready, most);
        (ColumnCount, RowCount, AutoSize, AutoSizeMode, Dock, BackColor, Margin) = (1, 2, true, AutoSizeMode.GrowAndShrink, DockStyle.Fill, Theme.CardBg, Padding.Empty);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(Theme.Label(label, Theme.Body, Theme.TextSecondary), 0, 0);
        Controls.Add(_times, 0, 1);
        _times.AccessibleName = label;
        _times.Width = Px(200);
        ParentForm.SetLimitItems(_times, ready, ready[0].Minutes);
        _times.SelectionChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _times.ItemClicking = i =>
        {
            if (i != _times.Count - 1) return false;
            using var dialog = new LimitDialog(title, explanation, Minutes > 0 && _times.SelectedIndex == i ? Minutes : null);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return true;
            Minutes = dialog.Minutes;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        };
        SizeChanged += (_, _) => _times.Width = Math.Clamp(ClientSize.Width - Px(6), Px(200), Px(_most));
    }

    /// <summary>The time chosen, or the number of a choice that isn't a time, such as "No limit".</summary>
    public int Minutes
    {
        get => _times.SelectedValue is int minutes ? minutes : 0;
        set => ParentForm.SetLimitItems(_times, _ready, value);
    }
}
