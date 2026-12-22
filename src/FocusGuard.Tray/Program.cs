namespace FocusGuard.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // The service's second way to lock the screen outside the PC's hours.
        if (args is ["--lock"])
        {
            LockWorkStation();
            return;
        }

        // One tray icon per signed-in user.
        using var mutex = new Mutex(true, @"Local\FocusGuardTray", out var first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool LockWorkStation();
}
