namespace FocusGuard.Core;

/// <summary>What Setup says at its end: what is closed on this PC now, and what is still being found out. Worked out from the real status.</summary>
public static class FirstLook
{
    /// <param name="Kind">"closed", "open", "blocked", "off", "checking", "ready" or "phone", for its picture.</param>
    public sealed record Line(string Kind, string Title, string Text);

    public static List<Line> For(StatusInfo status, DateTimeOffset now, TimeZoneInfo zone)
    {
        var lines = new List<Line>();
        var child = Child(status);
        var on = child is null ? "" : $" on {Whose(child)} account";
        if (!status.Enabled) lines.Add(new("off", "Blocking is off", "Turn it on in the Parent panel when you’re ready."));
        else if (!status.AppsLookedAt) lines.Add(new("checking", "Looking at the apps on this PC", "This can take a minute."));
        else AddTimes(lines, status, on, zone);
        if (status.Enabled && status.AppsLookedAt) AddTheRest(lines, status);
        if (status.Phones.Count > 0)
        {
            var one = status.Phones.Count == 1;
            lines.Add(new("phone", one ? $"{status.Phones[0].Name} is connected" : $"{status.Phones.Count} phones are connected",
                !status.Phones.Any(p => p.Alerts) ? "Turn on alerts in the app to hear when FocusCollie needs you."
                    : status.Learning is null ? "You can answer requests and give extra time from anywhere."
                    : $"We’ll send a message to {(one ? "it" : "them")} when FocusCollie is ready."));
        }
        return lines;
    }

    /// <summary>The one person FocusGuard limits, or null when that is everyone or several people.</summary>
    public static string? Child(StatusInfo status) => status.LimitedAccounts is { Count: 1 } one ? one[0] : null;

    public static string Whose(string name) => name.EndsWith('s') ? name + "’" : name + "’s";

    private static void AddTimes(List<Line> lines, StatusInfo status, string on, TimeZoneInfo zone)
    {
        // Only what can really be closed: programs that are never closed are left out.
        var counts = status.Groups.Where(g => !g.AlwaysAllowed)
            .Select(g => (Group: g, Count: status.SeenApps.Count(a => a is { Group: Group.Scheduled, KeptOpen: false, Unchecked: false } && a.GroupId == g.Id)))
            .Where(c => c.Count > 0).ToList();
        var closed = counts.Where(c => status.ClosedNow.Any(n => n.Name == c.Group.Name)).ToList();
        var open = counts.Except(closed).ToList();
        const string change = " You can change these times.";
        if (closed.Count > 0)
        {
            var opens = status.ClosedNow.Where(n => closed.Any(c => c.Group.Name == n.Name)).Select(n => n.OpensAt).Distinct().ToList();
            var until = opens is [{ } at] ? $"Closed until {Clock(at, zone)}" : opens is [null] ? "Closed for the rest of today" : "Closed now";
            lines.Add(new("closed", until + on, Names(closed) + "." + change));
        }
        if (open.Count > 0)
        {
            var next = status.Next is { Opens: false, Homework: false } n && open.All(c => c.Group.Name == n.Name || SameTimes(c.Group, open[0].Group)) ? $"Open until {Clock(n.At, zone)}" : "Open now";
            lines.Add(new("open", next + on, $"{Names(open)}, {(open.Sum(c => c.Count) == 1 ? "which closes" : "which close")} outside {(open.Sum(c => c.Count) == 1 ? "its" : "their")} set times.{(closed.Count == 0 ? change : "")}"));
        }
        var blocked = status.SeenApps.Count(a => a is { RuleId: not null, Group: Group.Blocked, KeptOpen: false });
        if (blocked > 0) lines.Add(new("blocked", "Blocked all the time" + on, blocked == 1 ? "1 app." : $"{blocked} apps."));
        if (lines.Count == 0) lines.Add(new("open", "No games or video apps found yet", "Any that FocusCollie recognises will only open at their set times."));
    }

    private static void AddTheRest(List<Line> lines, StatusInfo status)
    {
        if (status.Learning is not { } learning)
        {
            if (status.DefaultGroup == Group.Blocked) lines.Add(new("checking", "Apps FocusCollie doesn’t know", "The ones running now stay open until you sort them. Others are closed."));
            return;
        }
        if (learning.Checking is not { } checking)
            lines.Add(new("checking", "Still checking the other apps", "They stay open while we do. We’ll tell you when it’s done."));
        else if (checking > 0)
            lines.Add(new("checking", checking == 1 ? "Still checking 1 other app" : $"Still checking {checking} other apps",
                $"{(checking == 1 ? "It stays open while we find out what it does." : "They stay open while we find out what they do.")} It usually takes less than an hour, and we’ll tell you when it’s done."));
        else if (learning.NeedYou > 0)
            lines.Add(new("ready", learning.NeedYou == 1 ? "1 suggestion is ready for you" : $"{learning.NeedYou} suggestions are ready for you",
                "They’re on the Apps page of the Parent panel. Those apps stay open until you decide."));
        else lines.Add(new("ready", "Other apps stay open", "We’ll tell you when you can start blocking the ones you haven’t chosen."));
    }

    private static bool SameTimes(AppGroup a, AppGroup b) =>
        a.Schedule.Count == b.Schedule.Count && a.Schedule.Zip(b.Schedule).All(p => p.First.Start == p.Second.Start && p.First.End == p.Second.End && p.First.Days.SequenceEqual(p.Second.Days));

    /// <summary>"6 games and 3 video apps".</summary>
    private static string Names(List<(AppGroup Group, int Count)> counts) => ModeLine.List(counts.Select(c => $"{c.Count} " + (c.Group.Id switch
    {
        "games" => c.Count == 1 ? "game" : "games",
        "videos" => c.Count == 1 ? "video app" : "video apps",
        "social" => c.Count == 1 ? "social app" : "social apps",
        _ => $"{c.Group.Name} {(c.Count == 1 ? "app" : "apps")}",
    })).ToList());

    private static string Clock(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone) is var local && local.TimeOfDay == TimeSpan.Zero ? "midnight" : local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The example of what the child sees: a real app that is limited on this PC, or else a well-known game. Nothing is closed for it.</summary>
    public static NoticeItem Example(StatusInfo? status)
    {
        var app = status?.SeenApps.Where(a => a is { Group: Group.Scheduled, KeptOpen: false, Unchecked: false, GroupId: "games" }).OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault();
        var group = status?.Groups.FirstOrDefault(g => g.Id == "games")?.Name ?? "Games";
        return new NoticeItem("example", app?.DisplayName ?? "Minecraft", NoticeKind.Closed, $"Outside {group} time") { NextAllowedAt = status?.ClosedNow.FirstOrDefault(c => c.Name == group)?.OpensAt };
    }
}
