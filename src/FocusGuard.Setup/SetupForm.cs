using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FocusGuard.Core;
using FocusGuard.Service;

namespace FocusGuard.Setup;

/// <summary>
/// The Setup wizard (design spec v1, section 4): 720 × 500, a teal step list on the left, one question per page on the right,
/// Back / Next at the bottom. What it asks depends on what is already on the PC: a fresh install asks for the child's account,
/// a new PIN and an email; an installed copy can be updated or removed with the PIN.
/// </summary>
internal sealed class SetupForm : Form
{
    private enum Page { Welcome, Account, Pin, Learn, Names, Websites, Ready, Working, Phone, Finished }

    /// <summary>How wide the words are, at 100% scaling.</summary>
    private const int BodyWidth = 452;
    private const string Everyone = "Everyone";

    private readonly PcState _state = Installer.DetectState();
    private Page _page = Page.Welcome;

    private readonly StepPanel _steps = new() { Dock = DockStyle.Left };
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly FlatButton _back = new("Back", false);
    private readonly FlatButton _next = new("Next", true);
    private readonly FlatButton _cancel = new("Cancel", false);

    // Welcome (installed): what to do
    private readonly ChoiceCard _doUpdate = new("Update", $"To version {Installer.Version}, keeping settings", "\uE895") { Width = Px(300) };
    private readonly CheckBox _restoreAccounts = new() { Text = "Make my child’s Windows account an administrator again", AutoSize = true, Font = Ui.Body, Margin = PxPad(2, 4, 0, 0) };
    /// <summary>The parent has a Windows account of their own, so there is something to put back.</summary>
    private bool _parentAccount;
    private readonly ChoiceCard _doRemove = new("Remove FocusCollie", "Take it off this PC", "\uE74D") { Width = Px(300) };
    private readonly CheckBox _keepSettings = new() { Text = "Keep my settings and apps list, in case I install it again", AutoSize = true, Checked = true, Font = Ui.Body, Margin = PxPad(2, 4, 0, 0) };

    // Account
    private readonly List<ChoiceCard> _accountCards = new();
    private readonly PinBox _typedName = new(digitsOnly: false, width: 260) { Visible = false };
    private string? _child;

    // PIN and email
    private readonly PinBox _pin = new();
    private readonly PinBox _pin2 = new();
    private readonly Label _pinMatch = Ui.Para(" ", BodyWidth, Ui.Hint, Ui.TextSecondary);
    private readonly PinBox _email = new(digitsOnly: false, width: 320);
    private readonly Label _pinError = Ui.Para("", BodyWidth, Ui.Body, Ui.Stop);

    // Learning, or blocking straight away
    private readonly ChoiceCard _learn = new("Learn about this PC first (recommended)", "Only closes what you block or give times", "\uE721") { Width = Px(BodyWidth) };
    private readonly ChoiceCard _skip = new("Skip learning and start blocking now", "Closes programs you haven’t allowed", "\uE72E") { Width = Px(BodyWidth) };

    // Sending the names of unknown programs: neither is chosen until the parent chooses.
    private readonly ChoiceCard _sendYes = new("Yes, send names", "So we can answer quickly", "\uE73E");
    private readonly ChoiceCard _sendNo = new("No, send nothing", "You can change this later", "\uE711");

    // The same for the names of unknown websites, which is a question of its own.
    private readonly ChoiceCard _sitesYes = new("Yes, look them up", "Bad ones close", "\uE73E");
    private readonly ChoiceCard _sitesNo = new("No, thank you", "You can change this later", "\uE711");

    // Ready
    private readonly CheckBox _harden = new() { Text = "Stop anyone turning FocusCollie off, even administrators", AutoSize = true, Font = Ui.Body };

    // Working
    private readonly ProgressBar _progress = new() { Style = ProgressBarStyle.Continuous, Width = Px(BodyWidth - 10), Height = Px(8), Maximum = 100 };
    private readonly List<(CheckRow Row, string[] Starts)> _checklist = new();
    private readonly List<string> _log = new();

    // Connecting a phone, and what works now: both from the service that was just installed.
    private Watcher? _watcher;
    private readonly QrBox _qr = new() { Size = PxSize(244, 244), Margin = PxPad(0, 0, 18, 0) };
    private readonly Label _codeNote = Ui.Para("", BodyWidth, Ui.Hint, Ui.TextSecondary, 4);
    // Pressed first, not shown at once: nothing about this PC goes to the website for a parent who doesn't want a phone.
    private readonly FlatButton _showCode = new("Show the code", true);
    private string? _phoneName;
    // The PIN isn't kept while Setup waits: anyone at the PC could connect a phone of their own.
    private readonly Timer _pinLimit = new() { Interval = 5 * 60 * 1000 };
    private List<Watcher.Line>? _working;

    private string _resultText = "";
    private bool _failed;
    private bool _notDeleted;

    public SetupForm()
    {
        Text = "FocusCollie Setup";
        // No Windows title bar: the teal design runs to the top, with our own minimise and close buttons.
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = PxSize(720, 500);
        Font = Ui.Body;
        BackColor = Color.White;
        try { Icon = Icon.ExtractAssociatedIcon(Program.ExecutablePath); } catch { /* default icon */ }

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = Px(58), BackColor = Ui.WindowBg, Padding = PxPad(16, 12, 16, 0),
        };
        footer.Controls.AddRange(new Control[] { _next, _back, _cancel });
        _steps.Version = Installer.Version;

        Controls.Add(_content);
        Controls.Add(footer);
        Controls.Add(_steps);
        AddCaptionButtons();
        foreach (var c in new Control[] { _steps, _content, footer }) c.MouseDown += DragWindow;

        _doUpdate.Selected = true;
        _doUpdate.Click += (_, _) => { _doUpdate.Selected = true; _doRemove.Selected = false; _keepSettings.Visible = _restoreAccounts.Visible = false; };
        _doRemove.Click += (_, _) => { _doRemove.Selected = true; _doUpdate.Selected = false; _keepSettings.Visible = true; _restoreAccounts.Visible = _parentAccount; };
        _keepSettings.Visible = _restoreAccounts.Visible = false;
        if (_state == PcState.Installed)
            Load += async (_, _) =>
            {
                _parentAccount = await Task.Run(Installer.HasParentAccount);
                if (!IsDisposed) _restoreAccounts.Visible = _parentAccount && _doRemove.Selected;
            };

        BuildAccountCards();
        _pin.Box.TextChanged += (_, _) => CheckPinMatch();
        _pin2.Box.TextChanged += (_, _) => CheckPinMatch();
        _typedName.Box.TextChanged += (_, _) => { if (_typedName.Visible) SelectAccount(null, _typedName.Text.Trim()); };
        _learn.Selected = true;
        _learn.Click += (_, _) => { _learn.Selected = true; _skip.Selected = false; };
        _skip.Click += (_, _) => { _skip.Selected = true; _learn.Selected = false; };
        _sendYes.Click += (_, _) => { _sendYes.Selected = true; _sendNo.Selected = false; _next.Enabled = true; };
        _sendNo.Click += (_, _) => { _sendNo.Selected = true; _sendYes.Selected = false; _next.Enabled = true; };
        _sitesYes.Click += (_, _) => { _sitesYes.Selected = true; _sitesNo.Selected = false; _next.Enabled = true; };
        _sitesNo.Click += (_, _) => { _sitesNo.Selected = true; _sitesYes.Selected = false; _next.Enabled = true; };

        _showCode.Click += (_, _) => Watch(phone: true);
        _qr.Controls.Add(_showCode);
        _pinLimit.Tick += (_, _) => { ForgetPin(); if (_page == Page.Phone && _phoneName is null) ShowPage(Page.Phone); };
        FormClosed += (_, _) => { _pinLimit.Dispose(); _watcher?.Dispose(); };

        _back.Click += (_, _) => GoBack();
        _next.Click += async (_, _) => await GoNextAsync();
        _cancel.Click += (_, _) => Close();
        AcceptButton = _next;
        FormClosing += (_, e) =>
        {
            if (_page == Page.Working) e.Cancel = true; // Never leave FocusGuard half installed.
        };

        ShowPage(Page.Welcome);
    }

    private readonly Label _close = CaptionButton("\uE8BB");
    private readonly Label _minimise = CaptionButton("\uE921");

    private static Label CaptionButton(string glyph) => new()
    {
        Text = glyph, Font = Ui.Icon(9f), ForeColor = Ui.TextSecondary, BackColor = Color.White, AutoSize = false,
        Size = PxSize(46, 32), TextAlign = ContentAlignment.MiddleCenter,
    };

    private void AddCaptionButtons()
    {
        void Place()
        {
            _close.Location = new Point(_content.ClientSize.Width - _close.Width, 0);
            _minimise.Location = new Point(_close.Left - _minimise.Width, 0);
        }
        _content.Resize += (_, _) => Place();
        Place();
        _close.MouseEnter += (_, _) => { _close.BackColor = Color.FromArgb(196, 43, 28); _close.ForeColor = Color.White; };
        _close.MouseLeave += (_, _) => { _close.BackColor = Color.White; _close.ForeColor = Ui.TextSecondary; };
        _minimise.MouseEnter += (_, _) => _minimise.BackColor = Ui.WindowBg;
        _minimise.MouseLeave += (_, _) => _minimise.BackColor = Color.White;
        _close.Click += (_, _) => Close();
        _minimise.Click += (_, _) => WindowState = FormWindowState.Minimized;
        new ToolTip().SetToolTip(_close, "Close");
        new ToolTip().SetToolTip(_minimise, "Minimise");
    }

    private void DragWindow(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW, so the borderless window still stands out
            cp.Style |= 0x20000;      // WS_MINIMIZEBOX, so the taskbar button can minimise and restore it
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            var round = 2; // DWMWCP_ROUND: rounded corners on Windows 11, ignored on Windows 10
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }
        catch
        {
            // Older Windows: square corners.
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Ui.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private bool Removing => _state == PcState.Installed && _doRemove.Selected;

    /// <summary>The pages this run goes through, for the step list on the left.</summary>
    private List<(Page Page, string Name)> Flow() => _state switch
    {
        PcState.Fresh => new() { (Page.Welcome, "Welcome"), (Page.Account, "Child's account"), (Page.Pin, "Parent PIN"), (Page.Learn, "Learning"), (Page.Names, "Unknown programs"), (Page.Websites, "Unknown websites"), (Page.Ready, "Ready"), (Page.Working, "Installing"), (Page.Phone, "Your phone"), (Page.Finished, "Done") },
        PcState.SettingsKept => new() { (Page.Welcome, "Welcome"), (Page.Pin, "Parent PIN"), (Page.Working, "Installing"), (Page.Finished, "Done") },
        _ => new() { (Page.Welcome, "Choose"), (Page.Pin, "Parent PIN"), (Page.Working, Removing ? "Removing" : "Updating"), (Page.Finished, "Done") },
    };

    private void ShowPage(Page page)
    {
        _page = page;
        var flow = Flow();
        _steps.SetSteps(flow.Select(f => f.Name), Math.Max(0, flow.FindIndex(f => f.Page == page)));

        Control? focus = null;
        _content.SuspendLayout();
        _content.Controls.Clear();
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = PxPoint(28, 36), BackColor = Color.White };
        stack.MouseDown += DragWindow;
        _back.Visible = page is Page.Account or Page.Pin or Page.Learn or Page.Names or Page.Websites or Page.Ready;
        _cancel.Visible = page is Page.Welcome;
        _next.Visible = page != Page.Working;
        _next.Enabled = true;
        _next.Text = "Next";
        _next.Primary = true;

        void Title(string text) => stack.Controls.Add(Ui.Para(text, BodyWidth, Ui.Title, Ui.Text, 12));
        void Para(string text) => stack.Controls.Add(Ui.Para(text, BodyWidth, Ui.Body, Ui.Text, 10));
        void Label(string text) => stack.Controls.Add(Ui.Para(text, BodyWidth, Ui.BodyBold, Ui.Text, 0));
        void Hint(string text, int indent = 0)
        {
            var l = Ui.Para(text, BodyWidth - indent, Ui.Hint, Ui.TextSecondary, 10);
            l.Margin = PxPad(indent, 0, 0, 10);
            stack.Controls.Add(l);
        }

        switch (page)
        {
            case Page.Welcome:
                if (_state == PcState.Installed)
                {
                    Title("FocusCollie is already on this PC");
                    Para("Choose what you'd like to do.");
                    stack.Controls.AddRange(new Control[] { _doUpdate, _doRemove, _keepSettings, _restoreAccounts });
                }
                else if (_state == PcState.SettingsKept)
                {
                    Title("Welcome back to FocusCollie");
                    Para("Your settings and apps list from before are still on this PC. Setup will put FocusCollie back and keep them.");
                    Hint("You'll need the parent PIN you used before.");
                }
                else
                {
                    Title("Set up FocusCollie on this PC");
                    Para("FocusCollie limits which apps your child can use, and when. You choose which apps are always allowed, allowed at set times, or blocked.");
                    Para("It can learn about this PC first, so nothing you need is closed by mistake.");
                }
                break;

            case Page.Account:
                Title("Whose account should FocusCollie look after?");
                var cards = new FlowLayoutPanel
                {
                    Size = PxSize(BodyWidth + 12, Math.Min(222, ((_accountCards.Count + 1) / 2) * 74)), AutoScroll = _accountCards.Count > 6,
                    WrapContents = true, BackColor = Color.White, Margin = PxPad(0, 0, 0, 4),
                };
                cards.Controls.AddRange(_accountCards.ToArray<Control>());
                stack.Controls.Add(cards);
                Hint("Pick the account your child signs in with. Other accounts, like yours, aren't limited.");
                var typeLink = new LinkLabel { Text = "Type a user name instead", AutoSize = true, Font = Ui.Body, LinkColor = Ui.Accent, ActiveLinkColor = Ui.AccentDark, Margin = PxPad(0, 0, 0, 4) };
                typeLink.LinkClicked += (_, _) =>
                {
                    _typedName.Visible = true;
                    _typedName.Box.Focus();
                    SelectAccount(null, _typedName.Text.Trim());
                };
                stack.Controls.Add(typeLink);
                stack.Controls.Add(_typedName);
                _next.Enabled = _child is not null;
                break;

            case Page.Pin:
                _pinError.Text = "";
                if (_state == PcState.Fresh)
                {
                    Title("Choose a parent PIN");
                    Label("PIN (4 to 12 digits)");
                    stack.Controls.Add(_pin);
                    Label("Type it again");
                    stack.Controls.Add(_pin2);
                    stack.Controls.Add(_pinMatch);
                    Hint("You'll need this to open the Parent panel or allow extra time.");
                    Label("Your email, in case you forget the PIN");
                    stack.Controls.Add(_email);
                    Hint("Kept only on this PC. If you forget the PIN, FocusCollie can email you a one-time code.");
                    CheckPinMatch();
                }
                else
                {
                    var what = _state == PcState.SettingsKept ? "install" : Removing ? "remove" : "update";
                    Title("Enter your parent PIN");
                    Para(_state == PcState.SettingsKept ? "Type the parent PIN you used before." : $"FocusCollie needs the parent PIN to {what} it.");
                    stack.Controls.Add(_pin);
                    _next.Text = _state == PcState.SettingsKept ? "Install" : Removing ? "Remove" : "Update";
                }
                stack.Controls.Add(_pinError);
                focus = _pin.Box;
                break;

            case Page.Learn:
                Title("How should FocusCollie start?");
                stack.Controls.Add(_learn);
                Hint("FocusCollie spends up to 7 days learning about this PC, and tells you sooner if it has checked every app. Games, video and social apps it recognises open only at their set times, which you can change, and browsers such as Firefox and Opera are closed until you allow them. Nothing else is closed unless you block it. It then says what each program does and what to do with it.", 4);
                stack.Controls.Add(_skip);
                Hint("FocusCollie checks what is running first. Programs it doesn’t know stay open until you sort them. You can also end learning at any time in the Parent panel.", 4);
                break;

            case Page.Names:
                Title("Help identify unknown programs?");
                Para("This helps us tell you, and other parents, what they are. For example:");
                stack.Controls.Add(Summary("\uE71D", "What is sent about one program", "Sound Helper, Example Audio Ltd, version 2.1"));
                Hint("We also get facts that help us look it up: its product name and original file name, the kind of folder it is in, the maker’s folder names, the program that opens it, and the file’s fingerprint, which is usually the same on every PC. This never includes websites, games, documents, account names, or anything that says whose PC it is. Names start going a few minutes after FocusCollie is installed. You can take names off the list, or stop, in the Parent panel.");
                var choice = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = Padding.Empty };
                choice.Controls.AddRange(new Control[] { _sendYes, _sendNo });
                stack.Controls.Add(choice);
                _next.Enabled = _sendYes.Selected || _sendNo.Selected;
                break;

            case Page.Websites:
                Title("Look up unknown websites?");
                Para("Some websites are too new or too small to be on FocusCollie’s lists. If you say yes, FocusCollie sends the name of a website it doesn’t know, such as example.com, so it can be looked up.");
                Para("If it turns out to be porn, gambling or another kind you block, it closes by itself. Nothing is ever opened by itself. If it looks fine, you’re asked whether to allow it.");
                Hint("Only the website’s name is sent, never the page or what was searched for. We are never told your child’s name or your PC’s name. You can read the list of names in Settings, and turn this off whenever you like.");
                var lookUp = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = Padding.Empty };
                lookUp.Controls.AddRange(new Control[] { _sitesYes, _sitesNo });
                stack.Controls.Add(lookUp);
                _next.Enabled = _sitesYes.Selected || _sitesNo.Selected;
                break;

            case Page.Ready:
                Title("Ready to install");
                var email = _email.Text.Trim();
                stack.Controls.Add(Summary("\uE77B", "Looks after", _child == Everyone ? "Everyone who signs in to this PC" : _child ?? ""));
                stack.Controls.Add(Summary("\uE72E", "Parent PIN", email.Length > 0 ? $"Set. A reset code would go to {email}" : "Set. No email for a reset code"));
                stack.Controls.Add(Summary("\uE713", "Starts by", _skip.Selected ? "Blocking, after checking what is running" : "Learning for up to 7 days"));
                stack.Controls.Add(Summary("\uE71D", "Names of unknown programs", _sendYes.Selected ? "Sent to us within minutes" : "Not sent"));
                stack.Controls.Add(Summary("\uE774", "Unknown websites", _sitesYes.Selected ? "Looked up by name" : "Not looked up"));
                stack.Controls.Add(new Panel { Height = Px(6), Width = 1, Margin = Padding.Empty });
                stack.Controls.Add(_harden);
                Hint("Recommended once you're happy with the settings, if your child's account is an administrator.", 20);
                _next.Text = "Install";
                break;

            case Page.Working:
                Title(Removing ? "Removing FocusCollie" : _state == PcState.Installed ? "Updating FocusCollie" : "Installing FocusCollie");
                Hint("This takes a minute. Please don't turn off the PC.");
                _progress.Value = 0;
                _progress.Margin = PxPad(0, 4, 0, 16);
                stack.Controls.Add(_progress);
                BuildChecklist();
                foreach (var (row, _) in _checklist) stack.Controls.Add(row);
                break;

            case Page.Phone:
                if (_phoneName is not null)
                {
                    Title("Your phone is connected");
                    stack.Controls.Add(new InfoRow("\uE8EA", _phoneName, "You can answer requests and give extra time from it, wherever you are.", BodyWidth));
                    Hint("Turn on alerts in the app, so you hear when your child asks for more time.");
                    break;
                }
                Title("Connect your phone");
                if (_pin.Text.Length == 0)
                {
                    Para("This page was left open for a while, so Setup no longer has your PIN. That stops anyone else connecting a phone here.");
                    Para("You can still connect yours in the Parent panel.");
                    break;
                }
                Para("Answer requests and give extra time, wherever you are.");
                var side = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Color.White, Margin = Padding.Empty };
                foreach (var step in new[] { "1.  Press Show the code, then point the phone’s camera at it.", "2.  Tap the focusguard.uk link.", "3.  Follow the steps on the phone. It tells you when FocusCollie is ready to start blocking." })
                    side.Controls.Add(Ui.Para(step, 190, Ui.Body, Ui.Text, 8));
                var both = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = PxPad(0, 0, 0, 8) };
                both.Controls.AddRange(new Control[] { _qr, side });
                stack.Controls.Add(both);
                stack.Controls.Add(_codeNote);
                Hint("It works on iPhone and Android, and there is no account to make. You can also do this later, in the Parent panel.");
                _next.Text = "Not now";
                _next.Primary = false;
                break;

            case Page.Finished when !_failed && _state != PcState.Installed && _working is not null:
                Title(_working.Any(l => l.Kind == "off") ? "FocusCollie is installed" : "FocusCollie is working");
                // The most there is room for. How many are always blocked can wait for the Parent panel.
                foreach (var line in (_working.Count > 4 ? _working.Where(l => l.Kind != "blocked") : _working).Take(4))
                    stack.Controls.Add(new InfoRow(GlyphFor(line.Kind), line.Title, line.Text, BodyWidth));
                if (_working.All(l => l.Kind != "off"))
                {
                    var see = new FlatButton("See it work", false) { Margin = PxPad(12, 4, 0, 0) };
                    see.Click += (_, _) => Installer.AskTrayToShowExample();
                    var words = Ui.Para($"Want to see what {ChildName} will see? Nothing is closed. It’s only an example.", BodyWidth, Ui.Body, Ui.Text, 0);
                    words.MaximumSize = new Size(Px(BodyWidth - 20) - see.Width, 0);
                    var example = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = PxPad(0, 6, 0, 0) };
                    example.Controls.AddRange(new Control[] { words, see });
                    stack.Controls.Add(example);
                }
                _next.Text = "Finish";
                break;

            case Page.Finished:
                if (_failed)
                {
                    Title("Something went wrong");
                    stack.Controls.Add(Ui.Para(_resultText, BodyWidth, Ui.Body, Ui.Stop, 12));
                    var copy = new FlatButton("Copy details", false) { Margin = Padding.Empty };
                    copy.Click += (_, _) =>
                    {
                        try
                        {
                            Clipboard.SetText($"FocusCollie Setup {Installer.Version}\r\n{PcFactsReader.Windows()}\r\nAntivirus: {PcFacts.Antivirus(PcFactsReader.Antivirus())}\r\n{_resultText}\r\n\r\n{string.Join("\r\n", _log)}");
                            copy.Text = "Copied";
                        }
                        catch
                        {
                            // Clipboard busy: the parent can try again.
                        }
                    };
                    stack.Controls.Add(copy);
                }
                else
                {
                    Title(Removing ? _notDeleted ? "FocusCollie is almost removed" : "FocusCollie is removed" : "All done");
                    Para(_resultText);
                    if (!Removing)
                        Para("Look for the FocusCollie shield by the clock. Click it and choose Parent sign-in to sort apps and set times.");
                }
                _next.Text = "Finish";
                break;
        }
        _content.Controls.Add(stack);
        _content.Controls.Add(_minimise);
        _content.Controls.Add(_close);
        _minimise.BringToFront();
        _close.BringToFront();
        _close.Visible = page != Page.Working; // never leave FocusGuard half installed
        _content.ResumeLayout();
        // Focus only once the page is on screen: WinForms refuses to focus a control that isn't visible yet.
        if (focus is not null) BeginInvoke((Action)(() => { if (focus.CanFocus) focus.Focus(); }));
    }

    private static string GlyphFor(string kind) => kind switch
    {
        "closed" or "blocked" => "\uE72E", "open" => "\uE823", "checking" => "\uE721", "phone" => "\uE8EA", "off" => Ui.GlyphShield, _ => Ui.GlyphCheck,
    };

    /// <summary>The child's name as the sign-in screen shows it.</summary>
    private string ChildName => _child is null or Everyone ? "your child" : _accountCards.FirstOrDefault(c => c.Selected)?.Title ?? _child;

    /// <summary>Starts listening to the service. Again for a new code.</summary>
    private void Watch(bool phone)
    {
        _watcher?.Dispose();
        var watcher = _watcher = new Watcher();
        // Only from the one in use, and only while Setup is open.
        void Later(Action what) { try { BeginInvoke((Action)(() => { if (_watcher == watcher && !IsDisposed) what(); })); } catch (InvalidOperationException) { } }
        void NoCode(string why)
        {
            _qr.Show(null, waiting: false);
            _codeNote.Text = why;
            _showCode.Text = "New code";
            PlaceButton(true);
        }
        void PlaceButton(bool visible)
        {
            _showCode.Location = new Point((_qr.Width - _showCode.Width) / 2, (_qr.Height - _showCode.Height) / 2);
            _showCode.Visible = visible;
        }
        var pin = phone ? _pin.Text.Trim() : null;
        if (phone)
        {
            _pinLimit.Stop();
            _pinLimit.Start();
        }
        _qr.Show(null, waiting: phone);
        _codeNote.Text = "";
        PlaceButton(!phone && _pin.Text.Length > 0);
        watcher.Code += (until, rows) => Later(() => { _qr.Show(rows); _codeNote.Text = $"The code works once, until {until}. Whoever scans it can control FocusCollie on this PC."; });
        watcher.Problem += why => Later(() => { if (_phoneName is null) NoCode(why); });
        watcher.PhoneConnected += name => Later(() => { _phoneName = name; ForgetPin(); if (_page == Page.Phone) ShowPage(Page.Phone); });
        watcher.Working += lines => Later(() => { _working = lines; if (_page == Page.Finished) ShowPage(Page.Finished); });
        if (!watcher.Start(pin) && phone) NoCode("There is no code at the moment. You can connect a phone later, in the Parent panel.");
    }

    /// <summary>After this, only the Parent panel connects a phone, as it asks for the PIN.</summary>
    private void ForgetPin()
    {
        _pinLimit.Stop();
        if (_pin.Text.Length == 0) return;
        _pin.Text = _pin2.Text = "";
        // The one that was given the PIN goes too, and its code is no longer shown. This one only listens.
        Watch(phone: false);
    }

    private static Control Summary(string glyph, string label, string value)
    {
        var row = new Panel { Size = PxSize(BodyWidth, 46), BackColor = Color.White, Margin = PxPad(0, 0, 0, 6) };
        row.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(new Rectangle(0, 0, row.Width - 1, row.Height - 1), Px(8)))
            using (var fill = new SolidBrush(Ui.WindowBg))
                e.Graphics.FillPath(fill, path);
            using var icon = Ui.Icon(12f);
            TextRenderer.DrawText(e.Graphics, glyph, icon, new Rectangle(Px(10), 0, Px(28), row.Height), Ui.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, label, Ui.Hint, new Rectangle(Px(46), Px(4), row.Width - Px(56), Px(18)), Ui.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Bottom);
            TextRenderer.DrawText(e.Graphics, value, Ui.BodyBold, new Rectangle(Px(46), Px(22), row.Width - Px(56), Px(20)), Ui.Text,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        return row;
    }

    private void BuildAccountCards()
    {
        var admins = Installer.LocalAdministrators();
        var mine = new HashSet<ChoiceCard>();
        var accounts = Installer.Accounts();
        foreach (var account in accounts)
        {
            // As the sign-in screen shows it: the name, then the Microsoft email or the kind of account.
            var name = account.Folder;
            var sameName = accounts.Count(a => string.Equals(a.Name, account.Name, StringComparison.CurrentCultureIgnoreCase)) > 1;
            var kind = account.Email ?? (sameName ? name : admins is null ? "Windows account" : admins.Contains(name) ? "Administrator" : "Standard user");
            var detail = account.IsCurrent ? account.Email is { } email ? "Signed in now · " + email : "Signed in now" : kind;
            var card = new ChoiceCard(account.Name, detail) { Tag2 = name, Picture = LoadPicture(account.Picture) };
            card.Click += (_, _) => SelectAccount(card, name);
            if (account.IsCurrent) mine.Add(card);
            _accountCards.Add(card);
        }
        var everyone = new ChoiceCard("Everyone", "Everyone who signs in", "\uE716") { Tag2 = Everyone };
        everyone.Click += (_, _) => SelectAccount(everyone, Everyone);
        _accountCards.Add(everyone);

        // Pre-select the first account that isn't the person running Setup: most likely the child's.
        var guess = _accountCards.FirstOrDefault(c => c.Tag2 is string n && n != Everyone && !mine.Contains(c));
        if (guess is not null) SelectAccount(guess, (string)guess.Tag2!);
    }

    private static Image? LoadPicture(string? path)
    {
        if (path is null) return null;
        try
        {
            // A copy, so the file isn't held open.
            using var file = Image.FromFile(path);
            return new Bitmap(file);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void SelectAccount(ChoiceCard? card, string name)
    {
        foreach (var c in _accountCards) c.Selected = c == card;
        if (card is not null) _typedName.Visible = false;
        _child = name.Length > 0 ? name : null;
        if (_page == Page.Account) _next.Enabled = _child is not null;
    }

    private const string LongerIsSafer = "6 digits or more are harder to guess.";

    private void CheckPinMatch()
    {
        if (_state != PcState.Fresh) return;
        var first = _pin.Text;
        var second = _pin2.Text;
        if (second.Length == 0)
        {
            _pinMatch.Text = first.Length switch { > 0 and < 4 => "At least 4 digits.", 4 or 5 => LongerIsSafer, _ => " " };
            _pinMatch.ForeColor = Ui.TextSecondary;
        }
        else if (first == second && first.Length >= 4)
        {
            _pinMatch.Text = first.Length < 6 ? "\u2713 PINs match. " + LongerIsSafer : "\u2713 PINs match";
            _pinMatch.ForeColor = Ui.Ok;
        }
        else
        {
            _pinMatch.Text = "Those don't match";
            _pinMatch.ForeColor = Ui.Stop;
        }
    }

    private void GoBack()
    {
        switch (_page)
        {
            case Page.Ready: ShowPage(Page.Websites); break;
            case Page.Websites: ShowPage(Page.Names); break;
            case Page.Names: ShowPage(Page.Learn); break;
            case Page.Learn: ShowPage(Page.Pin); break;
            case Page.Pin when _state == PcState.Fresh: ShowPage(Page.Account); break;
            default: ShowPage(Page.Welcome); break;
        }
    }

    private async Task GoNextAsync()
    {
        switch (_page)
        {
            case Page.Welcome:
                ShowPage(_state == PcState.Fresh ? Page.Account : Page.Pin);
                break;
            case Page.Account:
                if (_child is null) return;
                ShowPage(Page.Pin);
                break;
            case Page.Pin:
                if (!await CheckPinAsync()) return;
                if (_state == PcState.Fresh) ShowPage(Page.Learn);
                else await RunAsync();
                break;
            case Page.Learn:
                ShowPage(Page.Names);
                break;
            case Page.Names:
                if (!_sendYes.Selected && !_sendNo.Selected) return;
                ShowPage(Page.Websites);
                break;
            case Page.Websites:
                if (!_sitesYes.Selected && !_sitesNo.Selected) return;
                ShowPage(Page.Ready);
                break;
            case Page.Ready:
                await RunAsync();
                break;
            case Page.Phone:
                ForgetPin();
                ShowPage(Page.Finished);
                break;
            case Page.Finished:
                if (!_failed && !Removing) Installer.AskTrayToOpenParent();
                Close();
                break;
        }
    }

    private async Task<bool> CheckPinAsync()
    {
        var pin = _pin.Text.Trim();
        if (pin.Length is < 4 or > 12 || !pin.All(c => c >= '0' && c <= '9'))
        {
            _pinError.Text = "The PIN must be 4 to 12 digits.";
            return false;
        }
        if (_state == PcState.Fresh && pin != _pin2.Text.Trim())
        {
            _pinError.Text = "The two PINs don't match. Type them again.";
            _pin2.Text = "";
            return false;
        }
        var email = _email.Text.Trim();
        if (_state == PcState.Fresh && email.Length > 0 && !LooksLikeEmail(email))
        {
            _pinError.Text = "That email address doesn't look right. Check it, or leave it empty.";
            return false;
        }
        if (_state == PcState.SettingsKept)
        {
            _pinError.Text = "Checking the PIN. This takes about 15 seconds.";
            _next.Enabled = _pin.Enabled = false;
            var right = false;
            try { right = await Task.Run(() => Installer.KeptPinMatches(pin)); }
            finally { _next.Enabled = _pin.Enabled = true; }
            _pinError.Text = right ? "" : "That isn't the PIN for the settings kept from before.";
            return right;
        }
        return true;
    }

    /// <summary>The same check as the service's configure command, so Setup catches typos before installing.</summary>
    private static bool LooksLikeEmail(string s)
    {
        var at = s.IndexOf('@');
        return at > 0 && at == s.LastIndexOf('@') && s.IndexOf('.', at) > at + 1 && !s.EndsWith(".") && !s.Any(char.IsWhiteSpace) && s.Length <= 254;
    }

    /// <summary>The checklist rows, with the installer messages that start each one.</summary>
    private void BuildChecklist()
    {
        _checklist.Clear();
        void Add(string text, params string[] starts) => _checklist.Add((new CheckRow(text) { Width = Px(BodyWidth) }, starts));
        if (Removing)
        {
            if (_parentAccount && _restoreAccounts.Checked) Add("Make your child’s account an administrator", "Making your child");
            Add("Pause FocusCollie", "Asking FocusCollie to pause");
            Add("Stop and remove the two protection services", "Stopping and removing");
            Add("Delete the program files", "Deleting the program files");
            if (!_keepSettings.Checked) Add("Delete settings and apps list", "Deleting your settings");
        }
        else if (_state == PcState.Installed)
        {
            Add("Pause FocusCollie", "Asking FocusCollie to pause");
            Add("Stop FocusCollie", "Stopping FocusCollie");
            Add("Copy the new version", "Copying the new version");
            Add("Start the two protection services", "Starting FocusCollie again");
        }
        else
        {
            Add("Copy files", "Copying FocusCollie");
            Add("Save your settings", "Creating the settings folder", "Keeping your settings");
            Add("Start the two protection services", "Creating the two FocusCollie services");
            Add("Add the tray icon", "Starting the tray icon");
        }
    }

    private void OnInstallerMessage(string message)
    {
        _log.Add(message);
        var index = _checklist.FindIndex(c => c.Starts.Any(s => message.StartsWith(s, StringComparison.OrdinalIgnoreCase)));
        if (index < 0) return;
        for (var i = 0; i <= index; i++)
            _checklist[i].Row.Status = i < index ? CheckRow.State.Done : CheckRow.State.Running;
        _progress.Value = Math.Min(95, 100 * index / Math.Max(1, _checklist.Count) + 5);
    }

    /// <summary>What the last page says after a removal.</summary>
    internal static string Removed(List<string> notDeleted, bool settingsLeft, bool keep)
    {
        var left = settingsLeft ? " Windows wouldn’t delete a copy of its settings, so if you install FocusCollie again, it asks for the PIN you have now." : "";
        if (notDeleted.Count > 0)
            return $"FocusCollie has stopped and won’t start again, but Windows wouldn’t delete {string.Join(" or ", notDeleted)}. Restart the PC, then delete {(notDeleted.Count == 1 ? "that folder" : "those folders")} yourself.{left}";
        if (settingsLeft) return "FocusCollie has been removed." + left;
        return keep ? "FocusCollie has been removed. Your settings were kept for next time." : "FocusCollie and its settings have been removed.";
    }

    private async Task RunAsync()
    {
        ShowPage(Page.Working);
        var installer = new Installer();
        installer.Log += message => BeginInvoke((Action)(() => OnInstallerMessage(message)));
        var pin = _pin.Text.Trim();
        var email = _email.Text.Trim();
        var options = new InstallOptions(pin, _child == Everyone ? null : _child, _skip.Selected, _harden.Checked, email.Length > 0 ? email : null, _sendYes.Selected, _sitesYes.Selected);
        var state = _state;
        var removing = Removing;
        var keep = _keepSettings.Checked;
        var restore = _parentAccount && _restoreAccounts.Checked;
        var parentStays = _parentAccount && !restore;
        try
        {
            await Task.Run(() =>
            {
                if (state == PcState.Installed && removing) installer.Uninstall(pin, keep, restore);
                else if (state == PcState.Installed) installer.Update(pin);
                else installer.Install(options, keepExistingSettings: state == PcState.SettingsKept);
            });
            _notDeleted = installer.NotDeleted.Count > 0;
            foreach (var (row, starts) in _checklist)
                row.Status = installer.SettingsLeft && starts[0].StartsWith("Deleting your") ||
                    installer.NotDeleted.Contains(starts[0].StartsWith("Deleting the program") ? Installer.InstallDir : starts[0].StartsWith("Deleting your") ? Installer.DataDir : "")
                    ? CheckRow.State.Failed : CheckRow.State.Done;
            _progress.Value = 100;
            _failed = false;
            _resultText = removing ? Removed(installer.NotDeleted, installer.SettingsLeft, keep) + (parentStays ? " Your own Windows account and your child’s ordinary one stay as they are." : "")
                : state == PcState.Installed ? $"FocusCollie has been updated to version {Installer.Version}. Your settings are unchanged."
                : state == PcState.SettingsKept ? "FocusCollie is installed, with your settings from before."
                : options.StartBlocking ? "FocusCollie is installed. It’s checking what is running, and then blocking starts."
                : "FocusCollie is installed and will spend up to 7 days learning about this PC. Until then it only closes what you’ve blocked, games, video and social apps outside their set times, and browsers it can’t check.";
            await Task.Delay(600);
        }
        catch (Exception ex)
        {
            foreach (var (row, _) in _checklist)
                if (row.Status == CheckRow.State.Running) row.Status = CheckRow.State.Failed;
            _failed = true;
            _resultText = ex.Message;
            _log.Add("Error: " + ex);
        }
        var phone = !_failed && _state == PcState.Fresh;
        if (!phone) _pin.Text = _pin2.Text = "";
        if (!_failed && _state != PcState.Installed) Watch(phone: false);
        if (phone) _pinLimit.Start();
        ShowPage(phone ? Page.Phone : Page.Finished);
    }
}
