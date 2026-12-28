using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Looks in Windows' logs for what stopped FocusGuard (see <see cref="WindowsLogs"/>). Can take a few seconds.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsLogReader
{
    private const int MostRead = 200;

    /// <summary>The newest, or null when the logs don't say.</summary>
    /// <param name="online">Whether to look for what keeps FocusGuard from getting online, or for what stops it doing something on the PC. Null for both.</param>
    public static LogFinding? Newest(ILogger log, bool? online = null)
    {
        LogFinding? newest = null;
        foreach (var (_, name, since, events) in WindowsLogs.Places.Where(p => online is null || online == (p.By == StoppedBy.Firewall)))
        {
            try
            {
                using var reader = new EventLogReader(new EventLogQuery(name, PathType.LogName, WindowsLogs.Query(events, since)) { ReverseDirection = true });
                for (var i = 0; i < MostRead && reader.ReadEvent() is { } e; i++)
                {
                    using (e)
                    {
                        if (WindowsLogs.Read(e.ToXml()) is not { } found) continue;
                        if (newest is null || found.At > newest.At) newest = found;
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { log.LogDebug(ex, "Could not read the log {Name}", name); } // Not every Windows has them all.
        }
        return newest;
    }
}
