using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FocusGuard.Setup;

/// <summary>
/// The Setup wizard: a few plain pages with Back / Next buttons. What it asks depends on what is already on the PC:
/// a fresh install asks for the child's account and a new PIN; an installed copy can be updated or removed with the PIN.
/// </summary>
internal sealed class SetupForm : Form
{
    private enum Page { Welcome, Account, Pin, Working, Finished }

    private const int ContentWidth = 520;
    private static readonly Color Accent = Color.FromArgb(37, 99, 235);

    private readonly PcState _state = Installer.DetectState();
    private Page _page = Page.Welcome;

    private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), ForeColor = Color.White };
    private readonly Label _subtitle = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f), ForeColor = Color.FromArgb(219, 234, 254), MaximumSize = new Size(ContentWidth, 0) };
    private readonly Panel _content = new() { Dock = DockStyle.Fill, Padding = new Padding(28, 20, 28, 10) };
    private readonly Button _back = new() { Text = "< Back", Width = 90, Height = 30 };
    private readonly Button _next = new() { Text = "Next >", Width = 110, Height = 30 };
    private readonly Button _cancel = new() { Text = "Cancel", Width = 90, Height = 30 };

    // Welcome (installed): what to do
    private readonly RadioButton _doUpdate = new() { AutoSize = true, Checked = true };
    private readonly RadioButton _doRemove = new() { Text = "Remove FocusGuard from this PC", AutoSize = true };
    private readonly CheckBox _keepSettings = new() { Text = "Keep my settings and apps list, in case I install it again", AutoSize = true, Checked = true, Margin = new Padding(22, 2, 0, 0) };

    // Account
    private readonly ListBox _accounts = new() { Width = 300, Height = 140, Font = new Font("Segoe UI", 10f) };
    private const string Everyone = "Everyone who signs in to this PC";

    // PIN and options
    private readonly TextBox _pin = new() { Width = 160, UseSystemPasswordChar = true, MaxLength = 12, Font = new Font("Segoe UI", 11f) };
    private readonly TextBox _pin2 = new() { Width = 160, UseSystemPasswordChar = true, MaxLength = 12, Font = new Font("Segoe UI", 11f) };
    private readonly CheckBox _startBlocking = new() { Text = "Start blocking straight away", AutoSize = true };
    private readonly CheckBox _harden = new() { Text = "Stop anyone turning FocusGuard off, even administrators", AutoSize = true };
    private readonly Label _pinError = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(ContentWidth, 0) };

    // Working
    private readonly ProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, Width = ContentWidth - 10, Height = 18 };
    private readonly ListBox _log = new() { Width = ContentWidth - 10, Height = 190, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };

    private string _resultText = "";
    private bool _failed;

    public SetupForm()
    {
        Text = $"FocusGuard Setup {Installer.Version}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(ContentWidth + 60, 470);
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.White;

        var header = new Panel { Dock = DockStyle.Top, Height = 86, BackColor = Accent, Padding = new Padding(28, 16, 28, 8) };
        var headerStack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        headerStack.Controls.AddRange(new Control[] { _title, _subtitle });
        header.Controls.Add(headerStack);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.FromArgb(243, 244, 246) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 0), BackColor = Color.Transparent };
        buttons.Controls.AddRange(new Control[] { _cancel, _next, _back });
        footer.Controls.Add(buttons);

        Controls.Add(_content);
        Controls.Add(footer);
        Controls.Add(header);

        _doUpdate.Text = $"Update to version {Installer.Version} (keeps your settings)";
        _doRemove.CheckedChanged += (_, _) => _keepSettings.Enabled = _doRemove.Checked;
        _keepSettings.Enabled = false;
        _accounts.Items.AddRange(Installer.LocalAccounts().Cast<object>().ToArray());
        _accounts.Items.Add(Everyone);
        if (_accounts.Items.Count > 1) _accounts.SelectedIndex = 0;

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

    private bool Removing => _state == PcState.Installed && _doRemove.Checked;

    private void ShowPage(Page page)
    {
        _page = page;
        _content.Controls.Clear();
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(28, 20) };
        _back.Visible = page is Page.Account or Page.Pin;
        _next.Enabled = true;
        _cancel.Enabled = page != Page.Working;
        _next.Text = "Next >";

        switch (page)
        {
            case Page.Welcome:
                if (_state == PcState.Installed)
                {
                    SetHeader("FocusGuard is already installed", "Choose what you'd like to do.");
                    stack.Controls.Add(Para("FocusGuard is installed on this PC. You can update it to this version or remove it."));
                    stack.Controls.AddRange(new Control[] { Gap(), _doUpdate, Gap(4), _doRemove, _keepSettings });
                }
                else if (_state == PcState.SettingsKept)
                {
                    SetHeader("Welcome back to FocusGuard", $"Version {Installer.Version}");
                    stack.Controls.Add(Para("Your settings and apps list from before are still on this PC. Setup will install FocusGuard again and keep them."));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Para("You'll need the parent PIN you used before."));
                }
                else
                {
                    SetHeader("Welcome to FocusGuard", $"Version {Installer.Version}");
                    stack.Controls.Add(Para("FocusGuard limits which apps can be used on this PC, and when. You choose which apps are always allowed, allowed at set times, or blocked."));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Para("Setup will ask which Windows account is your child's, and for a parent PIN."));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Hint("Nothing is blocked straight away unless you choose to: FocusGuard first lists the apps on the PC so you can sort them in the Parent panel."));
                }
                break;

            case Page.Account:
                SetHeader("Whose account should FocusGuard apply to?", "Pick your child's Windows account.");
                stack.Controls.Add(Para("Choose the account your child signs in with. Other accounts, like yours, won't be limited."));
                stack.Controls.Add(Gap());
                stack.Controls.Add(_accounts);
                stack.Controls.Add(Gap(6));
                stack.Controls.Add(Hint("If your child signs in with a Microsoft email address, pick the name of their folder in C:\\Users."));
                break;

            case Page.Pin:
                _pinError.Text = "";
                if (_state == PcState.Fresh)
                {
                    SetHeader("Choose a parent PIN", "You'll need it to change settings or give extra time.");
                    stack.Controls.Add(Para("Choose a PIN of 4 to 12 digits. Keep it to yourself."));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Row("PIN:", _pin));
                    stack.Controls.Add(Row("Type it again:", _pin2));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(_startBlocking);
                    stack.Controls.Add(Hint("Leave this off to start in setup mode: FocusGuard lists the apps first and closes nothing until you turn blocking on.", 22));
                    stack.Controls.Add(_harden);
                    stack.Controls.Add(Hint("Recommended once you're happy with the settings, if your child's account is an administrator.", 22));
                    _next.Text = "Install";
                }
                else
                {
                    var what = _state == PcState.SettingsKept ? "Install" : Removing ? "Remove" : "Update";
                    SetHeader("Enter your parent PIN", $"Needed to {what.ToLowerInvariant()} FocusGuard.");
                    stack.Controls.Add(Para(_state == PcState.SettingsKept ? "Type the parent PIN you used before." : "Type your parent PIN."));
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Row("PIN:", _pin));
                    _next.Text = what;
                }
                stack.Controls.Add(_pinError);
                ActiveControl = _pin;
                break;

            case Page.Working:
                SetHeader(Removing ? "Removing FocusGuard…" : _state == PcState.Installed ? "Updating FocusGuard…" : "Installing FocusGuard…", "This takes a minute. Please don't turn off the PC.");
                _log.Items.Clear();
                stack.Controls.AddRange(new Control[] { _progress, Gap(6), _log });
                _next.Enabled = false;
                _back.Visible = false;
                break;

            case Page.Finished:
                SetHeader(_failed ? "Something went wrong" : "All done", _failed ? "FocusGuard wasn't changed completely." : "");
                stack.Controls.Add(Para(_resultText));
                if (!_failed && !Removing)
                {
                    stack.Controls.Add(Gap());
                    stack.Controls.Add(Para("Look for the FocusGuard shield by the clock. Right-click it and choose Parent… to sort apps and set times."));
                }
                _next.Text = "Finish";
                _cancel.Enabled = false;
                break;
        }
        _content.Controls.Add(stack);
    }

    private void GoBack()
    {
        if (_page == Page.Pin && _state == PcState.Fresh) ShowPage(Page.Account);
        else ShowPage(Page.Welcome);
    }

    private async Task GoNextAsync()
    {
        switch (_page)
        {
            case Page.Welcome:
                ShowPage(_state == PcState.Fresh ? Page.Account : Page.Pin);
                break;
            case Page.Account:
                if (_accounts.SelectedItem is null) return;
                ShowPage(Page.Pin);
                break;
            case Page.Pin:
                if (!CheckPin()) return;
                ShowPage(Page.Working);
                await RunAsync();
                ShowPage(Page.Finished);
                break;
            case Page.Finished:
                Close();
                break;
        }
    }

    private bool CheckPin()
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
            _pin2.Clear();
            return false;
        }
        if (_state == PcState.SettingsKept && !Installer.KeptPinMatches(pin))
        {
            _pinError.Text = "That isn't the PIN for the settings kept from before.";
            return false;
        }
        return true;
    }

    private async Task RunAsync()
    {
        var installer = new Installer();
        installer.Log += message => BeginInvoke((Action)(() =>
        {
            _log.Items.Add(message);
            _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
        }));
        var pin = _pin.Text.Trim();
        var child = _accounts.SelectedItem as string;
        var options = new InstallOptions(pin, child == Everyone ? null : child, _startBlocking.Checked, _harden.Checked);
        var state = _state;
        var removing = Removing;
        var keep = _keepSettings.Checked;
        try
        {
            await Task.Run(() =>
            {
                if (state == PcState.Installed && removing) installer.Uninstall(pin, keep);
                else if (state == PcState.Installed) installer.Update(pin);
                else installer.Install(options, keepExistingSettings: state == PcState.SettingsKept);
            });
            _failed = false;
            _resultText = removing
                ? keep ? "FocusGuard has been removed. Your settings were kept for next time." : "FocusGuard and its settings have been removed."
                : state == PcState.Installed ? $"FocusGuard has been updated to version {Installer.Version}. Your settings are unchanged."
                : options.StartBlocking ? "FocusGuard is installed and blocking is on."
                : "FocusGuard is installed in setup mode: nothing is closed until you turn blocking on in the Parent panel.";
        }
        catch (Exception ex)
        {
            _failed = true;
            _resultText = ex.Message;
        }
    }

    private void SetHeader(string title, string subtitle)
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visible = subtitle.Length > 0;
    }

    private static Label Para(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(ContentWidth, 0), Margin = new Padding(0, 0, 0, 2) };

    private static Label Hint(string text, int indent = 0) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(ContentWidth - indent, 0), ForeColor = Color.DimGray,
        Margin = new Padding(indent, 0, 0, 8),
    };

    private static Control Gap(int height = 12) => new Panel { Height = height, Width = 1, Margin = Padding.Empty };

    private static Control Row(string label, Control field)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        row.Controls.Add(new Label { Text = label, Width = 110, Margin = new Padding(0, 6, 0, 0) });
        row.Controls.Add(field);
        return row;
    }
}
