using System;
using System.Drawing;
using System.Windows.Forms;
using FocusGuard.Core;
using Forms = System.Windows.Forms;

namespace FocusGuard.Setup;

// The same as Shown.cs in the tray: the Windows controls that Setup uses, showing their words in the language of Windows.

internal class Label : Forms.Label
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class LinkLabel : Forms.LinkLabel
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class Button : Forms.Button
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class CheckBox : Forms.CheckBox
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

/// <summary>For the controls Setup draws itself.</summary>
internal class DrawnControl : Forms.Control
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
    public new string AccessibleName { get => base.AccessibleName; set => base.AccessibleName = Words.Tr(value); }
    public new string AccessibleDescription { get => base.AccessibleDescription; set => base.AccessibleDescription = Words.Tr(value); }
}

internal class Form : Forms.Form
{
    public override string Text { get => base.Text; set => base.Text = Words.Tr(value); }
}

internal class ToolTip : Forms.ToolTip
{
    public new void SetToolTip(Forms.Control control, string? caption) => base.SetToolTip(control, Words.Tr(caption));
}

internal static class TextRenderer
{
    public static void DrawText(Graphics g, string? text, Font font, Rectangle bounds, Color colour, TextFormatFlags flags = TextFormatFlags.Default) => Forms.TextRenderer.DrawText(g, Words.Tr(text), font, bounds, colour, flags);
    public static void DrawText(Graphics g, string? text, Font font, Point at, Color colour) => Forms.TextRenderer.DrawText(g, Words.Tr(text), font, at, colour);
    public static Size MeasureText(string? text, Font font) => Forms.TextRenderer.MeasureText(Words.Tr(text), font);
    public static Size MeasureText(string? text, Font font, Size room, TextFormatFlags flags) => Forms.TextRenderer.MeasureText(Words.Tr(text), font, room, flags);
}
