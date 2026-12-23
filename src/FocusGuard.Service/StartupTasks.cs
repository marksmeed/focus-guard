using System.Runtime.Versioning;
using System.Security.Principal;
using System.Xml.Linq;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Programs that the Task Scheduler opens for the person using the PC, such as an updater that starts at sign-in or at a
/// set time. They are turned off the way "Disable" in Task Scheduler does it, so nothing is deleted.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StartupTasks
{
    public const string Kind = "Task";

    /// <summary>The tasks that open a program for everyone, or for one account. Windows' own folder isn't looked at.</summary>
    /// <param name="place">An account's SID, or <see cref="StartupItems.Machine"/> for tasks that run for whoever is signed in.</param>
    public static void Add(List<StartupItem> items, string place, Func<string, string> expand, Func<StartupCommand, string> realProgram, Action<Exception> failed)
    {
        foreach (var task in InFolder(Connect().GetFolder("\\"), failed))
        {
            try
            {
                if (ScheduledProgram.Read(XDocument.Parse((string)task.Xml)) is not { } found || PlaceOf(found) != place) continue;
                if (StartupApps.Read($"\"{expand(found.Command).Trim().Trim('"')}\" {found.Arguments}", File.Exists) is { } command)
                    items.Add(new StartupItem(place, Kind, (string)task.Path, realProgram(command)));
            }
            catch (Exception ex)
            {
                failed(ex);
            }
        }
    }

    /// <summary>Whether the task is turned off. False when there is no such task any more.</summary>
    public static bool IsOff(string path) => Find(path) is { } task && !(bool)task.Enabled;

    public static bool Exists(string path) => Find(path) is not null;

    public static void SetOn(string path, bool on)
    {
        if (Find(path) is { } task) task.Enabled = on;
    }

    private static string? PlaceOf(ScheduledProgram task)
    {
        if (task.User is not { } user) return StartupItems.Machine;
        if (user.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return user;
        try { return new NTAccount(user).Translate(typeof(SecurityIdentifier)).Value; }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return null; }
    }

    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("The Task Scheduler isn't there.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    private static dynamic? Find(string path)
    {
        try { return Connect().GetFolder("\\").GetTask(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static List<dynamic> InFolder(dynamic folder, Action<Exception> failed)
    {
        const int withHidden = 1;
        var found = new List<dynamic>();
        try
        {
            foreach (var task in folder.GetTasks(withHidden)) found.Add(task);
            foreach (var inner in folder.GetFolders(0))
                if (!string.Equals((string)inner.Path, @"\Microsoft", StringComparison.OrdinalIgnoreCase)) found.AddRange(InFolder(inner, failed));
        }
        catch (Exception ex)
        {
            failed(ex);
        }
        return found;
    }
}
