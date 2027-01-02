using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>Every website whose name was sent to be looked up, and what came of it. Opened from Settings.</summary>
internal sealed class SentSitesDialog : StyledDialog
{
    private const int ListWidth = 560, Inner = ListWidth - 48;

    public SentSitesDialog(IReadOnlyList<SentSite> sent)
        : base("FocusCollie", "Names that were sent", Theme.Glyph.Globe, Theme.Accent, Theme.AccentLight, ListWidth)
    {
        StartPosition = FormStartPosition.CenterParent;
        var about = Theme.Label("Only these names were sent, one at a time. Nothing said whose PC it was. Each stays on this list for 60 days.", Theme.Body, Theme.TextSecondary);
        about.MaximumSize = PxSize(Inner, 0);
        about.Margin = PxPad(0, 0, 0, 10);
        Body.Controls.Add(about);
        if (sent.Count == 0) Body.Controls.Add(Theme.Label("None yet.", Theme.BodyBold));
        else
        {
            var list = new ListView
            {
                View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, MultiSelect = false, BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Body, Size = PxSize(Inner, 300), Margin = PxPad(0, 0, 0, 8), AccessibleName = "Names that were sent",
            };
            list.Columns.Add(Words.Tr("Website"), Px(215));
            list.Columns.Add(Words.Tr("Sent"), Px(105));
            list.Columns.Add(Words.Tr("What we found"), Px(Inner - 215 - 105) - SystemInformation.VerticalScrollBarWidth - Px(4));
            foreach (var s in sent) list.Items.Add(new ListViewItem(new[] { s.Site, Words.Tr(s.At.ToLocalTime().ToString("d MMM HH:mm")), Words.Tr(Answer(s)) }));
            Body.Controls.Add(list);
        }
        AcceptButton = CancelButton = AddButton("Close", FlatButton.Kind.Primary, DialogResult.OK);
        Fit();
    }

    private static string Answer(SentSite s) => s switch
    {
        { Kind: null } => "Being looked up",
        { Kind: SiteKinds.Unclear } => "Couldn’t tell",
        _ => SiteKinds.GroupOf(s.Kind)?.Name ?? "Looks fine",
    };
}
