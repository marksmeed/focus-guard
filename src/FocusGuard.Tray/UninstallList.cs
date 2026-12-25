using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// "Not needed?" on the Apps page: the apps that can probably go, and those that depend on the family. Each says what it is
/// for and why it is here, with a button that asks before anything happens.
/// </summary>
internal sealed class UninstallList : Panel
{
    private readonly Label _empty = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private string? _shown;
    private bool _placing;

    public UninstallList()
    {
        BackColor = Theme.WindowBg;
        AutoScroll = true;
        DoubleBuffered = true;
        _empty.AutoSize = false;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.Visible = false;
        Controls.Add(_empty);
    }

    public event EventHandler<UninstallOffer>? Chosen;
    /// <summary>The arrow was pressed: where to show the menu with the app's rules.</summary>
    public event Action<SeenApp, Control, Point>? MenuWanted;

    /// <param name="hasMenu">Whether there is something to choose for an app besides uninstalling it.</param>
    public void SetOffers(IReadOnlyList<UninstallOffer> offers, Func<SeenApp, bool> hasMenu, string empty)
    {
        // Unchanged: don't rebuild under the mouse.
        var key = string.Join("\n", offers.Select(o => $"{o.App.Path}|{o.Program.Key}|{o.Program.Package}|{o.Name}|{o.What}|{o.Why}|{o.NotNeeded}|{hasMenu(o.App)}")) + "\n" + empty;
        if (key == _shown) return;
        _shown = key;
        SuspendLayout();
        foreach (var old in Controls.OfType<Section>().ToList()) old.Dispose();
        _empty.Text = empty;
        _empty.Visible = offers.Count == 0;
        Add("You can probably remove these", offers.Where(o => o.NotNeeded).ToList(), FlatButton.Kind.Primary);
        Add("It depends on your family", offers.Where(o => !o.NotNeeded).ToList(), FlatButton.Kind.Secondary);
        ResumeLayout(false);
        PerformLayout();

        void Add(string title, List<UninstallOffer> some, FlatButton.Kind kind)
        {
            if (some.Count == 0) return;
            var section = new Section(title);
            foreach (var offer in some)
            {
                var row = new Row(offer, kind, hasMenu(offer.App));
                row.Uninstall.Click += (_, _) => Chosen?.Invoke(this, offer);
                row.Menu.Click += (_, _) => MenuWanted?.Invoke(offer.App, row.Menu, new Point(row.Menu.Width, row.Menu.Height));
                section.Controls.Add(row);
            }
            Controls.Add(section);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_placing) return;
        for (var pass = 0; pass < 2; pass++)
        {
            var width = ClientSize.Width;
            PlaceSections();
            base.OnLayout(e); // Shows or hides the scroll bar, which can change the width.
            if (ClientSize.Width == width) break;
        }
    }

    private void PlaceSections()
    {
        if (_placing || ClientSize.Width < 100) return;
        _placing = true;
        var y = AutoScrollPosition.Y;
        _empty.SetBounds(0, y, ClientSize.Width, LogicalToDeviceUnits(80));
        foreach (var section in Controls.OfType<Section>())
        {
            section.SetBounds(0, y, ClientSize.Width, section.Place(ClientSize.Width));
            y = section.Bottom + LogicalToDeviceUnits(12);
        }
        _placing = false;
    }

    /// <summary>A card with a title and its apps.</summary>
    private sealed class Section : Card
    {
        private readonly Label _title;

        public Section(string title)
        {
            _title = Theme.Label(title, Theme.BodyBold);
            _title.BackColor = Theme.CardBg;
            _title.UseMnemonic = false;
            Padding = new Padding(1);
            Controls.Add(_title);
        }

        /// <summary>Puts the rows under each other, and gives the height that takes.</summary>
        public int Place(int width)
        {
            _title.Location = new Point(LogicalToDeviceUnits(16), LogicalToDeviceUnits(12));
            var y = _title.Bottom + LogicalToDeviceUnits(4);
            foreach (var row in Controls.OfType<Row>())
            {
                row.SetBounds(1, y, width - 2, row.HeightFor(width - 2));
                y = row.Bottom;
            }
            return y + LogicalToDeviceUnits(4);
        }
    }

    private sealed class Row : Control
    {
        private const TextFormatFlags Wrapped = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        private readonly UninstallOffer _offer;
        public readonly FlatButton Uninstall;
        public readonly FlatButton Menu = new("", FlatButton.Kind.Secondary, Theme.Glyph.ChevronDown) { AccessibleName = "More choices" };

        public Row(UninstallOffer offer, FlatButton.Kind kind, bool hasMenu)
        {
            _offer = offer;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.CardBg;
            AccessibleName = $"{offer.Name}. {offer.What} {offer.Why}";
            Uninstall = new FlatButton("Uninstall", kind) { AccessibleName = $"Uninstall {offer.Name}" };
            Menu.Width = 38;
            Menu.Visible = hasMenu;
            Controls.Add(Uninstall);
            Controls.Add(Menu);
        }

        private int TextLeft => LogicalToDeviceUnits(60);
        private int TextWidth(int width) => width - TextLeft - Uninstall.Width - Menu.Width - LogicalToDeviceUnits(16 + 8 + 16);
        private static int Tall(string text, Font font, int width) => text.Length == 0 ? 0 : TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Wrapped).Height;

        public int HeightFor(int width)
        {
            var wide = TextWidth(width);
            var text = Tall(_offer.Name, Theme.BodyBold, wide) + Tall(_offer.What, Theme.Hint, wide) + Tall(_offer.Why, Theme.Hint, wide);
            return Math.Max(text, LogicalToDeviceUnits(36)) + LogicalToDeviceUnits(20);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            // The arrow keeps its place when there is none, so that the buttons line up.
            Menu.Location = new Point(Width - Menu.Width - LogicalToDeviceUnits(16), (Height - Menu.Height) / 2);
            Uninstall.Location = new Point(Menu.Left - Uninstall.Width - LogicalToDeviceUnits(8), (Height - Uninstall.Height) / 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, LogicalToDeviceUnits(16), 0, Width - LogicalToDeviceUnits(16), 0);
            var (y, wide, size) = (LogicalToDeviceUnits(10), TextWidth(Width), LogicalToDeviceUnits(32));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(AppIcons.Soon(_offer.App.Path, _offer.Name, this), LogicalToDeviceUnits(16), y + LogicalToDeviceUnits(2), size, size);
            foreach (var (text, font, colour) in new[] { (_offer.Name, Theme.BodyBold, Theme.Text), (_offer.What, Theme.Hint, Theme.TextSecondary), (_offer.Why, Theme.Hint, Theme.Text) })
            {
                var tall = Tall(text, font, wide);
                TextRenderer.DrawText(g, text, font, new Rectangle(TextLeft, y, wide, tall), colour, Wrapped);
                y += tall;
            }
        }
    }
}

/// <summary>Asks before an app is uninstalled. Yes is Uninstall. Retry is Block, which is offered for a game because its saves stay.</summary>
internal sealed class UninstallDialog : StyledDialog
{
    private const int Wide = 440;

    public UninstallDialog(UninstallOffer offer, bool canBlock)
        : base("FocusGuard", $"Uninstall {offer.Name}?", Theme.Glyph.Apps, offer.Game ? Theme.Warn : Theme.Accent, offer.Game ? Theme.WarnBg : Theme.AccentLight, Wide)
    {
        StartPosition = FormStartPosition.CenterParent;
        // What will go is what Windows lists, so its name is always there when ours is another.
        var from = offer.Program.Publisher is { Length: > 0 } maker ? $"rom {maker}" : null;
        if (offer.Program.Package is null && !offer.Program.Name.Equals(offer.Name, StringComparison.CurrentCultureIgnoreCase)) Say($"Windows lists it as “{offer.Program.Name}”{(from is null ? "" : ", f" + from)}.", Theme.Hint, Theme.TextSecondary);
        else if (from is not null) Say("F" + from, Theme.Hint, Theme.TextSecondary);
        if (offer.Game)
        {
            var warning = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, BackColor = Theme.WarnBg, Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0, 2, 0, 10), MinimumSize = new Size(Wide - 48, 0) };
            warning.Controls.Add(Line("Saved games may be lost.", Theme.BodyBold, Theme.Warn, Wide - 80));
            warning.Controls.Add(Line("FocusGuard can’t tell whether they are kept online.", Theme.Body, Theme.Text, Wide - 80));
            Body.Controls.Add(warning);
            if (canBlock) Say("Blocking it keeps the game and its saves on this PC.");
        }
        foreach (var line in Core.Uninstall.Before(offer)) Say(line);

        // From the right.
        if (offer.Game && canBlock) AddButton("Block it instead", FlatButton.Kind.Primary, DialogResult.Retry);
        var uninstall = offer.Game && canBlock ? null : AddButton("Uninstall", FlatButton.Kind.Primary, DialogResult.Yes);
        CancelButton = AddButton("Keep it", FlatButton.Kind.Secondary, DialogResult.Cancel);
        if (uninstall is null) AddButton("Uninstall", FlatButton.Kind.Secondary, DialogResult.Yes);

        void Say(string text, Font? font = null, Color? colour = null) => Body.Controls.Add(Line(text, font ?? Theme.Body, colour ?? Theme.Text, Wide - 48));
    }

    internal static Label Line(string text, Font font, Color colour, int width)
    {
        var label = Theme.Label(text, font, colour);
        label.UseMnemonic = false;
        label.MaximumSize = new Size(width, 0);
        label.Margin = new Padding(0, 0, 0, 8);
        return label;
    }
}

/// <summary>What is happening with an uninstall, or how it ended.</summary>
internal sealed class UninstallNews : StyledDialog
{
    private UninstallNews(string title, string glyph, Color tint, Color circle, string button, params string[] lines) : base("FocusGuard", title, glyph, tint, circle, 400)
    {
        StartPosition = FormStartPosition.CenterParent;
        foreach (var line in lines) Body.Controls.Add(UninstallDialog.Line(line, Theme.Body, Theme.Text, 352));
        CancelButton = AddButton(button, FlatButton.Kind.Secondary, DialogResult.Cancel);
    }

    /// <summary>While its uninstaller is open. The panel closes this when the app has gone.</summary>
    public static UninstallNews Waiting(UninstallOffer offer) => offer.Program.Package is null
        ? new($"Uninstalling {offer.Name}", Theme.Glyph.Hourglass, Theme.Accent, Theme.AccentLight, "Close", "Follow the steps in its own window. It may be behind this one.", "This closes by itself when the app has gone. If you changed your mind, press Close.")
        : new($"Uninstalling {offer.Name}", Theme.Glyph.Hourglass, Theme.Accent, Theme.AccentLight, "Close", "Windows is removing it. This takes a few seconds.");

    public static UninstallNews Gone(UninstallOffer offer) =>
        new($"{offer.Name} has gone", Theme.Glyph.Check, Theme.Ok, Theme.OkBg, "OK", "It’s no longer on Windows’ list of installed apps.", "This is in Activity too.");
}
