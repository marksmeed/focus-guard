using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>How to put a password on an antivirus. Yes: the parent has set one. No: there is none any more.</summary>
internal sealed class AntivirusDialog : StyledDialog
{
    private const int Wide = 440;

    public AntivirusDialog(AntivirusProduct product, bool hasPassword)
        : base("FocusGuard", $"Put a password on {product.Name}", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, Wide)
    {
        StartPosition = FormStartPosition.CenterParent;
        Body.Controls.Add(UninstallDialog.Line("FocusGuard can’t do this for you. It takes about two minutes.", Theme.Body, Theme.TextSecondary, Wide - 48));
        var steps = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Color.White, Margin = new Padding(0, 0, 0, 4) };
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < product.Steps.Length; i++)
        {
            steps.Controls.Add(UninstallDialog.Line($"{i + 1}.", Theme.BodyBold, Theme.Accent, 24), 0, i);
            steps.Controls.Add(UninstallDialog.Line(product.Steps[i], Theme.Body, Theme.Text, Wide - 48 - 32), 1, i);
        }
        Body.Controls.Add(steps);
        var warning = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, BackColor = Theme.WarnBg, Padding = new Padding(12, 10, 12, 2), Margin = new Padding(0, 2, 0, 10), MinimumSize = new Size(Wide - 48, 0) };
        warning.Controls.Add(UninstallDialog.Line("Use a password your child doesn’t know, not your FocusGuard PIN.", Theme.Body, Theme.Text, Wide - 80));
        if (product.Note is { } note) warning.Controls.Add(UninstallDialog.Line(note, Theme.Body, Theme.Text, Wide - 80));
        Body.Controls.Add(warning);

        // From the right.
        if (hasPassword)
        {
            CancelButton = AddButton("Close", FlatButton.Kind.Primary, DialogResult.Cancel);
            AddButton("It has no password", FlatButton.Kind.Secondary, DialogResult.No);
        }
        else
        {
            AddButton("I’ve set it", FlatButton.Kind.Primary, DialogResult.Yes);
            CancelButton = AddButton("Not now", FlatButton.Kind.Secondary, DialogResult.Cancel);
        }
    }
}

/// <summary>Says that an antivirus came or went.</summary>
internal sealed class AntivirusNewsDialog : StyledDialog
{
    public AntivirusNewsDialog(AntivirusNews news)
        : base("FocusGuard", Antivirus.NewsTitle(news), Theme.Glyph.Shield, Theme.Warn, Theme.WarnBg, 420)
    {
        StartPosition = FormStartPosition.CenterParent;
        foreach (var line in new[] { $"Noticed on {news.At.ToLocalTime():dddd d MMMM 'at' HH:mm}. If you didn’t {(news.Gone ? "remove" : "install")} it, ask who did.", "This is in Activity too." })
            Body.Controls.Add(UninstallDialog.Line(line, Theme.Body, Theme.Text, 372));
        CancelButton = AddButton("OK", FlatButton.Kind.Primary, DialogResult.Cancel);
    }
}
