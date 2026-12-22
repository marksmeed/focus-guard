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

    public ShutdownAwareLifetime(IHostEnvironment environment, IHostApplicationLifetime application, ILoggerFactory logs,
        IOptions<HostOptions> host, IOptions<WindowsServiceLifetimeOptions> service) : base(environment, application, logs, host, service) { }

    protected override void OnShutdown()
    {
        ShuttingDown = true;
        base.OnShutdown();
    }
}

/// <summary>
/// Calls back when the PC is about to sleep, and when it wakes. Windows waits up to 2 seconds for the call to return,
/// which it wouldn't for a service's ordinary power events. "Shut down" with fast startup counts as sleep here.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PowerWatch : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint Suspend = 0x4, ResumeSuspend = 0x7, ResumeAutomatic = 0x12;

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

    private Subscription _subscription; // Held so that the callback isn't collected while Windows can still call it.
    private IntPtr _handle;

    public PowerWatch(Action sleeping, Action woke, ILogger log)
    {
        _subscription.Callback = (_, type, _) =>
        {
            try
            {
                if (type == Suspend) sleeping();
                else if (type is ResumeSuspend or ResumeAutomatic) woke();
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Could not handle the PC going to sleep or waking"); // Nothing may be thrown into Windows.
            }
            return 0;
        };
        var error = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, ref _subscription, out _handle);
        if (error != 0) log.LogWarning("Windows won't say when the PC sleeps (error {Error})", error);
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) PowerUnregisterSuspendResumeNotification(_handle);
        _handle = IntPtr.Zero;
    }
}
