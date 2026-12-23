namespace FocusGuard.Core;

/// <summary>When homework mode runs by itself each week. Between these times it can still be started by hand.</summary>
public sealed record HomeworkTimes
{
    /// <summary>Off until a parent has set the times.</summary>
    public bool On { get; init; }

    public List<ScheduleWindow> Schedule { get; init; } = new();

    /// <summary>What the parent sees before choosing their own: Monday to Friday, 4 to 6 in the afternoon, off.</summary>
    public static HomeworkTimes Starter => new()
    {
        Schedule = new() { new() { Days = new() { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }, Start = new(16, 0), End = new(18, 0) } },
    };

    /// <summary>Puts new times in the settings.</summary>
    public static LimiterConfig Save(LimiterConfig config, HomeworkTimes times)
    {
        if (times.Schedule.Any(w => w.Days.Count == 0)) throw new ArgumentException("Each time needs at least one day.");
        if (times.On && times.Schedule.Count == 0) throw new ArgumentException("Paint at least one homework time, or turn the set times off.");
        return config with { Homework = times };
    }
}

/// <summary>Choosing what works in homework mode. What each thing is at other times never changes here.</summary>
public static class HomeworkRules
{
    /// <summary>Whether something with this rule works in homework mode: its own choice, or else its group's.</summary>
    public static bool Works(LimiterConfig config, Rule rule) => Works(config, rule.AllowInHomework, rule.Group, rule.GroupId);

    public static bool Works(LimiterConfig config, bool? own, Group group, string? groupId) =>
        own ?? (group == Group.Always || (group == Group.Scheduled && config.Groups.Any(g => g.Id == groupId && g.InHomework)));

    /// <summary>Keeps no choice of its own when that is what the group says anyway, so it follows the group from then on.</summary>
    private static bool? Choice(LimiterConfig config, bool allow, Group group, string? groupId) =>
        Works(config, null, group, groupId) == allow ? null : allow;

    /// <summary>One program. If a broader rule covers it, it gets a rule of its own, in the same group as before.</summary>
    /// <param name="current">The rule it matches now, or null when it is on no list.</param>
    /// <param name="file">Who made the program and its fingerprint, needed for one on no list while FocusGuard is learning.</param>
    public static LimiterConfig SetApp(LimiterConfig config, string exePath, Rule? current, bool allow, string? displayName = null, AppInfo? file = null)
    {
        config = AppGroups.Ensure(config);
        if (current is null && file is not null && config.UnlistedGroup != config.DefaultGroup && new RuleEngine(config, new LimiterState()).GroupForPath(null, exePath) == Group.Always)
        {
            // Only left open because FocusGuard is learning: it stays marked as waiting for the parent to sort it. This
            // isn't the check of the running programs, so that one is still due.
            var (marked, names) = RunningScan.LeaveOpen(config, new[] { new FoundProgram(exePath, displayName, file.Publisher, file.Sha256) });
            if (names.Count > 0) config = marked with { ProgramsChecked = config.ProgramsChecked };
        }
        if (RuleEditor.OwnRule(config.Rules, exePath) is null)
        {
            // What it does now, which for another browser is blocked even where apps on no list are allowed.
            var group = current?.Group ?? new RuleEngine(config with { Learning = null, CheckFirst = false }, new LimiterState()).GroupForPath(null, exePath);
            config = RuleEditor.SetAppGroup(config, exePath, group, displayName, current?.GroupId);
        }
        return SetRule(config, RuleEditor.OwnRule(config.Rules, exePath)?.Id, allow);
    }

    /// <summary>A single app, website or ready-made website group has a choice of its own, so the groups don't say it all.</summary>
    public static bool HasChoices(LimiterConfig config) =>
        config.Rules.Any(r => r.AllowInHomework is not null) || config.SiteLists.Any(c => c.AllowInHomework is not null);

    /// <summary>Everything one rule covers.</summary>
    public static LimiterConfig SetRule(LimiterConfig config, string? ruleId, bool allow)
    {
        if (config.Rules.All(r => r.Id != ruleId)) throw new ArgumentException("That is no longer on the list.");
        return config with { Rules = config.Rules.Select(r => r.Id == ruleId ? r with { AllowInHomework = Choice(config, allow, r.Group, r.GroupId), FollowsAiHelpers = false } : r).ToList() };
    }

    /// <summary>A website, or a ready-made group of them ("group:school"). A website on no list gets a rule, in the group it was in.</summary>
    public static LimiterConfig SetSite(LimiterConfig config, string? address, bool allow, SiteLists? lists = null)
    {
        config = AppGroups.Ensure(config);
        if (SiteListGroups.FromId(address) is { } list)
        {
            if (list.Serious && allow) throw new ArgumentException($"{list.Name} websites can't be allowed for homework as a group. Add the one website instead.");
            var choice = SiteListGroups.ChoiceFor(config, list);
            choice = choice with { AllowInHomework = Choice(config, allow, choice.Group, choice.GroupId) };
            return config with { SiteLists = config.SiteLists.Where(c => c.Id != list.Id).Append(choice).ToList() };
        }
        if (SiteRules.Find(config, address) is not { } rule)
        {
            var host = SiteNames.ToAdd(address) ?? throw new ArgumentException("That doesn't look like a website. Try something like example.com.");
            var listed = new RuleEngine(config, new LimiterState(), lists: lists).ListGroupOf(host) is { } g ? SiteListGroups.ChoiceFor(config, g) : null;
            config = SiteRules.Set(config, address, listed?.Group ?? config.SiteDefaultGroup, listed?.GroupId);
            rule = SiteRules.Find(config, address)!;
        }
        return SetRule(config, rule.Id, allow);
    }

    /// <summary>A whole app group, such as Videos.</summary>
    public static LimiterConfig SetGroup(LimiterConfig config, string? groupId, bool allow)
    {
        if (config.Groups.All(g => g.Id != groupId)) throw new ArgumentException("That group no longer exists.");
        return config with { Groups = config.Groups.Select(g => g.Id == groupId ? g with { AllowInHomework = allow } : g).ToList() };
    }
}

/// <summary>One line on the Homework page: something that works in homework mode, or that could be added.</summary>
/// <param name="Id">What to send back: a program's path, a rule's id, a website ("group:school" for a ready-made group) or an app group's id.</param>
/// <param name="Usual">What applies at other times, e.g. "Always allowed" or "Blocked at other times".</param>
public sealed record HomeworkItem(HomeworkKind Kind, string Id, string Name, bool Works, string Usual)
{
    /// <summary>The request that adds it to homework mode or takes it out.</summary>
    public IpcRequest Set(bool allow) => Kind switch
    {
        HomeworkKind.Group => new IpcRequest { Command = IpcCommands.SetHomeworkItem, GroupId = Id, Enabled = allow },
        HomeworkKind.Rule => new IpcRequest { Command = IpcCommands.SetHomeworkItem, RuleId = Id, Enabled = allow },
        HomeworkKind.App => new IpcRequest { Command = IpcCommands.SetHomeworkItem, ExePath = Id, Enabled = allow },
        _ => new IpcRequest { Command = IpcCommands.SetHomeworkItem, Site = Id, Enabled = allow },
    };

    /// <summary>
    /// Everything on this PC that has a place on the Homework page. Things in an app group are left out while they do as
    /// their group does, because the group has a line of its own.
    /// </summary>
    public static List<HomeworkItem> From(StatusInfo s)
    {
        var items = s.Groups.Select(g => new HomeworkItem(HomeworkKind.Group, g.Id, g.Name, g.InHomework, g.AlwaysAllowed ? "Always allowed" : "At its set times")).ToList();
        string Usual(Group group, string? groupId) => group switch
        {
            Group.Always => "Always allowed",
            Group.Scheduled when s.Groups.FirstOrDefault(g => g.Id == groupId) is { } g => g.AlwaysAllowed ? $"{g.Name}, always allowed" : $"{g.Name} times",
            _ => "Blocked at other times",
        };
        bool AsItsGroup(Group group, string? groupId, bool works) => group == Group.Scheduled && s.Groups.FirstOrDefault(g => g.Id == groupId) is { } g && g.InHomework == works;

        // Programs on no list go by the setting for those, unless they are added here.
        var apps = s.SeenApps.Where(a => a.RuleId is not null || a.Group != Group.Always).ToList();
        foreach (var same in apps.GroupBy(a => a.RuleId ?? a.Path, StringComparer.OrdinalIgnoreCase))
        {
            var first = same.First();
            // A program in a group is only on the list by itself while its answer differs from the group's.
            if (AsItsGroup(first.Group, first.GroupId, first.InHomework) && first.InHomework) continue;
            // Office is one rule for several programs: one line, not one each.
            if (first.InHomework && first.RuleId is { } rule && same.Select(a => a.ExeName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                items.Add(new HomeworkItem(HomeworkKind.Rule, rule, first.RuleName ?? first.DisplayName, true, Usual(first.Group, first.GroupId)));
            else
                items.AddRange(same.DistinctBy(a => a.DisplayName).Select(a => new HomeworkItem(HomeworkKind.App, a.Path, a.DisplayName, a.InHomework, Usual(a.Group, a.GroupId))));
        }
        items.AddRange(s.SiteLists.Where(l => l.InHomework || !(SiteListGroups.FromId(l.Id)?.Serious ?? false)).Where(l => !(AsItsGroup(l.Group, l.GroupId, l.InHomework) && l.InHomework))
            .Select(l => new HomeworkItem(HomeworkKind.SiteList, l.Id, l.Name, l.InHomework, Usual(l.Group, l.GroupId))));
        // A website that no rule covers goes by its ready-made group or the setting for the rest, so it is only here to be added.
        items.AddRange(s.Sites.Where(x => x.RuleId is not null || !x.InHomework).Where(x => !(AsItsGroup(x.Group, x.GroupId, x.InHomework) && x.InHomework))
            .Select(x => new HomeworkItem(HomeworkKind.Site, x.Site, x.Name, x.InHomework, Usual(x.Group, x.GroupId))));
        return items;
    }
}

public enum HomeworkKind { Group, App, Rule, SiteList, Site }
