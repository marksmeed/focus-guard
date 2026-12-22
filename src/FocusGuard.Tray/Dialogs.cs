using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// A small dialog in the FocusGuard style, like Setup: a teal title bar instead of the Windows one, a glyph badge and title,
/// body text and boxes all lined up on one left edge, and a button row on a light strip.
/// </summary>
internal abstract class StyledDialog : ChromeForm
{
    protected const int DialogWidth = 340;
    private const int Side = 24;

    protected readonly FlowLayoutPanel Body = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BackColor = Color.White, Padding = Padding.Empty, Margin = Padding.Empty,
    };
    protected readonly FlowLayoutPanel Buttons = new()
    {
        FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 58, BackColor = Theme.WindowBg,
        Padding = new Padding(Side - 8, 12, Side - 8, 12),
    };

    protected StyledDialog(string windowTitle, string title, string glyph, Color tint, Color circle, int width = DialogWidth)
    {
        Text = windowTitle;
        ShowInTaskbar = false;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = SystemIcons.Shield;

        var badge = new GlyphBadge(40) { Margin = new Padding(0, 0, 12, 0) };
        badge.Set(glyph, tint, circle);
        var heading = Theme.Label(title, Theme.DialogTitle);
        heading.MaximumSize = new Size(width - 2 * Side - 52, 0);
        heading.Anchor = AnchorStyles.Left;
        heading.Margin = Padding.Empty;
        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = new Padding(0, 0, 0, 14) };
        head.Controls.Add(badge);
        head.Controls.Add(heading);

        var outer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Color.White,
            Padding = new Padding(Side, 18, Side, 10),
        };
        outer.Controls.Add(head);
        outer.Controls.Add(Body);
        // Everything in the body starts on the same left edge as the badge.
        Body.ControlAdded += (_, e) => e.Control!.Margin = new Padding(0, e.Control.Margin.Top, 0, e.Control.Margin.Bottom);

        var titleBar = new TitleBar(this, windowTitle, Theme.Accent);
        Controls.Add(outer);
        Controls.Add(Buttons);
        Controls.Add(titleBar);
        DragFrom(outer, head, heading);
        ClientSize = new Size(width, 240);
        Load += (_, _) =>
        {
            outer.PerformLayout();
            ClientSize = new Size(width, titleBar.Height + outer.PreferredSize.Height + Buttons.Height + 2);
        };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
    }

    protected FlatButton AddButton(string text, FlatButton.Kind kind, DialogResult result = DialogResult.None)
    {
        var b = new FlatButton(text, kind) { DialogResult = result, Margin = new Padding(8, 0, 0, 0) };
        Buttons.Controls.Add(b);
        return b;
    }
}

/// <summary>A PIN box with a "show" eye button.</summary>
internal sealed class PinBox : Panel
{
    public readonly TextBox Box = new()
    {
        UseSystemPasswordChar = true, MaxLength = 12, Font = new Font(Theme.Body.FontFamily, 13f), BorderStyle = BorderStyle.None,
        Width = 240, Location = new Point(10, 9),
    };

    public PinBox()
    {
        Size = new Size(292, 40);
        BackColor = Color.White;
        Margin = new Padding(0, 4, 0, 8);
        var show = new Label
        {
            Text = "\uE7B3", Font = Theme.Icon(12f), ForeColor = Theme.TextSecondary, AutoSize = false, Size = new Size(32, 36),
            Location = new Point(258, 2), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand,
        };
        new ToolTip().SetToolTip(show, "Show or hide the PIN");
        show.Click += (_, _) => { Box.UseSystemPasswordChar = !Box.UseSystemPasswordChar; Box.Focus(); };
        Box.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; };
        Controls.Add(Box);
        Controls.Add(show);
        Paint += (_, e) =>
        {
            e.Graphics.Clear(Parent?.BackColor ?? Color.White);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 6);
            using var fill = new SolidBrush(Color.White);
            using var pen = new Pen(Box.Focused ? Theme.Accent : Theme.Border, Box.Focused ? 2 : 1);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
    }

    public override string Text { get => Box.Text; set => Box.Text = value; }
}

/// <summary>Asks for the parent PIN, e.g. before the Parent panel opens.</summary>
internal sealed class PinPromptDialog : StyledDialog
{
    private readonly PinBox _pin = new();

    public string Pin => _pin.Text;

    public PinPromptDialog(string? error = null, string title = "Parent PIN", string? about = null)
        : base("FocusGuard", title, Theme.Glyph.Lock, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        if (about is not null)
        {
            var what = Theme.Label(about.Replace("&", "&&"), Theme.Body);
            what.MaximumSize = new Size(DialogWidth - 48, 0);
            Body.Controls.Add(what);
        }
        Body.Controls.Add(Theme.Label("Type the parent PIN to carry on.", Theme.Body, Theme.TextSecondary));
        Body.Controls.Add(_pin);
        if (!string.IsNullOrEmpty(error))
        {
            var e = Theme.Label(error, Theme.Body, Theme.Stop);
            e.MaximumSize = new Size(DialogWidth - 48, 0);
            Body.Controls.Add(e);
        }
        var forgot = new LinkLabel { Text = "Forgot PIN?", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Color.White };
        forgot.LinkClicked += (_, _) =>
        {
            using var reset = new ForgotPinDialog();
            if (reset.ShowDialog(this) != DialogResult.OK) return;
            _pin.Text = reset.NewPin; // carry on as if the new PIN had been typed
            DialogResult = DialogResult.OK;
        };
        Body.Controls.Add(forgot);
        var ok = AddButton("Unlock", FlatButton.Kind.Primary, DialogResult.OK);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => _pin.Box.Focus();
    }
}

/// <summary>Asks for a new parent PIN twice, showing live whether they match.</summary>
internal sealed class NewPinDialog : StyledDialog
{
    private readonly PinBox _first = new();
    private readonly PinBox _second = new();
    private readonly Label _match = Theme.Label(" ", Theme.Hint, Theme.TextSecondary);

    public string NewPin => _first.Text;

    public NewPinDialog()
        : base("FocusGuard", "Choose a parent PIN", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Body.Controls.Add(Theme.Label("New PIN (4 to 12 digits)", Theme.BodyBold));
        Body.Controls.Add(_first);
        Body.Controls.Add(Theme.Label("Type it again", Theme.BodyBold));
        Body.Controls.Add(_second);
        Body.Controls.Add(_match);

        var ok = AddButton("Save PIN", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Enabled = false;

        const string longer = "6 digits or more are harder to guess.";
        void Check()
        {
            var valid = _first.Text.Length >= 4;
            var same = valid && _first.Text == _second.Text;
            ok.Enabled = same;
            if (_second.Text.Length == 0) { _match.Text = !valid ? "At least 4 digits." : _first.Text.Length < 6 ? longer : " "; _match.ForeColor = Theme.TextSecondary; }
            else if (same) { _match.Text = _first.Text.Length < 6 ? "\u2713 PINs match. " + longer : "\u2713 PINs match"; _match.ForeColor = Theme.Ok; }
            else { _match.Text = "The PINs don't match yet."; _match.ForeColor = Theme.Stop; }
        }
        _first.Box.TextChanged += (_, _) => Check();
        _second.Box.TextChanged += (_, _) => Check();
        Check();

        ok.Click += (_, _) =>
        {
            try { PinHasher.ValidatePin(_first.Text); }
            catch (ArgumentException ex) { _match.Text = ex.Message; _match.ForeColor = Theme.Stop; return; }
            DialogResult = DialogResult.OK;
        };
        Shown += (_, _) => _first.Box.Focus();
    }
}

/// <summary>
/// Forgot PIN: emails a one-time code to the parent email, then sets a new PIN with it. The code goes to the parent,
/// so a child pressing this gets nothing.
/// </summary>
internal sealed class ForgotPinDialog : StyledDialog
{
    private readonly Label _status = Theme.Label("Sending a code to the parent email…", Theme.Body, Theme.TextSecondary);
    private readonly TextBox _code = new() { Width = 140, Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = 6 };
    private readonly PinBox _first = new();
    private readonly PinBox _second = new();
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);
    private readonly FlatButton _save;

    public string NewPin => _first.Text;

    public ForgotPinDialog()
        : base("FocusGuard", "Reset the PIN", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        _status.MaximumSize = new Size(DialogWidth - 48, 0);
        _status.Margin = new Padding(0, 0, 0, 10);
        Body.Controls.Add(_status);
        Body.Controls.Add(Theme.Label("Code from the email", Theme.BodyBold));
        _code.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; };
        _code.Margin = new Padding(0, 4, 0, 10);
        Body.Controls.Add(new FieldFrame(_code, 160, 40));
        Body.Controls.Add(Theme.Label("New PIN (4 to 12 digits)", Theme.BodyBold));
        Body.Controls.Add(_first);
        Body.Controls.Add(Theme.Label("Type it again", Theme.BodyBold));
        Body.Controls.Add(_second);
        var again = new LinkLabel { Text = "Send a new code", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, BackColor = Color.White };
        again.LinkClicked += async (_, _) => await SendCodeAsync();
        Body.Controls.Add(again);
        Body.Controls.Add(_error);

        _save = AddButton("Save new PIN", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = _save;
        CancelButton = cancel;
        _save.Click += async (_, _) => await SaveAsync();
        Shown += async (_, _) => { _code.Focus(); await SendCodeAsync(); };
    }

    private async Task SendCodeAsync()
    {
        _status.Text = "Sending a code to the parent email…";
        _status.ForeColor = Theme.TextSecondary;
        var reply = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.RequestPinReset });
        if (reply.Ok)
        {
            _status.Text = $"We've emailed a 6-digit code to {reply.Status?.ParentEmailMasked ?? "the parent email"}. It works for 15 minutes.";
            _status.ForeColor = Theme.Ok;
        }
        else
        {
            _status.Text = reply.Error ?? "The code couldn't be sent.";
            _status.ForeColor = Theme.Stop;
        }
    }

    private async Task SaveAsync()
    {
        if (_first.Text != _second.Text) { _error.Text = "The two PINs don't match."; return; }
        try { PinHasher.ValidatePin(_first.Text); }
        catch (ArgumentException ex) { _error.Text = ex.Message; return; }
        _save.SetBusy("Saving…");
        var reply = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.ResetPin, Code = _code.Text.Trim(), NewPin = _first.Text });
        _save.SetBusy(null);
        if (!reply.Ok) { _error.Text = reply.Error ?? "That didn't work."; return; }
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Asks for the parent email used for PIN-reset codes.</summary>
internal sealed class EmailDialog : StyledDialog
{
    private readonly TextBox _email = new() { Width = 292, Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 254 };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public string Email => _email.Text.Trim();

    public EmailDialog()
        : base("FocusGuard", "Parent email", "\uE715", Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label("If you forget the PIN, FocusGuard emails a one-time code here. It's kept only on this PC. Leave it empty to remove it.", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = new Size(DialogWidth - 48, 0);
        hint.Margin = new Padding(0, 0, 0, 10);
        Body.Controls.Add(hint);
        Body.Controls.Add(new FieldFrame(_email, 292, 40) { Margin = new Padding(0, 4, 0, 8) });
        Body.Controls.Add(_error);
        var ok = AddButton("Save", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (Email.Length > 0 && !ParentEmail.LooksValid(Email)) { _error.Text = "That email address doesn't look right."; return; }
            DialogResult = DialogResult.OK;
        };
        Shown += (_, _) => _email.Focus();
    }
}

/// <summary>
/// Shows the whole report of closed programs, so the parent can read it, then sends it. Nothing goes before Send is pressed.
/// </summary>
internal sealed class ReportDialog : StyledDialog
{
    private const int ReportWidth = 560;
    private const int Inner = ReportWidth - 48;
    private readonly TextBox _note = new() { Font = Theme.Body, MaxLength = AppReport.MaxNote, PlaceholderText = "For example: the sound stopped working" };
    private readonly TextBox _email = new() { Font = Theme.Body, MaxLength = 200, PlaceholderText = "Only if you would like a reply" };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);
    private readonly string _pin;

    /// <param name="about">For "Not right?": the program it is about, instead of the report of closed programs.</param>
    public ReportDialog(string report, string pin, string? about = null)
        : base("FocusGuard", about is null ? "Send a report" : "Not right?", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, ReportWidth)
    {
        _pin = pin;
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label(about is not null ? $"Say what’s wrong with what FocusGuard says about {about}, so it can be put right. This is everything that will be sent:" : "If FocusGuard closed something this PC needs, send this list so it can be fixed. It can include games you haven't sorted yet. It leaves out websites, Windows account names, and apps you've blocked or given times. This is everything that will be sent:", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = new Size(Inner, 0);
        hint.Margin = new Padding(0, 0, 0, 8);
        Body.Controls.Add(hint);
        Body.Controls.Add(new TextBox
        {
            Text = report.ReplaceLineEndings("\r\n"), Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, BackColor = Theme.WindowBg,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, Size = new Size(Inner, 210), Margin = new Padding(0, 0, 0, 10), TabStop = false,
        });
        Body.Controls.Add(Theme.Label(about is null ? "What went wrong? (optional)" : "What should it say? (optional)", Theme.BodyBold));
        if (about is not null) _note.PlaceholderText = "For example: this is a game";
        _note.Margin = new Padding(0, 4, 0, 8);
        Body.Controls.Add(new FieldFrame(_note, Inner));
        Body.Controls.Add(Theme.Label("Your email (optional)", Theme.BodyBold));
        _email.Margin = new Padding(0, 4, 0, 4);
        Body.Controls.Add(new FieldFrame(_email, Inner));
        _error.MaximumSize = new Size(Inner, 0);
        Body.Controls.Add(_error);
        var send = AddButton(about is null ? "Send report" : "Send", FlatButton.Kind.Primary);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = send;
        send.Click += async (_, _) =>
        {
            send.SetBusy("Sending…");
            _error.Text = " ";
            var reply = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SendReport, Pin = _pin, Note = _note.Text, Email = _email.Text });
            if (IsDisposed) return;
            if (reply.Ok) { DialogResult = DialogResult.OK; return; }
            send.SetBusy(null);
            _error.Text = reply.Error ?? "The report couldn't be sent.";
        };
        Shown += (_, _) => _note.Focus();
    }
}

/// <summary>A small notice that slides in above the taskbar and fades after a few seconds, used instead of message boxes.</summary>
internal sealed class Toast : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW, which marks the edge now there is no outline
            return cp;
        }
    }

    private Toast(string title, string text, string glyph, Color tint, Color circle)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Size = new Size(360, 84);
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var strip = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = tint };
        var badge = new GlyphBadge(36) { Location = new Point(16, 23) };
        badge.Set(glyph, tint, circle);
        var t = Theme.Label(title, Theme.BodyBold);
        t.Location = new Point(64, 16);
        t.MaximumSize = new Size(280, 0);
        var d = Theme.Label(text, Theme.Hint, Theme.TextSecondary);
        d.Location = new Point(64, 40);
        d.MaximumSize = new Size(280, 0);
        inner.Controls.AddRange(new Control[] { badge, t, d, strip });
        Controls.Add(inner);
        foreach (Control c in new Control[] { inner, badge, t, d }) c.Click += (_, _) => Close();
        _timer.Tick += (_, _) => Close();
        FormClosed += (_, _) => _timer.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    public static void Pop(string title, string text, bool ok = true)
    {
        var toast = new Toast(title, text, ok ? Theme.Glyph.Check : Theme.Glyph.Info, ok ? Theme.Ok : Theme.Accent, ok ? Theme.OkBg : Theme.AccentLight);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        toast.Location = new Point(area.Right - toast.Width - 16, area.Bottom - toast.Height - 16);
        toast.Show();
        toast._timer.Start();
    }
}

/// <summary>Asks for a daily limit in hours and minutes, for a time not on the Schedule page's buttons.</summary>
internal sealed class LimitDialog : StyledDialog
{
    private readonly TextBox _hours = new() { Width = 60, Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 2, TextAlign = HorizontalAlignment.Center };
    private readonly TextBox _minutes = new() { Width = 60, Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 2, TextAlign = HorizontalAlignment.Center };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public int Minutes { get; private set; }

    public LimitDialog(string groupName, int? current)
        : base("FocusGuard", "Daily limit", "\uE916", Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label($"The most time the apps in {groupName} can be used each day.", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = new Size(DialogWidth - 48, 0);
        hint.Margin = new Padding(0, 0, 0, 10);
        Body.Controls.Add(hint);
        if (current is > 0) { _hours.Text = (current.Value / 60).ToString(); _minutes.Text = (current.Value % 60).ToString(); }
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = new Padding(0, 4, 0, 8) };
        Label Unit(string text) => new() { Text = text, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(6, 10, 16, 0) };
        row.Controls.Add(new FieldFrame(_hours, 60, 40) { Margin = Padding.Empty });
        row.Controls.Add(Unit("hours"));
        row.Controls.Add(new FieldFrame(_minutes, 60, 40) { Margin = Padding.Empty });
        row.Controls.Add(Unit("minutes"));
        Body.Controls.Add(row);
        Body.Controls.Add(_error);
        var ok = AddButton("OK", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            var total = Parse(_hours.Text, _minutes.Text);
            if (total is null) { _error.Text = "Type whole numbers, such as 0 hours 45 minutes."; return; }
            if (total < 1 || total > 24 * 60) { _error.Text = "Choose between 1 minute and 24 hours."; return; }
            Minutes = total.Value;
            DialogResult = DialogResult.OK;
        };
        Shown += (_, _) => { _hours.Focus(); _hours.SelectAll(); };
    }

    /// <summary>Hours and minutes as typed (either may be empty) to total minutes, or null if they aren't whole numbers.</summary>
    internal static int? Parse(string hours, string minutes)
    {
        int Part(string s) => string.IsNullOrWhiteSpace(s) ? 0 : int.TryParse(s.Trim(), out var n) && n >= 0 ? n : -1;
        var h = Part(hours);
        var m = Part(minutes);
        if (h < 0 || m < 0 || m > 59) return null;
        return h * 60 + m;
    }
}
