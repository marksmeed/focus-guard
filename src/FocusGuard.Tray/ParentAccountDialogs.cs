using System.Diagnostics;
using FocusGuard.Core;
using static FocusGuard.Scaling;

namespace FocusGuard.Tray;

/// <summary>Words about the parent's own Windows account that more than one place needs.</summary>
internal static class ParentAccountWords
{
    public static string List(IReadOnlyList<string> names) => names.Count switch { 0 => "Your child", 1 => Words.Theirs(names[0]), _ => string.Join(", ", names.SkipLast(1).Select(Words.Theirs)) + " and " + Words.Theirs(names[^1]) };

    public static string An(IReadOnlyList<string> children) => children.Count > 1 ? "ordinary accounts" : "an ordinary account";

    /// <summary>Windows keeps them locked with the old password.</summary>
    public const string Forgets = "Passwords saved in that account, such as in a browser, will need typing again.";

    /// <summary>The line on the card in Settings.</summary>
    public static string Card(ParentAccountInfo info) =>
        info.Name is { } own && Words.Theirs(own) is var name
            ? info.RestartNeeded ? $"{name} is your account. Restart the PC to finish: until then {List(info.Children)} can still change Windows’ settings."
            : info.ResetAt is { } at ? info.ResetReady ? $"You can now set a new password for {name} with a code from your email." : $"Someone asked for a new password for {name}. It can be set from {Format.When(at)}."
            : $"{name} is your account, and {List(info.Children)} {(info.Children.Count > 1 ? "have" : "has")} {An(info.Children)}."
        : info.Children.Count == 0 && info.Cannot is { } cannot ? cannot
        : $"Optional. {List(info.Children)} can change anything on this PC. Have an account of your own with a password, and give {List(info.Children)} {An(info.Children)}.";

    /// <summary>Restarts the way the Start menu does, so a program with unsaved work can still ask about it.</summary>
    public static void Restart()
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { /* the parent can use the Start menu */ }
    }
}

/// <summary>Makes a Windows account for the parent and an ordinary one of the child's.</summary>
internal sealed class ParentAccountDialog : StyledDialog
{
    private const int Wide = 440;
    private readonly TextBox _name = new() { Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = ParentAccounts.MaxName, Text = "Parent", AccessibleName = "Name for your account" };
    private readonly PinBox _first = new(text: true), _second = new(text: true);
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);

    private readonly Label _asking = Theme.Label("Now open FocusCollie on your phone and press Allow it. You’ll need your phone PIN.\n\nKeep this open. It carries on by itself once you’ve allowed it, within 15 minutes.", Theme.Body, Theme.TextSecondary);
    private readonly Func<IpcRequest, Task<IpcResponse>> _send;
    private readonly FlatButton _ok;
    private List<Control> _form = new();
    private string? _askId;

    /// <summary>What there is now, when it has been made.</summary>
    public ParentAccountInfo? Made { get; private set; }

    /// <param name="send">Sends a request with the PIN added.</param>
    public ParentAccountDialog(ParentAccountInfo info, Func<IpcRequest, Task<IpcResponse>> send)
        : base("FocusCollie", "A Windows account of your own", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, Wide)
    {
        StartPosition = FormStartPosition.CenterParent;
        _send = send;
        var children = ParentAccountWords.List(info.Children);
        void Add(string text, Font font, Color colour, int below)
        {
            var label = UninstallDialog.Line(text, font, colour, Wide - 48);
            label.Margin = PxPad(0, 0, 0, below);
            Body.Controls.Add(label);
        }
        Add($"FocusCollie makes a new Windows account for you. {children} {(info.Children.Count > 1 ? "keep their accounts" : "keeps the same account")}, with the same games, files and saved passwords, but Windows will ask for your password before anything new is installed or a setting is changed.", Theme.Body, Theme.Text, 8);
        if (info.Others.Count > 0) Add($"{ParentAccountWords.List(info.Others)} {(info.Others.Count > 1 ? "stay administrators" : "stays an administrator")} too.", Theme.Body, Theme.TextSecondary, 8);
        Body.Controls.Add(Theme.Label("Name for your account", Theme.BodyBold));
        Body.Controls.Add(new FieldFrame(_name, 292, 40) { Margin = PxPad(0, 4, 0, 8) });
        Body.Controls.Add(Theme.Label($"Password ({ParentAccounts.MinPassword} characters or more, not your PIN)", Theme.BodyBold));
        Body.Controls.Add(_first);
        Body.Controls.Add(Theme.Label("Type it again", Theme.BodyBold));
        Body.Controls.Add(_second);
        Add("Write the password down and keep it away from the PC. " + (info.Phones.Count > 0 ? $"If you forget it, you can set a new one on {ParentAccountWords.List(info.Phones)}." : "If you forget it, you can set a new one with your email and memorable word, after a day’s wait."), Theme.Body, Theme.TextSecondary, 4);
        Add("Some games ask for it when they update. You can put everything back at any time.", Theme.Body, Theme.TextSecondary, 4);
        _form = Body.Controls.Cast<Control>().ToList();
        _asking.MaximumSize = _error.MaximumSize = PxSize(Wide - 48, 0);
        _asking.Visible = false;
        Body.Controls.Add(_asking);
        Body.Controls.Add(_error);
        var ok = _ok = AddButton("Make my account", FlatButton.Kind.Primary);
        CancelButton = AddButton("Cancel", FlatButton.Kind.Secondary, DialogResult.Cancel);
        AcceptButton = ok;
        ok.Click += async (_, _) =>
        {
            // An account the parent has already is used with the password it has, whatever that is.
            var has = info.Others.Contains(_name.Text.Trim(), StringComparer.OrdinalIgnoreCase);
            var error = ParentAccounts.NameProblem(_name.Text, Environment.MachineName) ?? (has ? null : ParentAccounts.PasswordProblem(_first.Text, _name.Text, _ => false))
                ?? (_first.Text != _second.Text ? "The two passwords don’t match." : null);
            if (error is null)
            {
                ok.SetBusy("Making it…");
                error = await MakeAsync(_name.Text.Trim(), _first.Text);
                if (IsDisposed) return;
                ok.SetBusy(null);
            }
            if (error is null) { DialogResult = DialogResult.OK; return; }
            _error.Text = error;
            Fit();
        };
        Shown += (_, _) => _first.Box.Focus();
        FormClosed += (_, _) => { if (_askId is not null) _ = _send(new IpcRequest { Command = IpcCommands.RefuseParentAccount }); };
    }

    /// <summary>Waiting for a parent to allow it on a phone.</summary>
    public void ShowAsking(bool asking)
    {
        foreach (var c in _form) c.Visible = !asking;
        _asking.Visible = asking;
        _ok.Visible = !asking;
        _error.Text = " ";
        Fit();
    }

    /// <returns>What went wrong, or null.</returns>
    private async Task<string?> MakeAsync(string name, string password)
    {
        const string failed = "That didn’t work. Try again.";
        var request = new IpcRequest { Command = IpcCommands.MakeParentAccount, AccountName = name, Password = password };
        var reply = await _send(request);
        if (IsDisposed) return null;
        if (reply is { Ok: true, AccountAskId: { } id })
        {
            _askId = id;
            ShowAsking(true);
            PinAnswer? answer;
            do
            {
                await Task.Delay(2000);
                if (IsDisposed || !Visible) return null;
                answer = (await _send(new IpcRequest { Command = IpcCommands.ParentAccountAnswer, Code = id })).PinAnswer;
                if (IsDisposed || !Visible) return null;
            } while (answer is null or PinAnswer.Waiting); // Or FocusGuard was too busy to say.
            _askId = null;
            ShowAsking(false);
            if (answer != PinAnswer.Allowed) return answer == PinAnswer.Refused ? "This was turned down, so nothing has changed." : "Nobody allowed it in time, so nothing has changed. Try again.";
            reply = await _send(request with { Code = id });
            if (IsDisposed) return null;
        }
        if (reply.Ok) Made = reply.ParentAccount;
        return reply.Ok ? null : reply.Error ?? failed;
    }
}

/// <summary>After the accounts have changed: what someone could do when they signed in lasts until they sign out.</summary>
internal sealed class ParentAccountRestartDialog : StyledDialog
{
    public ParentAccountRestartDialog(ParentAccountInfo info)
        : base("FocusCollie", "Your account is ready", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, 400)
    {
        StartPosition = FormStartPosition.CenterParent;
        var children = ParentAccountWords.List(info.Children);
        Body.Controls.Add(UninstallDialog.Line($"Restart the PC to finish. Until then {children} can still change Windows’ settings.", Theme.Body, Theme.Text, 352));
        Body.Controls.Add(UninstallDialog.Line($"{Words.Theirs(info.Name)} is now on the sign-in screen, next to {children}. You don’t have to use it: Windows asks for its password when it’s needed.", Theme.Body, Theme.TextSecondary, 352));
        AcceptButton = AddButton("Restart now", FlatButton.Kind.Primary, DialogResult.OK);
        CancelButton = AddButton("Later", FlatButton.Kind.Secondary, DialogResult.Cancel);
    }
}

/// <summary>For a PC that has a parent account: a new password when it is forgotten, and putting the child's account back.</summary>
internal sealed class ParentAccountManageDialog : StyledDialog
{
    private const int Wide = 420;
    private readonly Func<IpcRequest, Task<IpcResponse>> _send;
    private readonly Label _error = Theme.Label(" ", Theme.Hint, Theme.Stop);
    private readonly FlatButton _go;
    private Func<Task>? _act;
    private ParentAccountInfo _info;

    /// <summary>What was done, for the panel to say, or null.</summary>
    public string? Done { get; private set; }
    /// <summary>What there is now, when it has changed.</summary>
    public ParentAccountInfo Info => _info;

    /// <param name="send">Sends a request with the PIN added.</param>
    public ParentAccountManageDialog(ParentAccountInfo info, Func<IpcRequest, Task<IpcResponse>> send)
        : base("FocusCollie", "Your Windows account", Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight, Wide)
    {
        StartPosition = FormStartPosition.CenterParent;
        (_info, _send) = (info, send);
        _error.MaximumSize = PxSize(Wide - 48, 0);
        _go = AddButton("Save", FlatButton.Kind.Primary);
        CancelButton = AddButton("Close", FlatButton.Kind.Secondary, DialogResult.Cancel);
        _go.Click += async (_, _) => { if (_act is { } act) await act(); };
        AcceptButton = _go;
        ShowChoices();
    }

    private string Children => ParentAccountWords.List(_info.Children);

    private void Page(string? button, Func<Task>? act, params Control[] controls)
    {
        foreach (var c in Body.Controls.Cast<Control>().Where(c => c != _error).ToList()) c.Dispose();
        Body.Controls.Clear();
        Body.Controls.AddRange(controls);
        _error.Text = " ";
        Body.Controls.Add(_error);
        _act = act;
        _go.Visible = button is not null;
        if (button is not null) _go.SetText(button);
        Fit();
        controls.OfType<PinBox>().FirstOrDefault()?.Box.Focus();
    }

    private static Label Text(string text, Color? colour = null)
    {
        var label = UninstallDialog.Line(text, Theme.Body, colour ?? Theme.Text, Wide - 48);
        label.Margin = PxPad(0, 0, 0, 8);
        return label;
    }

    private static LinkLabel Link(string text, Action go)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Color.White, Margin = PxPad(0, 4, 0, 6) };
        link.LinkClicked += (_, _) => link.BeginInvoke(go); // Afterwards, as it may take the link itself away.
        return link;
    }

    public void ShowChoices() => Page(null, null,
        Text($"{Words.Theirs(_info.Name)} is your account. {Children} {(_info.Children.Count > 1 ? "have" : "has")} {ParentAccountWords.An(_info.Children)}, with the same games and files as before."),
        Link("I’ve forgotten the password", ShowForgotten),
        Link($"Make {Children} {(_info.Children.Count > 1 ? "administrators" : "an administrator")} again", ShowUndo));

    public void ShowForgotten()
    {
        var controls = new List<Control>();
        if (_info.Phones.Count > 0) controls.Add(Text($"On {ParentAccountWords.List(_info.Phones)}, open FocusCollie, go to Settings and press “New password for {Words.Theirs(_info.Name)}”."));
        if (_info.ResetAt is { } at)
        {
            if (!_info.ResetReady)
            {
                controls.Add(Text($"You asked for a new password without a phone. You can set it here from {Format.When(at)}. We’ve emailed you, so you’d know if it wasn’t you."));
                controls.Add(Link("Stop it", async () => await CancelAsync()));
                Page(null, null, controls.ToArray());
                return;
            }
            var word = new PinBox(text: true);
            controls.AddRange(new Control[] { Text("The wait is over. Type your memorable word, and a code will be emailed to you."), Theme.Label("Memorable word", Theme.BodyBold), word, Link("Stop it", async () => await CancelAsync()) });
            Page("Email me a code", async () => await AskAsync(word.Text), controls.ToArray());
            return;
        }
        var why = _info.NoEmailWay;
        controls.Add(Text($"{(_info.Phones.Count > 0 ? "If you can’t use a phone, your" : "Your")} memorable word and email can set a new password after a day’s wait. You’ll be told on your phone and by email, in case it wasn’t you.{(why is null ? "" : " " + why)}", Theme.TextSecondary));
        if (why is not null) { Page(null, null, controls.ToArray()); return; }
        var first = new PinBox(text: true);
        controls.AddRange(new Control[] { Theme.Label("Memorable word", Theme.BodyBold), first });
        Page("Start the wait", async () => await AskAsync(first.Text), controls.ToArray());
    }

    private async Task AskAsync(string word)
    {
        var reply = await SendAsync(new IpcRequest { Command = IpcCommands.StartParentPassword, Word = word }, "Checking…");
        if (reply is null) return;
        if (reply.CodeSent) ShowCode(word);
        else ShowForgotten();
    }

    private async Task CancelAsync()
    {
        if (await SendAsync(new IpcRequest { Command = IpcCommands.CancelParentPassword }, null) is not null) ShowForgotten();
    }

    public void ShowCode(string word)
    {
        var code = new TextBox { Font = new Font(Theme.Body.FontFamily, 13f), MaxLength = 6, AccessibleName = "Code from the email" };
        code.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar)) e.Handled = true; };
        PinBox first = new(text: true), second = new(text: true);
        Page("Save the password", async () =>
            {
                var error = ParentAccounts.PasswordProblem(first.Text, _info.Name, _ => false) ?? (first.Text != second.Text ? "The two passwords don’t match." : null);
                if (error is not null) { ShowError(error); return; }
                if (await SendAsync(new IpcRequest { Command = IpcCommands.SetParentPassword, Word = word, Code = code.Text, Password = first.Text }, "Saving…") is null) return;
                Done = $"{Words.Theirs(_info.Name)} has a new password.";
                DialogResult = DialogResult.OK;
            },
            Text("We’ve emailed you a code. It works for 15 minutes. " + ParentAccountWords.Forgets), Theme.Label("Code from the email", Theme.BodyBold), new FieldFrame(code, 160, 40) { Margin = PxPad(0, 4, 0, 8) },
            Theme.Label($"New password ({ParentAccounts.MinPassword} characters or more)", Theme.BodyBold), first, Theme.Label("Type it again", Theme.BodyBold), second);
        code.Focus();
    }

    public void ShowUndo()
    {
        var password = new PinBox(text: true);
        Page("Put it back", async () =>
            {
                if (await SendAsync(new IpcRequest { Command = IpcCommands.UndoParentAccount, Password = password.Text }, "Changing…") is null) return;
                Done = $"{Children} {(_info.Children.Count > 1 ? "are administrators" : "is an administrator")} again, from the next sign-in.";
                DialogResult = DialogResult.OK;
            },
            Text($"{Children} will be able to change Windows’ settings and install programs again, from the next sign-in. Your account {Words.Theirs(_info.Name)} stays on the PC."),
            Theme.Label($"Password of {Words.Theirs(_info.Name)}", Theme.BodyBold), password);
    }

    private void ShowError(string error)
    {
        _error.Text = error;
        Fit();
    }

    /// <returns>Null when it failed, which it has said.</returns>
    private async Task<IpcResponse?> SendAsync(IpcRequest request, string? busy)
    {
        _go.SetBusy(busy);
        var reply = await _send(request);
        if (IsDisposed) return null;
        _go.SetBusy(null);
        if (reply.ParentAccount is { } info && reply.Ok && info.Name is not null) _info = info;
        if (reply.Ok) return reply;
        ShowError(reply.Error ?? "That didn’t work. Try again.");
        return null;
    }
}
