namespace FocusGuard.Core;

/// <summary>Creating, changing and removing app groups, and moving older configs over to them.</summary>
public static class AppGroups
{
    private static readonly List<DayOfWeek> Weekdays = new() { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
    private static readonly List<DayOfWeek> Weekend = new() { DayOfWeek.Saturday, DayOfWeek.Sunday };

    /// <summary>After school on weekdays (16:00–19:30) and daytime at weekends (09:00–20:00).</summary>
    public static List<ScheduleWindow> StarterSchedule() => new()
    {
        new() { Days = Weekdays.ToList(), Start = new TimeOnly(16, 0), End = new TimeOnly(19, 30) },
        new() { Days = Weekend.ToList(), Start = new TimeOnly(9, 0), End = new TimeOnly(20, 0) },
    };

    /// <summary>
    /// Makes sure the config has app groups and every "At set times" rule points at one. A config with no groups
    /// gets Games, Videos and Social; apps already at set times go into Games with the times they had, so nothing
    /// changes for the child until the parent edits it. Returns the same instance when nothing needed doing.
    /// </summary>
    public static LimiterConfig Ensure(LimiterConfig config)
    {
        var groups = config.Groups;
        var changed = false;
        if (groups.Count == 0)
        {
            var existing = config.Rules.FirstOrDefault(r => r.Group == Group.Scheduled && r.GroupId is null && r.Schedule.Count > 0)?.Schedule;
            groups = new List<AppGroup>
            {
                new() { Id = "games", Name = "Games", Schedule = existing?.ToList() ?? StarterSchedule() },
                new() { Id = "videos", Name = "Videos", Schedule = StarterSchedule() },
                new() { Id = "social", Name = "Social", Schedule = StarterSchedule() },
            };
            changed = true;
        }

        var first = groups[0].Id;
        var rules = config.Rules.Select(r =>
        {
            if (r.Group != Group.Scheduled)
                return r.GroupId is null ? r : r with { GroupId = null };
            if (r.GroupId is { } id && groups.Any(g => g.Id == id)) return r;
            return r with { GroupId = first };
        }).ToList();
        if (!changed && rules.SequenceEqual(config.Rules)) return config;
        return config with { Groups = groups, Rules = rules };
    }

    /// <summary>Adds a group (empty id) or changes one. Returns the new config and the group's id.</summary>
    public static (LimiterConfig Config, string Id) Save(LimiterConfig config, AppGroup group)
    {
        config = Ensure(config);
        var name = group.Name.Trim();
        if (name.Length == 0) throw new ArgumentException("Give the group a name.");
        if (name.Length > 40) throw new ArgumentException("Keep the name under 40 letters.");
        if (config.Groups.Any(g => g.Id != group.Id && string.Equals(g.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            throw new ArgumentException("There is already a group with that name.");
        if (group.Schedule.Any(w => w.Days.Count == 0)) throw new ArgumentException("Each time needs at least one day.");
        if (group.DailyLimitMinutes is < 0 or > 24 * 60) throw new ArgumentException("Choose a daily limit between 0 and 24 hours.");

        var groups = config.Groups.ToList();
        var index = string.IsNullOrEmpty(group.Id) ? -1 : groups.FindIndex(g => g.Id == group.Id);
        string id;
        if (index >= 0)
        {
            id = group.Id;
            groups[index] = group with { Name = name };
        }
        else
        {
            var baseId = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            if (baseId.Length == 0) baseId = "group";
            id = baseId;
            for (var n = 2; groups.Any(g => g.Id == id); n++) id = $"{baseId}-{n}";
            groups.Add(group with { Id = id, Name = name });
        }
        return (config with { Groups = groups }, id);
    }

    /// <summary>Removes a group. Its apps become Blocked, the safe choice, and the parent can sort them again.</summary>
    public static LimiterConfig Delete(LimiterConfig config, string id)
    {
        config = Ensure(config);
        if (config.Groups.All(g => g.Id != id)) throw new ArgumentException("That group no longer exists.");
        if (config.Groups.Count == 1) throw new ArgumentException("Keep at least one group. Rename it instead.");
        var rules = config.Rules.Select(r => r.GroupId == id ? r with { Group = Group.Blocked, GroupId = null } : r).ToList();
        return config with { Groups = config.Groups.Where(g => g.Id != id).ToList(), Rules = rules };
    }
}
