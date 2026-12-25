using System.Runtime.Versioning;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>Looks every 10 minutes which antivirus is on the PC, and tells the parent when one comes or goes (see <see cref="Antivirus"/>).</summary>
[SupportedOSPlatform("windows")]
public sealed class AntivirusService : BackgroundService
{
    private const string ServicesPath = @"SYSTEM\CurrentControlSet\Services";
    /// <summary>In a service's Type: it is a program, not a driver.</summary>
    private const int OwnProcess = 0x10, SharedProcess = 0x20;

    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(1), Between = TimeSpan.FromMinutes(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<AntivirusService> _log;

    public AntivirusService(LimiterRuntime runtime, ILogger<AntivirusService> log)
    {
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = FirstLook;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(wait, stoppingToken); }
            catch (OperationCanceledException) { return; }
            wait = Between;
            try
            {
                var (found, unsure) = await Task.Run(Look, stoppingToken);
                _runtime.AntivirusSeen(found, unsure, TrustedClock.Now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Could not look for antivirus"); }
        }
    }

    public static (HashSet<string> Found, HashSet<string> Unsure) Look() => Antivirus.Look(ServicePrograms(), ProgramFiles.Folders, Publisher);

    /// <summary>Reads it afresh when there was no answer, because that is otherwise remembered until the file changes.</summary>
    private static string? Publisher(string path)
    {
        if (ProgramFiles.Publisher(path) is { } known) return known;
        try { return NativeMethods.TrustedPublisher(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>The programs behind this PC's services, leaving out any whose file has gone.</summary>
    private static List<string> ServicePrograms()
    {
        using var services = Registry.LocalMachine.OpenSubKey(ServicesPath) ?? throw new IOException("Windows' list of services can't be read.");
        var programs = new List<string>();
        foreach (var name in services.GetSubKeyNames())
        {
            try
            {
                using var service = services.OpenSubKey(name);
                if (service?.GetValue("Type") is not int type || (type & (OwnProcess | SharedProcess)) == 0) continue;
                // Windows fills in names such as %ProgramFiles% when it reads the value.
                if (service.GetValue("ImagePath") is string command && StartupApps.Read(command, p => !ProgramFiles.IsGone(p)) is { } found) programs.Add(found.Program);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* One that can't be read. */ }
        }
        return programs;
    }
}
