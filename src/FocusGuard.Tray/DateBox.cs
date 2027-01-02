using System.Globalization;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// A date box with a calendar, such as "Thu 24 Dec 2026". Windows draws each part of a date in a space of its own, as wide
/// as the widest day or month, so the gaps come out uneven and a figure can be cut off. Here the whole date is one piece
/// of text, spaced as usual. It then has no parts to step through, so the arrow keys change the day instead.
/// </summary>
internal sealed class DateBox : DateTimePicker
{
    private bool _open;

    public DateBox()
    {
        Font = Theme.Body;
        Format = DateTimePickerFormat.Custom;
        ShowDate();
    }

    /// <summary>In quotes it is plain text, which Windows draws as it stands.</summary>
    private void ShowDate() => CustomFormat = $"'{Words.Tr(Value.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture)).Replace("'", "''")}'";

    protected override void OnValueChanged(EventArgs e)
    {
        ShowDate();
        base.OnValueChanged(e);
    }

    protected override void OnDropDown(EventArgs e) { _open = true; base.OnDropDown(e); }
    protected override void OnCloseUp(EventArgs e) { _open = false; base.OnCloseUp(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // The open calendar has its own keys, and Alt with an arrow opens it.
        if (e.Handled || _open || e.Modifiers != Keys.None || (ShowCheckBox && !Checked)) return;
        DateTime? to = e.KeyCode switch
        {
            Keys.Up => Value.AddDays(1),
            Keys.Down => Value.AddDays(-1),
            Keys.PageUp => Value.AddMonths(1),
            Keys.PageDown => Value.AddMonths(-1),
            _ => null,
        };
        if (to is not { } date) return;
        e.Handled = true;
        if (date.Date >= MinDate.Date && date.Date <= MaxDate.Date) Value = date < MinDate ? MinDate : date > MaxDate ? MaxDate : date;
    }
}
