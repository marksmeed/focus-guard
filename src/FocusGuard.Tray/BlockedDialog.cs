using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>What the pop-up says and which app it is about.</summary>
internal sealed record AppNotice(string Title, string Detail, string? RuleId, string ItemName)
{
    public static AppNotice Closed(BlockEvent e) => new(
        $"{e.ItemName} was closed",
        e.NextAllowedAt is { } next ? $"{e.Reason}. It's allowed again {Format.When(next)}." : $"{e.Reason}.",
        e.RuleId, e.ItemName);

    public static AppNotice ClosingSoon(ClosingSoon c, int minutesLeft) => new(
        $"{c.ItemName} closes in {(minutesLeft <= 1 ? "1 minute" : $"{minutesLeft} minutes")}",
        $"Its time ends at {Format.When(c.At)}. Save your work now.",
        c.RuleId, c.ItemName);
}

/// <summary>
/// Pops up when FocusGuard closes an app, or is about to, saying what and why, with three choices:
/// OK, ask a parent for more time, or let a parent who is at the PC allow it with the PIN.
/// </summary>
internal sealed class BlockedDialog : Form
{
    private static readonly int[] AskMinutes = { 15, 30, 60 };

    private readonly Label _title = new() { AutoSize = true, MaximumSize = new Size(380, 0), Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 12f, FontStyle.Bold) };
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(3, 6, 3, 12) };
    private readonly ComboBox _minutes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(3, 8, 3, 0) };
    private AppNotice _event;

    public BlockedDialog(AppNotice blocked)
    {
        _event = blocked;
        Text = "FocusGuard";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        foreach (var m in AskMinutes) _minutes.Items.Add($"{m} minutes");
        _minutes.SelectedIndex = 1;

        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        var ask = new Button { Text = "Ask for more time", AutoSize = true };
        ask.Click += async (_, _) => await AskAsync();
        var parent = new Button { Text = "Parent is here", AutoSize = true };
        parent.Click += async (_, _) => await ParentAllowAsync();

        var minutesRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        minutesRow.Controls.Add(new Label { Text = "How long:", AutoSize = true, Margin = new Padding(3, 6, 6, 0) });
        minutesRow.Controls.Add(_minutes);

        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, ask, parent });

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        stack.Controls.AddRange(new Control[] { _title, _detail, minutesRow, buttons, _result });
        Controls.Add(stack);
        AcceptButton = ok;
        CancelButton = ok;
        Show(blocked);
    }

    /// <summary>Shows a newer notice in the same window instead of stacking windows.</summary>
    public void Show(AppNotice notice)
    {
        _event = notice;
        _title.Text = notice.Title;
        _detail.Text = notice.Detail;
        _result.Text = "";
    }

    private int Minutes => AskMinutes[Math.Max(0, _minutes.SelectedIndex)];

    private async Task AskAsync()
    {
        var response = await PipeClient.SendAsync(new IpcRequest
        {
            Command = IpcCommands.AskForTime, RuleId = _event.RuleId, Minutes = Minutes,
        });
        _result.ForeColor = response.Ok ? Color.DarkGreen : Color.DarkRed;
        _result.Text = response.Ok
            ? $"Asked for {Minutes} minutes of {_event.ItemName}. A parent can allow it."
            : response.Error;
    }

    private async Task ParentAllowAsync()
    {
        string? error = null;
        while (true)
        {
            using var prompt = new PinPromptDialog(error);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            var response = await PipeClient.SendAsync(new IpcRequest
            {
                Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem,
                RuleId = _event.RuleId, Minutes = Minutes, Pin = prompt.Pin,
            });
            if (response.Ok)
            {
                MessageBox.Show(this, $"{_event.ItemName} is allowed for {Minutes} more minutes.", "FocusGuard");
                Close();
                return;
            }
            error = response.Error;
        }
    }
}
