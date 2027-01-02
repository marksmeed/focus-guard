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
    protected readonly ButtonRow Buttons = new(Side - 8);

    /// <summary>Makes the window as tall as what's in it. Call it after showing or hiding something.</summary>
    protected readonly Action Fit;

    /// <param name="width">At 100% display scaling, like every size here.</param>
    protected StyledDialog(string windowTitle, string title, string glyph, Color tint, Color circle, int width = DialogWidth)
    {
        Text = windowTitle;
        ShowInTaskbar = false;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Theme.AppIcon;

        var badge = new GlyphBadge(40) { Margin = PxPad(0, 0, 12, 0) };
        badge.Set(glyph, tint, circle);
        var heading = Theme.Label(title, Theme.DialogTitle);
        heading.MaximumSize = PxSize(width - 2 * Side - 52, 0);
        heading.Anchor = AnchorStyles.Left;
        heading.Margin = Padding.Empty;
        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = PxPad(0, 0, 0, 14) };
        head.Controls.Add(badge);
        head.Controls.Add(heading);

        var outer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Color.White,
            Padding = PxPad(Side, 18, Side, 10),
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
        ClientSize = PxSize(width, 240);
        Fit = () =>
        {
            outer.PerformLayout();
            Buttons.FitTo(Px(width));
            // Twice, as words can wrap another way in the height they get.
            for (var i = 0; i < 2; i++)
            {
                ClientSize = new Size(Px(width), titleBar.Height + Math.Max(outer.PreferredSize.Height, Body.Bottom + Body.Margin.Bottom + outer.Padding.Bottom) + Buttons.Height + Px(2));
                outer.PerformLayout();
            }
        };
        Load += (_, _) => Fit();
        // It is placed before it has its real height, so a tall one could end below the taskbar on a small screen.
        Shown += (_, _) =>
        {
            var screen = Screen.FromControl(this).WorkingArea;
            if (Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
        };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
    }

    protected FlatButton AddButton(string text, FlatButton.Kind kind, DialogResult result = DialogResult.None)
    {
        var b = new FlatButton(text, kind) { DialogResult = result };
        Buttons.Add(b);
        return b;
    }
}

/// <summary>Asks before this PC starts to get beta versions.</summary>
internal sealed class BetaDialog : StyledDialog
{
    public BetaDialog() : base("FocusCollie", "Get beta versions on this PC?", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, 400)
    {
        StartPosition = FormStartPosition.CenterParent;
        Body.Controls.Add(UninstallDialog.Line("FocusCollie will install them by itself, like any other update. If one goes wrong, you may have to wait for the next version to put it right.", Theme.Body, Theme.Text, 352));
        AcceptButton = AddButton("Get beta versions", FlatButton.Kind.Primary, DialogResult.OK);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
    }
}

/// <summary>A box for a PIN or the memorable word. What is typed is always hidden, because a child may be watching.</summary>
internal sealed class PinBox : Panel
{
    public readonly TextBox Box = new()
    {
        UseSystemPasswordChar = true, MaxLength = 12, Font = new Font(Theme.Body.FontFamily, 13f), BorderStyle = BorderStyle.None,
        Width = Px(272), Location = PxPoint(10, 9),
    };

    /// <param name="text">For a word instead of a PIN: any characters, and longer.</param>
    public PinBox(bool text = false)
    {
        if (text) Box.MaxLength = MemorableWord.MaxLength;
        Size = PxSize(292, 40);
        BackColor = Color.White;
        Margin = PxPad(0, 4, 0, 8);
        if (!text) Box.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; };
        Controls.Add(Box);
        Click += (_, _) => Box.Focus();
        Paint += (_, e) =>
        {
            e.Graphics.Clear(Parent?.BackColor ?? Color.White);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), Px(6));
            using var fill = new SolidBrush(Color.White);
            using var pen = new Pen(Box.Focused ? Theme.Accent : Theme.Border, Box.Focused ? 2 : 1);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
    }

    public override string Text { get => Box.Text; set => Box.Text = value; }

    /// <summary>Says so when typing would go to another window or box instead of this one.</summary>
    public PinBox SayWhenNotReady()
    {
        Box.PlaceholderText = "Click here to type";
        return this;
    }
}

/// <summary>Asks for the parent PIN, e.g. before the Parent panel opens.</summary>
internal sealed class PinPromptDialog : StyledDialog
{
    private readonly PinBox _pin = new PinBox().SayWhenNotReady();

    public string Pin => _pin.Text;

    /// <summary>A parent has stopped this PC taking the PIN, from their phone, so there is no box for it. Kept up to date by the tray.</summary>
    public static bool PinOff { get; set; }

    /// <param name="about">What the PIN allows, so a parent knows before typing it.</param>
    /// <remarks>With no <paramref name="about"/>, one line asks for the PIN to change the rules (the Parent panel).</remarks>
    public PinPromptDialog(string? about, string? error = null)
        : base("FocusCollie", "Parent PIN", Theme.Glyph.Lock, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        var off = PinOff;
        if (off)
        {
            var why = Theme.Label("The parent PIN is turned off on this PC. Use the FocusCollie app on your phone, or turn the PIN back on there.", Theme.Body);
            why.MaximumSize = PxSize(DialogWidth - 48, 0);
            why.Margin = PxPad(0, 0, 0, 10);
            Body.Controls.Add(why);
        }
        else if (about is null)
            Body.Controls.Add(Theme.Label("Type your parent PIN to change the rules.", Theme.Body));
        else
        {
            var what = Theme.Label(about.Replace("&", "&&"), Theme.Body);
            what.MaximumSize = PxSize(DialogWidth - 48, 0);
            Body.Controls.Add(what);
            Body.Controls.Add(Theme.Label("Type the parent PIN to carry on.", Theme.Body, Theme.TextSecondary));
        }
        if (!off) Body.Controls.Add(_pin);
        if (!off && !string.IsNullOrEmpty(error))
        {
            var e = Theme.Label(error, Theme.Body, Theme.Stop);
            e.MaximumSize = PxSize(DialogWidth - 48, 0);
            Body.Controls.Add(e);
        }
        var forgot = new LinkLabel { Text = off ? "I can't use my phone" : "Forgot PIN?", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Color.White };
        forgot.LinkClicked += (_, _) =>
        {
            using var reset = new ForgotPinDialog();
            if (reset.ShowDialog(this) != DialogResult.OK) return;
            _pin.Text = reset.NewPin; // carry on as if the new PIN had been typed
            DialogResult = DialogResult.OK;
        };
        Body.Controls.Add(forgot);
        if (off)
        {
            AcceptButton = CancelButton = AddButton("Close", FlatButton.Kind.Primary, DialogResult.Cancel);
            return;
        }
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
        : base("FocusCollie", "Choose a parent PIN", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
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
/// Forgot PIN: emails a one-time code to the parent email, then sets a new PIN with it. Someone at the PC may be able to read
/// that email, so with a phone connected a parent also allows it there, or types a code from their authenticator app. One who
/// can do neither waits 24 hours.
/// </summary>
internal sealed class ForgotPinDialog : StyledDialog
{
    private readonly Label _status = Theme.Label("Sending a code to the parent email…", Theme.Body, Theme.TextSecondary);
    private readonly TextBox _code = new() { Width = Px(140), Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = 6 };
    private readonly Label _authLabel = Theme.Label("Code from your authenticator app", Theme.BodyBold);
    private readonly Label _authHint = Theme.Label("Or leave this empty and allow it on your phone.", Theme.Hint, Theme.TextSecondary);
    private readonly TextBox _auth = new() { Width = Px(140), Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = 7 };
    private readonly FieldFrame _authFrame;
    private readonly PinBox _first = new();
    private readonly PinBox _second = new();
    private readonly Label _wordLabel = Theme.Label("Memorable word", Theme.BodyBold);
    private readonly PinBox _word = new PinBox(text: true).SayWhenNotReady();
    private readonly Label _codeLabel = Theme.Label("Code from the email", Theme.BodyBold);
    private readonly FieldFrame _codeFrame;
    private readonly LinkLabel _again = Link("Send a new code");
    private readonly LinkLabel _useWord = Link("Use my memorable word");
    private readonly LinkLabel _cannot = Link("I can't use my phone");
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);
    private readonly FlatButton _save;
    /// <summary>The new PIN waiting to be allowed on a phone, or null.</summary>
    private string? _asking;

    public string NewPin => _first.Text;

    public ForgotPinDialog()
        : base("FocusCollie", "Reset the PIN", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        _status.MaximumSize = _error.MaximumSize = _authHint.MaximumSize = PxSize(DialogWidth - 48, 0);
        _status.Margin = PxPad(0, 0, 0, 10);
        Body.Controls.Add(_status);
        Body.Controls.Add(_wordLabel);
        Body.Controls.Add(_word);
        Body.Controls.Add(_codeLabel);
        _code.KeyPress += DigitsOnly;
        _code.Margin = PxPad(0, 4, 0, 10);
        _codeFrame = new FieldFrame(_code, 160, 40);
        Body.Controls.Add(_codeFrame);
        Body.Controls.Add(_authLabel);
        Body.Controls.Add(_authHint);
        _auth.KeyPress += DigitsOnly;
        _authFrame = new FieldFrame(_auth, 160, 40);
        Body.Controls.Add(_authFrame);
        Body.Controls.Add(Theme.Label("New PIN (4 to 12 digits)", Theme.BodyBold));
        Body.Controls.Add(_first);
        Body.Controls.Add(Theme.Label("Type it again", Theme.BodyBold));
        Body.Controls.Add(_second);
        _again.LinkClicked += async (_, _) => await SendCodeAsync();
        Body.Controls.Add(_again);
        _cannot.LinkClicked += async (_, _) => await StartAsync(withoutPhone: true);
        Body.Controls.Add(_cannot);
        _useWord.LinkClicked += (_, _) => ShowWord();
        Body.Controls.Add(_useWord);
        Body.Controls.Add(_error);

        _save = AddButton("Save new PIN", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = _save;
        CancelButton = cancel;
        _save.Click += async (_, _) => await SaveAsync();
        ShowOnly(_status);
        Shown += async (_, _) => await StartAsync(withoutPhone: false);

        static void DigitsOnly(object? sender, KeyPressEventArgs e) { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; }
    }

    private static LinkLabel Link(string text) => new() { Text = text, AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Color.White };

    private void ShowOnly(params Control[] shown)
    {
        _byWord = false;
        foreach (Control c in Body.Controls) c.Visible = shown.Contains(c);
        _useWord.Visible = _wordSet;
        _save.Visible = false;
        Fit();
    }

    /// <summary>The boxes for the code and the new PIN.</summary>
    private void ShowEntry(StatusInfo? status)
    {
        var second = status is { PinResetWaits: true, PinResetReady: false };
        var auth = second && status!.AuthenticatorOn;
        var phone = status?.Phones.Count > 0;
        _byWord = false;
        foreach (Control c in Body.Controls) c.Visible = true;
        _wordLabel.Visible = _word.Visible = false;
        _useWord.Visible = _wordSet;
        _authLabel.Visible = _authFrame.Visible = auth;
        _authHint.Visible = auth && phone;
        _cannot.Visible = second;
        _cannot.Text = auth && phone ? "I can't use my phone or the app" : auth ? "I can't use my authenticator app" : "I can't use my phone";
        _again.Text = "Send a new code";
        _save.Visible = true;
        Fit();
        _code.Focus();
    }

    private bool _wordSet;
    private bool _byWord;

    /// <summary>The memorable word and the new PIN: nothing is emailed.</summary>
    internal void ShowWord()
    {
        _asking = null;
        _byWord = true;
        _error.Text = " ";
        _status.Text = "Type the memorable word you chose in Settings. Capitals don't matter. After three wrong tries you have to wait.";
        _status.ForeColor = Theme.TextSecondary;
        foreach (Control c in Body.Controls) c.Visible = true;
        foreach (var c in new Control[] { _codeLabel, _codeFrame, _authLabel, _authHint, _authFrame, _again, _cannot, _useWord }) c.Visible = false;
        _save.Visible = true;
        Fit();
        _word.Box.Focus();
    }

    private async Task StartAsync(bool withoutPhone)
    {
        var status = (await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.Status })).Status;
        if (IsDisposed) return;
        _wordSet = status?.WordSet == true;
        // Without an email there is nothing to send, so the word is the only way.
        if (_wordSet && status!.ParentEmailMasked is null) ShowWord();
        else if (status?.PinResetWaits == true && (withoutPhone || status.PinResetReady || (status.Phones.Count == 0 && !status.AuthenticatorOn))) ShowWaiting(status);
        else { ShowEntry(status); await SendCodeAsync(); }
    }

    /// <summary>For a parent without their phone or authenticator app. The wait only starts when they press the link.</summary>
    internal void ShowWaiting(StatusInfo status)
    {
        _asking = null;
        _error.Text = " ";
        _status.ForeColor = Theme.TextSecondary;
        _withoutPhone = !status.PinResetReady;
        if (status.PinResetReady)
        {
            _status.Text = $"The wait is over. A code can be emailed to {status.ParentEmailMasked ?? "the parent email"} now, and it's all you need.";
            _again.Text = "Email me a code";
            ShowOnly(_status, _again, _error);
        }
        else if (status.PinResetAt is { } ready)
        {
            _status.Text = $"From {ready.ToLocalTime():dddd HH:mm}, a code from your email will be enough by itself. Open this again then.";
            ShowOnly(_status, _error);
        }
        else if (status.ParentEmailMasked is null)
        {
            _status.Text = "No parent email is set, so a code can't be sent.";
            ShowOnly(_status, _error);
        }
        else
        {
            _status.Text = "Without them you can still change the PIN with only the code from your email, but you have to wait 24 hours first. That's in case it's your child who can read your email. We'll tell you by email and on any connected phone, and you can stop it.";
            _again.Text = "Start the 24 hour wait";
            ShowOnly(_status, _again, _error);
        }
    }

    private bool _withoutPhone;

    private async Task SendCodeAsync()
    {
        _status.Text = _withoutPhone ? "Starting the wait…" : "Sending a code to the parent email…";
        _status.ForeColor = Theme.TextSecondary;
        var reply = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.RequestPinReset, WithoutPhone = _withoutPhone });
        if (IsDisposed || _byWord) return;
        if (reply is { Ok: true, CodeSent: true, Status: not null }) ShowSent(reply.Status);
        else if (reply is { Ok: true, Status: not null }) ShowWaiting(reply.Status);
        else
        {
            _status.Text = reply.Error ?? "The code couldn't be sent.";
            _status.ForeColor = Theme.Stop;
            Fit();
        }
    }

    internal void ShowSent(StatusInfo status)
    {
        _status.Text = $"We've emailed a 6-digit code to {status.ParentEmailMasked ?? "the parent email"}. It works for 15 minutes.";
        if (status is { PinResetWaits: true, PinResetReady: false, AuthenticatorOn: false }) _status.Text += " Afterwards you'll be asked to allow the new PIN on your phone.";
        _status.ForeColor = Theme.Ok;
        ShowEntry(status);
    }

    /// <summary>The code was right, and a parent has to allow the new PIN on a phone.</summary>
    internal void ShowAsking()
    {
        _status.Text = "Now open FocusCollie on your phone and press Allow it. You'll need your phone PIN.\n\nKeep this open. It carries on by itself once you've allowed it, within 15 minutes.";
        _status.ForeColor = Theme.TextSecondary;
        _error.Text = " ";
        _cannot.Text = "I can't use my phone";
        ShowOnly(_status, _cannot);
    }

    private async Task SaveAsync()
    {
        if (_first.Text != _second.Text) { Say("The two PINs don't match."); return; }
        try { PinHasher.ValidatePin(_first.Text); }
        catch (ArgumentException ex) { Say(ex.Message); return; }
        _save.SetBusy("Saving…");
        var reply = await PipeClient.SendAsync(_byWord
            ? new IpcRequest { Command = IpcCommands.ResetPinWithWord, Word = _word.Text, NewPin = _first.Text }
            : new IpcRequest { Command = IpcCommands.ResetPin, Code = _code.Text.Trim(), AuthCode = _auth.Text.Trim(), NewPin = _first.Text });
        if (IsDisposed) return;
        _save.SetBusy(null);
        if (!reply.Ok) { Say(reply.Error ?? "That didn't work."); return; }
        if (reply.PinAskId is not { } id) { DialogResult = DialogResult.OK; return; }
        _asking = id;
        ShowAsking();
        while (_asking == id)
        {
            await Task.Delay(2000);
            if (IsDisposed || !Visible || _asking != id) return;
            var answer = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.PinResetAnswer, Code = id });
            if (IsDisposed || !Visible || _asking != id) return;
            if (!answer.Ok || answer.PinAnswer is null or PinAnswer.Waiting) continue; // Or FocusGuard was too busy to say.
            if (answer.PinAnswer == PinAnswer.Allowed) { DialogResult = DialogResult.OK; return; }
            _asking = null;
            _status.Text = answer.PinAnswer == PinAnswer.Refused ? "This was turned down, so the PIN hasn't changed." : "Nobody allowed it in time, so the PIN hasn't changed. Close this and try again.";
            _status.ForeColor = Theme.Stop;
            ShowOnly(_status);
        }
    }

    private void Say(string error)
    {
        _error.Text = error;
        Fit();
    }
}

/// <summary>Asks for the memorable word twice. The service decides whether it is good enough.</summary>
internal sealed class WordDialog : StyledDialog
{
    private readonly PinBox _first = new(text: true);
    private readonly PinBox _second = new(text: true);
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public bool Removed { get; private set; }

    /// <param name="save">Saves it, or removes it when empty. Returns what is wrong with it, or null.</param>
    /// <param name="isSet">There is one already, so it can be removed.</param>
    public WordDialog(Func<string, Task<string?>> save, bool isSet = false)
        : base("FocusCollie", "Memorable word", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label("If you lose your phone and your email, this word sets a new PIN by itself. Choose something your child couldn't guess: not a pet, a place or a birthday. Three or four words that don't belong together are best.", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = _error.MaximumSize = PxSize(DialogWidth - 48, 0);
        hint.Margin = PxPad(0, 0, 0, 10);
        Body.Controls.Add(hint);
        Body.Controls.Add(Theme.Label($"Word or phrase ({MemorableWord.MinLength} characters or more)", Theme.BodyBold));
        Body.Controls.Add(_first);
        Body.Controls.Add(Theme.Label("Type it again", Theme.BodyBold));
        Body.Controls.Add(_second);
        Body.Controls.Add(_error);
        var ok = AddButton("Save", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        if (isSet)
        {
            var remove = new LinkLabel { Text = "Remove the memorable word", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Color.White };
            remove.LinkClicked += async (_, _) =>
            {
                remove.Enabled = false;
                var error = await save("");
                if (IsDisposed) return;
                remove.Enabled = true;
                Removed = error is null;
                if (Removed) { DialogResult = DialogResult.OK; return; }
                _error.Text = error;
                Fit();
            };
            Body.Controls.Add(remove);
        }
        ok.Click += async (_, _) =>
        {
            var error = string.IsNullOrWhiteSpace(_first.Text) ? "Type a word first." : _first.Text != _second.Text ? "The two don't match." : null;
            if (error is null)
            {
                ok.SetBusy("Saving…");
                error = await save(_first.Text);
                if (IsDisposed) return;
                ok.SetBusy(null);
            }
            if (error is null) { DialogResult = DialogResult.OK; return; }
            _error.Text = error;
            Fit();
        };
        Shown += (_, _) => _first.Box.Focus();
    }
}

/// <summary>Sets up an authenticator app such as Google Authenticator for Forgot PIN: scan the code, then type what the app shows.</summary>
internal sealed class AuthenticatorDialog : StyledDialog
{
    private readonly TextBox _code = new() { Width = Px(140), Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = 7 };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    /// <param name="save">Checks the code with the service. Returns what went wrong, or null.</param>
    public AuthenticatorDialog(string secret, string link, Func<string, Task<string?>> save)
        : base("FocusCollie", "Set up an authenticator app", Theme.Glyph.Key, Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        Add("1. In Google Authenticator or a similar app, add an account and scan this.", 0);
        var qr = new PhonesPage.QrBox { Width = Px(200), Height = Px(200), Margin = PxPad(0, 0, 0, 4), AccessibleName = "Code to scan with the authenticator app" };
        qr.Show(link);
        Body.Controls.Add(qr);
        var letters = Theme.Label("Can't scan it? Type this key instead: " + string.Join(" ", secret.Chunk(4).Select(c => new string(c))), Theme.Hint, Theme.TextSecondary);
        letters.MaximumSize = PxSize(DialogWidth - 48, 0);
        Body.Controls.Add(letters);
        Add("2. Type the 6-digit code the app shows.", 10);
        _code.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; };
        Body.Controls.Add(new FieldFrame(_code, 160, 40) { Margin = PxPad(0, 4, 0, 8) });
        Add("If your child knows your phone's passcode, they may be able to open that app. Turn on its own lock if it has one.", 0);
        _error.MaximumSize = PxSize(DialogWidth - 48, 0);
        Body.Controls.Add(_error);
        var ok = AddButton("Turn on", FlatButton.Kind.Primary);
        var cancel = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += async (_, _) =>
        {
            ok.SetBusy("Checking…");
            var error = await save(_code.Text.Trim());
            if (IsDisposed) return;
            ok.SetBusy(null);
            if (error is null) { DialogResult = DialogResult.OK; return; }
            _error.Text = error;
            Fit();
        };
        Shown += (_, _) => _code.Focus();

        void Add(string text, int above)
        {
            var label = Theme.Label(text, Theme.Body, Theme.TextSecondary);
            label.MaximumSize = PxSize(DialogWidth - 48, 0);
            label.Margin = PxPad(0, above, 0, 6);
            Body.Controls.Add(label);
        }
    }
}

/// <summary>Asks for the parent email used for PIN-reset codes.</summary>
internal sealed class EmailDialog : StyledDialog
{
    private readonly TextBox _email = new() { Width = Px(292), Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 254 };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public string Email => _email.Text.Trim();

    public EmailDialog()
        : base("FocusCollie", "Parent email", "\uE715", Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label("If you forget the PIN, FocusCollie emails a one-time code here. It's kept only on this PC. Leave it empty to remove it.", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = PxSize(DialogWidth - 48, 0);
        hint.Margin = PxPad(0, 0, 0, 10);
        Body.Controls.Add(hint);
        Body.Controls.Add(new FieldFrame(_email, 292, 40) { Margin = PxPad(0, 4, 0, 8) });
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
        : base("FocusCollie", about is null ? "Send a report" : "Not right?", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, ReportWidth)
    {
        _pin = pin;
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label(about is not null ? $"Say what’s wrong with what FocusCollie says about {about}, so it can be put right. This is everything that will be sent:" : "If FocusCollie closed something this PC needs, send this list so it can be fixed. It can include games you haven't sorted yet. It leaves out websites, Windows account names, and apps you've blocked or given times. This is everything that will be sent:", Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = PxSize(Inner, 0);
        hint.Margin = PxPad(0, 0, 0, 8);
        Body.Controls.Add(hint);
        Body.Controls.Add(new TextBox
        {
            Text = report.ReplaceLineEndings("\r\n"), Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, BackColor = Theme.WindowBg,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, Size = PxSize(Inner, 210), Margin = PxPad(0, 0, 0, 10), TabStop = false,
        });
        Body.Controls.Add(Theme.Label(about is null ? "What went wrong? (optional)" : "What should it say? (optional)", Theme.BodyBold));
        if (about is not null) _note.PlaceholderText = "For example: this is a game";
        _note.Margin = PxPad(0, 4, 0, 8);
        Body.Controls.Add(new FieldFrame(_note, Inner));
        Body.Controls.Add(Theme.Label("Your email (optional)", Theme.BodyBold));
        _email.Margin = PxPad(0, 4, 0, 4);
        Body.Controls.Add(new FieldFrame(_email, Inner));
        _error.MaximumSize = PxSize(Inner, 0);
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
        Size = PxSize(360, 84);
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var strip = new Panel { Dock = DockStyle.Left, Width = Px(4), BackColor = tint };
        var badge = new GlyphBadge(36) { Location = PxPoint(16, 23) };
        badge.Set(glyph, tint, circle);
        var t = Theme.Label(title, Theme.BodyBold);
        t.Location = PxPoint(64, 16);
        t.Size = new Size(Math.Min(Px(280), t.PreferredWidth), t.PreferredHeight);
        (t.AutoSize, t.AutoEllipsis) = (false, true); // One line: a second would cover the text below.
        var d = Theme.Label(text, Theme.Hint, Theme.TextSecondary);
        d.Location = PxPoint(64, 40);
        d.MaximumSize = PxSize(280, 0);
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
        toast.Location = new Point(area.Right - toast.Width - Px(16), area.Bottom - toast.Height - Px(16));
        toast.Show();
        toast._timer.Start();
    }
}

/// <summary>Asks for a daily limit in hours and minutes, for a time not on the Group times page's buttons.</summary>
internal sealed class LimitDialog : StyledDialog
{
    private readonly TextBox _hours = new() { Width = Px(60), Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 2, TextAlign = HorizontalAlignment.Center };
    private readonly TextBox _minutes = new() { Width = Px(60), Font = new Font(Theme.Body.FontFamily, 11.5f), MaxLength = 2, TextAlign = HorizontalAlignment.Center };
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    public int Minutes { get; private set; }

    public LimitDialog(string groupName, int? current) : this("Daily limit", $"The most time the apps in {groupName} can be used each day.", current) { }

    public LimitDialog(string title, string explanation, int? current)
        : base("FocusCollie", title, "\uE916", Theme.Accent, Theme.AccentLight)
    {
        StartPosition = FormStartPosition.CenterParent;
        var hint = Theme.Label(explanation, Theme.Body, Theme.TextSecondary);
        hint.MaximumSize = PxSize(DialogWidth - 48, 0);
        hint.Margin = PxPad(0, 0, 0, 10);
        Body.Controls.Add(hint);
        if (current is > 0) { _hours.Text = (current.Value / 60).ToString(); _minutes.Text = (current.Value % 60).ToString(); }
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = PxPad(0, 4, 0, 8) };
        Label Unit(string text) => new() { Text = text, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(6, 10, 16, 0) };
        row.Controls.Add(new FieldFrame(_hours, 60, 40) { Margin = Padding.Empty });
        row.Controls.Add(Unit("hours||after a number box"));
        row.Controls.Add(new FieldFrame(_minutes, 60, 40) { Margin = Padding.Empty });
        row.Controls.Add(Unit("minutes||after a number box"));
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
