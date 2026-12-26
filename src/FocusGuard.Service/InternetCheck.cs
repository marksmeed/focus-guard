using System.Reflection;

namespace FocusGuard.Service;

/// <summary>Whether Windows itself can get online, which it checks for the icon by the clock.</summary>
internal static class InternetCheck
{
    private static readonly Guid NetworkListManager = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

    /// <summary>False when Windows says it is offline, or doesn't say.</summary>
    public static bool Online(ILogger log)
    {
        if (!OperatingSystem.IsWindows()) return false;
        object? manager = null;
        try
        {
            if (Type.GetTypeFromCLSID(NetworkListManager) is not { } type) return false;
            manager = Activator.CreateInstance(type);
            return type.InvokeMember("IsConnectedToInternet", BindingFlags.GetProperty, null, manager, null) is true;
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Windows didn't say whether this PC is online");
            return false;
        }
        finally
        {
            if (manager is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(manager);
        }
    }
}
