namespace FocusGuard.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // One tray icon per signed-in user.
        using var mutex = new Mutex(true, @"Local\FocusGuardTray", out var first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext());
    }
}
