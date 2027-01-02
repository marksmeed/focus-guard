using FocusGuard.Core;
using QRCoder;

namespace FocusGuard.Tray;

/// <summary>The Parent panel's Phones page: shows a code for connecting a phone, and lists the phones that are connected.</summary>
internal sealed class PhonesPage : UserControl
{
    /// <summary>Asks the service with the PIN and returns its answer.</summary>
    private readonly Func<IpcRequest, Task<IpcResponse>> _ask;
    private readonly Action<bool, string?> _say;

    private readonly QrBox _qr = new() { Visible = false, Dock = DockStyle.Left };
    private readonly Label _heading = Theme.Label("Connect a phone", Theme.CardTitle);
    private readonly Label _steps = Theme.Label("", Theme.Body, Theme.Text);
    private readonly Label _expires = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _connect = new("Connect a phone", FlatButton.Kind.Primary);
    private readonly FlatButton _hide = new("Hide code") { Visible = false };
    private readonly FlowLayoutPanel _rows = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CardBg };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.WindowBg };
    private readonly Card _shareCard = new() { Dock = DockStyle.Fill, Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 8), Visible = false };
    private readonly Label _shareText = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _stopSharing = new("Stop sharing", FlatButton.Kind.Danger) { Anchor = AnchorStyles.Right };
    private List<string> _sharedWith = new();
    private PhoneOffer? _offer;
    private Action? _fit;
    private List<PhoneSummary>? _phones;

    public PhonesPage(Func<IpcRequest, Task<IpcResponse>> ask, Action<bool, string?> say)
    {
        _ask = ask;
        _say = say;
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var title = new Label { Text = "Phones", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 0, 0, 10) };

        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Theme.CardBg };
        _steps.Margin = PxPad(3, 0, 3, 10);
        _expires.Margin = PxPad(3, 0, 3, 10);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Margin = Padding.Empty };
        _hide.Margin = PxPad(8, 3, 3, 3);
        buttons.Controls.AddRange(new Control[] { _connect, _hide });
        text.Controls.AddRange(new Control[] { _heading, _steps, _expires, buttons });
        text.Layout += (_, _) => _steps.MaximumSize = _expires.MaximumSize = new Size(Math.Max(Px(200), text.ClientSize.Width - Px(12)), 0);
        var connectCard = new Card { Dock = DockStyle.Fill, Padding = PxPad(16, 14, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        connectCard.Controls.Add(text);
        connectCard.Controls.Add(_qr);

        var listTitle = Theme.Label("Connected phones", Theme.CardTitle);
        listTitle.Dock = DockStyle.Top;
        var listCard = new Card { Dock = DockStyle.Fill, Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 8) };
        listCard.Controls.Add(_rows);
        listCard.Controls.Add(listTitle);

        var share = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.CardBg };
        share.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        share.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        share.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var shareWords = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Theme.CardBg, Margin = Padding.Empty };
        _shareText.UseMnemonic = false; // It names PCs.
        shareWords.Controls.Add(Theme.Label("One set of rules", Theme.CardTitle));
        shareWords.Controls.Add(_shareText);
        shareWords.Layout += (_, _) => _shareText.MaximumSize = new Size(Math.Max(Px(200), shareWords.ClientSize.Width - Px(12)), 0);
        share.Controls.Add(shareWords, 0, 0);
        share.Controls.Add(_stopSharing, 1, 0);
        _shareCard.Controls.Add(share);

        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(160)));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _layout.Controls.Add(title, 0, 0);
        _layout.Controls.Add(connectCard, 0, 1);
        _layout.Controls.Add(listCard, 0, 2);
        _layout.Controls.Add(_shareCard, 0, 3);
        Controls.Add(_layout);
        _fit = () =>
        {
            Fit(1, text, connectCard, _offer is null ? 160 : 290);
            if (_layout.RowStyles[3].Height > 0) Fit(3, shareWords, _shareCard, 118);
        };
        Resize += (_, _) => _fit();

        _connect.Click += async (_, _) => await ConnectAsync();
        _stopSharing.Click += async (_, _) => await StopSharingAsync();
        _hide.Click += (_, _) => ShowOffer(null);
        _rows.Layout += (_, _) => { foreach (Control row in _rows.Controls) row.Width = _rows.ClientSize.Width - Px(4); };
        _timer.Tick += (_, _) => { if (_offer?.Expires <= DateTimeOffset.Now) { ShowOffer(null); _say(false, "The code ran out. Press Connect a phone for a new one."); } };
        Disposed += (_, _) => _timer.Dispose();
        // Don't leave a code on screen behind another page.
        VisibleChanged += (_, _) => { if (!Visible && _offer is not null) ShowOffer(null); };
        ShowOffer(null);
        ShowPhones(new List<PhoneSummary>());
    }

    public void ShowStatus(StatusInfo status)
    {
        if (_phones is not null && status.Phones.FirstOrDefault(p => _phones.All(old => old.Id != p.Id)) is { } added && _offer is not null)
        {
            ShowOffer(null);
            _say(true, $"{added.Name} is connected.");
        }
        ShowPhones(status.Phones);
        ShowSharing(status.SharedWith);
    }

    private void ShowSharing(List<string> with)
    {
        _sharedWith = with;
        var shown = _phones is { Count: > 0 } && _offer is null; // The code needs the room.
        _shareText.Text = with.Count == 0
            ? "Does your child use more than one PC? Connect your phone to each of them, then open Settings in the phone app to give them all the same rules."
            : $"This PC has the same rules as {Names(with)}. Changes made here wait for a parent’s yes on the phone.";
        _stopSharing.Visible = with.Count > 0;
        _shareCard.Visible = shown;
        _layout.RowStyles[3].Height = shown ? LogicalToDeviceUnits(118) : 0;
        _fit?.Invoke();
    }

    /// <summary>Makes a card taller when its words need more lines than usual, as they can in a narrow window or another language.</summary>
    private void Fit(int row, FlowLayoutPanel words, Card card, int usual)
    {
        var needed = words.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.GetPreferredSize(c.MaximumSize).Height + c.Margin.Vertical);
        var height = Math.Max(LogicalToDeviceUnits(usual), needed + words.Margin.Vertical + card.Padding.Vertical + card.Margin.Vertical + Px(2));
        if (_layout.RowStyles.Count > row && Math.Abs(_layout.RowStyles[row].Height - height) > 0.5f) _layout.RowStyles[row].Height = height;
    }

    private static string Names(List<string> names) => names.Count switch
    {
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        3 => $"{names[0]}, {names[1]} and {names[2]}",
        _ => $"{names[0]}, {names[1]} and {names.Count - 2} others",
    };

    private async Task StopSharingAsync()
    {
        if (MessageBox.Show(this, $"Stop sharing rules with {Names(_sharedWith)}? This PC keeps the rules it has now, and you change them here or on the phone.", "FocusCollie",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var response = await _ask(new IpcRequest { Command = IpcCommands.StopSharing });
        if (IsDisposed) return;
        _say(response.Ok, response.Ok ? "This PC has rules of its own now." : response.Error);
        if (response.Status is not null) ShowStatus(response.Status);
    }

    private async Task ConnectAsync()
    {
        _connect.Enabled = false;
        var text = _connect.Text;
        _connect.Text = "One moment…";
        var response = await _ask(new IpcRequest { Command = IpcCommands.PairPhone });
        if (IsDisposed) return;
        _connect.Text = text;
        _connect.Enabled = true;
        if (response.PhoneOffer is { } offer) ShowOffer(offer); else _say(false, response.Error);
    }

    internal void ShowOffer(PhoneOffer? offer)
    {
        _offer = offer;
        _timer.Enabled = offer is not null;
        _qr.Show(offer?.Link);
        _qr.Visible = _hide.Visible = _expires.Visible = offer is not null;
        _layout.RowStyles[1].Height = LogicalToDeviceUnits(offer is null ? 160 : 290);
        ShowSharing(_sharedWith);
        if (offer is null)
        {
            _heading.Text = "Connect a phone";
            _steps.Text = "Allow extra time, answer requests and sort apps from your iPhone or Android phone. Nothing is sent to the website until you connect one.";
            _connect.Text = "Connect a phone";
            return;
        }
        _heading.Text = "Scan this with the phone";
        _steps.Text = "1.  Open the phone's camera and point it at the code.\n2.  Tap the focusguard.uk link.\n3.  Follow the steps on the phone. On iPhone, you add FocusCollie to the Home Screen, then scan the code again from there.";
        _expires.Text = $"The code works once, until {offer.Expires.LocalDateTime:HH:mm}. Whoever scans it can control this PC.";
        _connect.Text = "New code";
        _fit?.Invoke();
    }

    private void ShowPhones(List<PhoneSummary> phones)
    {
        if (_phones is not null && _phones.SequenceEqual(phones)) return;
        _phones = phones;
        _rows.SuspendLayout();
        while (_rows.Controls.Count > 0) _rows.Controls[0].Dispose();
        if (phones.Count == 0) _rows.Controls.Add(Theme.Label("No phones yet.", Theme.Body, Theme.TextSecondary));
        foreach (var phone in phones) _rows.Controls.Add(Row(phone));
        _rows.ResumeLayout();
    }

    private Control Row(PhoneSummary phone)
    {
        var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Height = LogicalToDeviceUnits(52), BackColor = Theme.CardBg, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var badge = new GlyphBadge(34) { Anchor = AnchorStyles.Left, Margin = PxPad(0, 0, 10, 0) };
        badge.Set(Theme.Glyph.Phone, Theme.Accent, Theme.AccentLight);
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Anchor = AnchorStyles.Left, BackColor = Theme.CardBg };
        var name = Theme.Label(phone.Name, Theme.BodyBold);
        name.UseMnemonic = false;
        text.Controls.Add(name);
        text.Controls.Add(Theme.Label($"Connected {phone.PairedAt.LocalDateTime:d MMMM}. Alerts are {(phone.Alerts ? "on" : "off")}.", Theme.Hint, Theme.TextSecondary));
        var remove = new FlatButton("Remove", FlatButton.Kind.Danger) { Anchor = AnchorStyles.Right, AccessibleName = $"Remove {phone.Name}" };
        remove.Click += async (_, _) => await RemoveAsync(phone);
        row.Controls.Add(badge, 0, 0);
        row.Controls.Add(text, 1, 0);
        row.Controls.Add(remove, 2, 0);
        return row;
    }

    private async Task RemoveAsync(PhoneSummary phone)
    {
        if (MessageBox.Show(this, $"Remove {phone.Name}? It won't be able to control this PC until it's connected again.", "FocusCollie",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var response = await _ask(new IpcRequest { Command = IpcCommands.RemovePhone, PhoneId = phone.Id });
        if (IsDisposed) return;
        _say(response.Ok, response.Ok ? $"{phone.Name} is removed." : response.Error);
        if (response.Status is not null) ShowStatus(response.Status);
    }

    /// <summary>A QR code with the white border scanners need, drawn on whole pixels so it stays sharp.</summary>
    internal sealed class QrBox : DrawnControl
    {
        private const int Border = 4;
        private List<System.Collections.BitArray>? _modules;

        public QrBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Width = Px(270);
            BackColor = Color.White;
            AccessibleName = "Code to scan with the phone";
        }

        public void Show(string? text)
        {
            if (text is null) _modules = null;
            else
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
                _modules = data.ModuleMatrix.ToList(); // Already has a 4-module border.
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            if (_modules is null) return;
            var count = _modules.Count;
            var size = Math.Max(1, Math.Min(Width - Px(8), Height) / (count - Border)); // Its own white space overlaps the card's a little.
            var left = (Width - Px(8) - size * count) / 2;
            var top = (Height - size * count) / 2;
            for (var y = 0; y < count; y++)
                for (var x = 0; x < count; x++)
                    if (_modules[y][x]) e.Graphics.FillRectangle(Brushes.Black, left + x * size, top + y * size, size, size);
        }
    }
}
