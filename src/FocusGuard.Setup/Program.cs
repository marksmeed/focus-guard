using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace FocusGuard.Setup;

internal static class Program
{
    public static string ExecutablePath => Process.GetCurrentProcess().MainModule!.FileName;

    [STAThread]
    private static void Main()
    {
        // Removing FocusGuard from Settings > Apps runs the copy of Setup inside Program Files\FocusGuard, which
        // couldn't delete its own folder. Run from a temporary copy instead.
        var self = ExecutablePath;
        if (self.StartsWith(Installer.InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var temp = Path.Combine(Path.GetTempPath(), "FocusGuard-Setup.exe");
            File.Copy(self, temp, overwrite: true);
            Process.Start(new ProcessStartInfo(temp) { UseShellExecute = true });
            return;
        }

        Core.Words.Use(Core.Words.Choose(null, System.Globalization.CultureInfo.CurrentUICulture));
        Core.Words.WriteEnglish();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm());
    }
}
