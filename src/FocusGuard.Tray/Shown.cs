using System.Diagnostics.CodeAnalysis;
using FocusGuard.Core;
using Forms = System.Windows.Forms;

namespace FocusGuard.Tray;

// The Windows controls this program uses, under their own names, so that whatever is put on a window shows in the reader's language
// (see Words). Everything else in the program goes on in English. What a person types, in a TextBox, is never changed.

internal class Label : Forms.Label
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class LinkLabel : Forms.LinkLabel
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class Button : Forms.Button
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class CheckBox : Forms.CheckBox
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class ComboBox : Forms.ComboBox
{
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }

    protected override void OnFormat(ListControlConvertEventArgs e)
    {
        base.OnFormat(e);
        if (e.ListItem is string text) e.Value = Words.Tr(text);
    }

    public ComboBox() => FormattingEnabled = true;
}

internal class DateTimePicker : Forms.DateTimePicker
{
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

/// <summary>What is typed in it stays as it is. Only the grey hint and its name for screen readers are words of ours.</summary>
internal class TextBox : Forms.TextBox
{
    [AllowNull] public override string PlaceholderText { get => base.PlaceholderText; set => base.PlaceholderText = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

/// <summary>For the controls the program draws itself, which draw their text with <see cref="TextRenderer"/>.</summary>
internal class DrawnControl : Forms.Control
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class Panel : Forms.Panel
{
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class ListView : Forms.ListView
{
    public new string? AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
}

internal class Form : Forms.Form
{
    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class ToolStripMenuItem : Forms.ToolStripMenuItem
{
    public ToolStripMenuItem() { }
    public ToolStripMenuItem(string text, Image? image = null, EventHandler? clicked = null) : base(Words.Tr(text), image, clicked) { }

    [AllowNull] public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class ContextMenuStrip : Forms.ContextMenuStrip
{
    // Items.Add(text) makes its item here.
    protected override ToolStripItem CreateDefaultItem(string? text, Image? image, EventHandler? onClick) =>
        text == "-" ? base.CreateDefaultItem(text, image, onClick) : new ToolStripMenuItem(text ?? "", image, onClick);
}

internal class ToolTip : Forms.ToolTip
{
    public new void SetToolTip(Forms.Control control, string? caption) => base.SetToolTip(control, Words.Tr(caption));
}

internal static class TextRenderer
{
    /// <summary>For the program that draws every window (tools/TrayShots): told each text that is longer than its room.</summary>
    internal static Action<string>? CutOff { get; set; }

    public static void DrawText(Graphics g, string? text, Font font, Rectangle bounds, Color colour, TextFormatFlags flags = TextFormatFlags.Default)
    {
        text = Words.Tr(text);
        Forms.TextRenderer.DrawText(g, text, font, bounds, colour, flags);
        if (CutOff is null || text.Length < 2) return;
        var wraps = flags.HasFlag(TextFormatFlags.WordBreak);
        // Text at a side keeps a little room there, and needs it too. Text in the middle doesn't.
        var needs = Forms.TextRenderer.MeasureText(g, text, font, wraps ? bounds.Size : Size.Empty, wraps || flags.HasFlag(TextFormatFlags.HorizontalCenter) ? flags | TextFormatFlags.NoPadding : flags);
        if (wraps ? needs.Height > bounds.Height + 2 : needs.Width > bounds.Width + 2) CutOff(text);
    }
    public static void DrawText(Graphics g, string? text, Font font, Point at, Color colour) => Forms.TextRenderer.DrawText(g, Words.Tr(text), font, at, colour);
    public static Size MeasureText(string? text, Font font) => Forms.TextRenderer.MeasureText(Words.Tr(text), font);
    public static Size MeasureText(string? text, Font font, Size room, TextFormatFlags flags) => Forms.TextRenderer.MeasureText(Words.Tr(text), font, room, flags);
    public static Size MeasureText(Graphics g, string? text, Font font) => Forms.TextRenderer.MeasureText(g, Words.Tr(text), font);
    public static Size MeasureText(Graphics g, string? text, Font font, Size room, TextFormatFlags flags) => Forms.TextRenderer.MeasureText(g, Words.Tr(text), font, room, flags);
}

internal static class MessageBox
{
    public static DialogResult Show(string? text, string title, MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None) =>
        Forms.MessageBox.Show(Words.Tr(text), Words.Tr(title), buttons, icon);
    public static DialogResult Show(IWin32Window owner, string? text, string title, MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None, MessageBoxDefaultButton button = MessageBoxDefaultButton.Button1) =>
        Forms.MessageBox.Show(owner, Words.Tr(text), Words.Tr(title), buttons, icon, button);
}

/// <summary>The icon by the clock.</summary>
internal static class ShownOnTaskbar
{
    public static void Say(this NotifyIcon icon, int milliseconds, string title, string text, ToolTipIcon picture = ToolTipIcon.Info) =>
        icon.ShowBalloonTip(milliseconds, Words.Tr(title), Words.Tr(text), picture);
}
