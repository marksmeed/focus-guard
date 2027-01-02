using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using TrayShots;

namespace FocusGuard.Setup; // Setup's own namespace, as this stands in for its Program.

/// <summary>
/// SetupShots.exe &lt;folder&gt; [percent]: saves a picture of every page of Setup. It installs nothing. Fails when something is cut off
/// or covers something else, or when Windows didn't start it at the scaling asked for (see tests/e2e/scaled.ps1).
/// </summary>
internal static class Program
{
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;

    public static string ExecutablePath => Process.GetCurrentProcess().MainModule!.FileName;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var folder = Directory.CreateDirectory(args[0]).FullName;
        Fit.SpeakAsAsked();
        if (!Fit.RightScaling(args.ElementAtOrDefault(1))) return 1;
        var faults = 0;
        using var form = new SetupForm();
        var show = typeof(SetupForm).GetMethod("ShowPage", Inside)!;
        T Field<T>(string name) => (T)typeof(SetupForm).GetField(name, Inside)!.GetValue(form);
        void Set(string name, object? value) => typeof(SetupForm).GetField(name, Inside)!.SetValue(form, value);
        void Shot(string name, string page)
        {
            show.Invoke(form, new[] { Enum.Parse(show.GetParameters()[0].ParameterType, page) });
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
            var file = Path.Combine(folder, name + ".png");
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"SHOT {name} {Convert.ToBase64String(File.ReadAllBytes(file))}");
            faults += Fit.Check(name, form);
        }

        form.Show();
        // A first install.
        Set("_state", PcState.Fresh);
        Shot("setup-welcome", "Welcome");
        Shot("setup-account", "Account");
        Field<PinBox>("_typedName").Visible = true;
        Shot("setup-account-typed", "Account");
        Field<PinBox>("_pin").Text = Field<PinBox>("_pin2").Text = "4821";
        Field<PinBox>("_email").Text = "parent@example.com";
        Shot("setup-pin", "Pin");
        Shot("setup-learning", "Learn");
        Shot("setup-programs", "Names");
        Shot("setup-websites", "Websites");
        Shot("setup-ready", "Ready");
        Shot("setup-installing", "Working");
        Shot("setup-phone", "Phone");
        // While the parent scans it. Not a real code.
        var random = new Random(4);
        var rows = Enumerable.Range(0, 45).Select(_ => string.Concat(Enumerable.Range(0, 45).Select(_ => random.Next(2)))).ToArray();
        Field<QrBox>("_qr").Show(rows);
        Field<FlatButton>("_showCode").Visible = false;
        Field<Label>("_codeNote").Text = "The code works once, until 10:45. Whoever scans it can control FocusCollie on this PC.";
        Shot("setup-phone-code", "Phone");
        Set("_phoneName", "Alexandrina-Maximiliana’s iPhone");
        Shot("setup-phone-connected", "Phone");
        Set("_working", new List<Watcher.Line>
        {
            new("closed", "Games are closed now", "They open at 16:00 today. You can change the times in the Parent panel."),
            new("open", "Video and social apps are open", "They close at 19:30 today."),
            new("checking", "Checking the programs on this PC", "It takes about a week. You’re told when it has finished, and what it needs from you."),
            new("phone", "Requests come to your phone", "Alexandrina-Maximiliana’s iPhone gets an alert when your child asks for more time."),
        });
        Shot("setup-done", "Finished");
        // Something went wrong, FocusGuard is there already, and it was there before.
        Set("_resultText", "The program files couldn’t be copied, because another program is using them. Restart the PC, then run Setup again. Nothing was changed.");
        Set("_failed", true);
        Shot("setup-failed", "Finished");
        Set("_failed", false);
        Set("_state", PcState.Installed);
        Set("_resultText", "FocusCollie is up to date. Your settings are as they were.");
        Shot("setup-again", "Welcome");
        Shot("setup-again-pin", "Pin");
        Shot("setup-again-updating", "Working");
        Shot("setup-again-done", "Finished");
        Field<ChoiceCard>("_doRemove").Selected = true;
        Set("_notDeleted", true);
        Set("_resultText", SetupForm.Removed(new() { Installer.InstallDir, Installer.DataDir }, settingsLeft: true, keep: false));
        Shot("setup-removed-left", "Finished");
        Set("_parentAccount", true);
        Field<System.Windows.Forms.CheckBox>("_restoreAccounts").Visible = Field<System.Windows.Forms.CheckBox>("_keepSettings").Visible = true;
        Shot("setup-remove-account", "Welcome");
        Field<System.Windows.Forms.CheckBox>("_restoreAccounts").Visible = Field<System.Windows.Forms.CheckBox>("_keepSettings").Visible = false;
        Set("_parentAccount", false);
        Field<ChoiceCard>("_doRemove").Selected = false;
        Set("_notDeleted", false);
        Set("_state", PcState.SettingsKept);
        Shot("setup-kept", "Welcome");
        Shot("setup-kept-pin", "Pin");
        return faults == 0 ? 0 : 1;
    }
}
