using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;

namespace FocusGuard.Service;

/// <summary>Notes that Windows is shutting down, which looks the same to the rest of the service as being stopped by hand.</summary>
[SupportedOSPlatform("windows")]
public sealed class ShutdownAwareLifetime : WindowsServiceLifetime
{
    public static volatile bool ShuttingDown;
    /// <summary>
    /// Called as soon as Windows says so. The rest of the service is stopped part by part after this, while Windows is
    /// already taking the network down.
    /// </summary>
    public static event Action? Stopping;

    public ShutdownAwareLifetime(IHostEnvironment environment, IHostApplicationLifetime application, ILoggerFactory logs,
        IOptions<HostOptions> host, IOptions<WindowsServiceLifetimeOptions> service) : base(environment, application, logs, host, service) { }

    protected override void OnShutdown()
    {
        ShuttingDown = true;
        Stopping?.Invoke();
        base.OnShutdown();
    }
}

/// <summary>
/// Calls back when someone or something has asked Windows to restart or turn off. That is some seconds before Windows
/// tells services, and the network still works. With fast startup services aren't told at all. Windows only says this on a PC that
/// came on in full, not through fast startup or hibernation: then a signed-in person's tray does (<see cref="Core.IpcCommands.TurningOff"/>).
/// Also calls back when it is called off.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShutdownWatch
{
    /// <returns>Dispose it to stop. Null if Windows won't say.</returns>
    public static IDisposable? Start(Action asked, Action calledOff, ILogger log)
    {
        EventLogWatcher? watcher = null;
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='User32'] and (EventID=1074 or EventID=1075)]]"));
            watcher.EventRecordWritten += (_, e) =>
            {
                try
                {
                    using var record = e.EventRecord;
                    if (record?.Id == 1074) asked();
                    else if (record?.Id == 1075) calledOff();
                }
                catch (Exception ex) { log.LogWarning(ex, "Could not handle Windows being asked to turn off"); }
            };
            watcher.Enabled = true;
            return watcher;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Windows won't say when it is asked to turn off");
            watcher?.Dispose();
            return null;
        }
    }
}

/// <summary>
/// Calls back when the PC is about to sleep, and when it wakes. Windows waits up to 2 seconds for the call to return,
/// which it wouldn't for a service's ordinary power events. "Shut down" with fast startup counts as sleep here.
/// Also calls back when the screen turns on or off, and once at the start with how it is.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PowerWatch : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint Suspend = 0x4, ResumeSuspend = 0x7, ResumeAutomatic = 0x12, SettingChanged = 0x8013;
    private static readonly Guid ScreenState = new("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint Callback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription
    {
        public Callback Callback;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription recipient, out IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags, ref Subscription recipient, out IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(IntPtr handle);

    private Subscription _subscription; // Held so that the callback isn't collected while Windows can still call it.
    private IntPtr _handle, _screen;

    public PowerWatch(Action sleeping, Action woke, Action<bool> screen, ILogger log)
    {
        _subscription.Callback = (_, type, setting) =>
        {
            try
            {
                if (type == Suspend) sleeping();
                else if (type is ResumeSuspend or ResumeAutomatic) woke();
                // The setting's id (16 bytes), the length of its value (4) and the value: 0 off, 1 on, 2 dimmed.
                else if (type == SettingChanged && setting != IntPtr.Zero && Marshal.PtrToStructure<Guid>(setting) == ScreenState)
                    screen(Marshal.ReadInt32(setting, 20) != 0);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Could not handle the PC going to sleep or waking"); // Nothing may be thrown into Windows.
            }
            return 0;
        };
        var error = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, ref _subscription, out _handle);
        if (error != 0) log.LogWarning("Windows won't say when the PC sleeps (error {Error})", error);
        error = PowerSettingRegisterNotification(ScreenState, DeviceNotifyCallback, ref _subscription, out _screen);
        if (error != 0) log.LogWarning("Windows won't say when the screen turns on (error {Error})", error);
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) PowerUnregisterSuspendResumeNotification(_handle);
        if (_screen != IntPtr.Zero) PowerSettingUnregisterNotification(_screen);
        _handle = _screen = IntPtr.Zero;
    }
}
