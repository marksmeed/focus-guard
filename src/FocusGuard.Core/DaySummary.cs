namespace FocusGuard.Core;

/// <summary>One app group on the child's page.</summary>
/// <param name="When">"Open until 17:00", "Closed until 18:00", "Used up for today" and so on.</param>
/// <param name="LeftMinutes">Today's time left, or null when the group has no daily limit.</param>
public sealed record DayGroup(string Id, string Name, bool Open, string When, int? LeftMinutes, int? LimitMinutes);

/// <summary>Something that changes later today.</summary>
/// <param name="At">"17:00", in the time zone the rules go by, which may not be the one Windows is set to.</param>
public sealed record DayChange(string At, string Text);

/// <summary>
/// What the page behind the icon by the clock shows. Anyone at the PC can open it, so it leaves out everything that could help
/// a child get round the rules: blocked and unsorted apps, what learning mode leaves open, phones, and whether
/// FocusGuard is updating, paused or has a problem.
/// </summary>
public sealed record DaySummary
{
    /// <summary>"Normal", "FreeTime", "HomeworkMode", "Learning" or "Off".</summary>
    public string Kind { get; init; } = "Normal";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public List<DayGroup> Groups { get; init; } = new();
    /// <summary>Websites with a limit of their own today.</summary>
    public List<SiteLimitToday> Websites { get; init; } = new();
    /// <summary>Extra time for revision. Null while a parent has no rewards on.</summary>
    public RewardCard? Reward { get; init; }
    public string? Note { get; init; }
    public List<DayChange> Coming { get; init; } = new();
    /// <summary>What a parent can see, said openly.</summary>
    public string ParentSees { get; init; } = "";

    public static DaySummary For(LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var engine = new RuleEngine(config, state, zone);
        var sees = ModeLine.List(new[] { config.SiteHistoryOn ? "which websites you visit" : null, config.SearchWordsOn ? "what you search for" : null, "which apps are on this PC", "which apps were closed", "what you ask for" }.OfType<string>().ToList());
        var page = new DaySummary { ParentSees = $"Your parent can see {sees}." };
        if (!config.Enabled) return page with { Kind = "Off", Title = "No set times right now", Detail = "Apps aren’t being closed at the moment." };

        var groups = config.Groups.Where(g => !g.AlwaysAllowed).ToList();
        var midnight = Local(TimeZoneInfo.ConvertTime(now, zone).Date.AddDays(1), zone);
        var changes = Moments(config, state, now, midnight, zone);
        // The group's own times, whatever its apps have been given one by one.
        Decision Judge(AppGroup g, DateTimeOffset at) => engine.Evaluate(new Rule { Id = "*group*" + g.Id, Name = g.Name, Group = Group.Scheduled, GroupId = g.Id }, at);
        bool IsOpen(AppGroup g, DateTimeOffset at) => Judge(g, at).Allowed;
        var mode = engine.ActiveMode(now);
        var holiday = SpecialDays.On(config, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));

        page = page with
        {
            Groups = groups.Select(g => Describe(g, now)).ToList(),
            Coming = Coming(),
            Websites = config.WebsitesOn ? SiteLimits.Today(config, engine, now).Where(l => l.LimitMinutes is not null).ToList() : new(),
            Reward = Rewards.Card(config, state, engine, now, t => Time(t, now, zone)),
            Note = mode?.Kind == OverrideKind.FreeTime && (groups.Any(g => engine.LimitToday(g, now) is not null) || (config.WebsitesOn && config.SiteLimits.Any(l => engine.LimitToday(l, now) is not null))) ? "Free time doesn’t use up your time for today." : null,
        };
        var open = groups.Where(g => IsOpen(g, now)).Select(g => g.Name).ToList();
        var usual = groups.Count == 0 ? "Your parent decides which apps are open."
            : open.Count == 0 ? "Nothing with set times is open right now." : $"Open right now: {ModeLine.List(open)}.";
        if (mode?.Kind == OverrideKind.FreeTime)
            return page with
            {
                Kind = "FreeTime", Title = $"Free time until {Time(mode.Until, now, zone)}",
                Detail = "A parent has opened all your apps." + (config.WebsitesOn && SiteListGroups.All.Any(g => g.Serious && SiteListGroups.ChoiceFor(config, g).Group == Group.Blocked)
                    ? " Some websites, such as gambling, stay blocked." : ""),
            };
        if (mode?.Kind == OverrideKind.HomeworkMode)
            return page with { Kind = "HomeworkMode", Title = $"Homework mode until {Time(mode.Until, now, zone)}", Detail = "Only what you need for homework works until then." };
        if (config.Learning is not null)
            return page with
            {
                Kind = "Learning", Title = "Getting to know this PC",
                Detail = "FocusCollie is new here and still learning." + (holiday is not null
                    ? $" Today: {holiday.Name}." + (groups.Count == 0 ? "" : " Your weekend times apply.")
                    : groups.Count == 0 ? "" : " Your set times already count."),
            };
        return holiday is null ? page with { Title = "Your usual times", Detail = usual }
            : page with { Title = holiday.Name, Detail = "Your weekend times apply today. " + usual };

        DayGroup Describe(AppGroup g, DateTimeOffset at)
        {
            var limit = engine.LimitToday(g, at);
            int? left = limit is { } most ? Math.Max(0, (most * 60 - engine.UsedSeconds(g.Id, at) + 59) / 60) : null;
            var isOpen = IsOpen(g, at);
            var next = changes.Where(t => IsOpen(g, t) != isOpen).Cast<DateTimeOffset?>().FirstOrDefault();
            var when = isOpen ? next is { } closes ? $"Open until {Time(closes, now, zone)}" : "Open today"
                : next is { } opens ? $"Closed until {Time(opens, now, zone)}" : left == 0 ? "Used up for today" : "Closed for today";
            return new DayGroup(g.Id, g.Name, isOpen, when, left, limit);
        }

        List<DayChange> Coming()
        {
            var list = new List<DayChange>();
            var before = now;
            foreach (var at in changes)
            {
                var parts = new List<string>();
                var was = engine.ActiveMode(before)?.Kind;
                var becomes = engine.ActiveMode(at)?.Kind;
                if (was != becomes && was == OverrideKind.FreeTime) parts.Add("Free time ends");
                if (was != becomes && becomes == OverrideKind.HomeworkMode) parts.Add("Homework mode starts");
                var opening = groups.Where(g => !IsOpen(g, before) && IsOpen(g, at)).Select(g => g.Name).ToList();
                // Homework mode closes them all, so it says enough by itself.
                var closing = becomes == OverrideKind.HomeworkMode && was != becomes ? new() : groups.Where(g => IsOpen(g, before) && !IsOpen(g, at)).ToList();
                if (opening.Count > 0) parts.Add(Does(opening, "open"));
                else if (was != becomes && was == OverrideKind.HomeworkMode && parts.Count == 0) parts.Add("Homework mode ends");
                var forToday = closing.Where(g => !changes.Any(t => t > at && IsOpen(g, t))).Select(g => g.Name).ToList();
                var forNow = closing.Select(g => g.Name).Except(forToday).ToList();
                if (forNow.Count > 0) parts.Add(Does(forNow, "close"));
                if (forToday.Count > 0) parts.Add(Does(forToday, "close") + " for today");
                // The child knows about these: a parent gave the time after being asked, or in front of them.
                parts.AddRange(state.Overrides.Where(o => o.Kind == OverrideKind.UnlockItem && o.Until == at && o.RuleId != PcHours.RuleId)
                    .Select(o => $"Extra time for {config.Rules.FirstOrDefault(r => r.Id == o.RuleId)?.Name ?? Rewards.NameOf(config.Groups, o.RuleId) ?? "something else"} ends").Distinct());
                var locks = engine.PcAllowed(before) && !engine.PcAllowed(at);
                if (locks) parts = new() { "This account locks" + (engine.PcOpensAt(at) is { } back ? $" until {Time(back, now, zone)}" : "") };
                if (parts.Count > 0) list.Add(new DayChange(Time(at, now, zone), string.Join(". ", parts)));
                before = at;
                if (locks) break; // Nothing after this can be used.
            }
            return list;
        }
    }

    /// <summary>"Games close", "Social closes" or "Games and Social close".</summary>
    private static string Does(IReadOnlyList<string> names, string what) =>
        $"{ModeLine.List(names)} {what}{(names.Count == 1 && !names[0].EndsWith('s') ? "s" : "")}";

    /// <summary>Every moment left today when something could change, in order.</summary>
    private static List<DateTimeOffset> Moments(LimiterConfig config, LimiterState state, DateTimeOffset now, DateTimeOffset midnight, TimeZoneInfo zone)
    {
        var date = TimeZoneInfo.ConvertTime(now, zone).Date;
        var windows = config.Groups.SelectMany(g => g.Schedule).Concat(config.Homework?.Schedule ?? new()).Concat(config.PcHours?.Schedule ?? new());
        return windows.SelectMany(w => new[] { w.Start, w.End }).Distinct().Select(t => Local(date + t.ToTimeSpan(), zone))
            .Concat(state.Overrides.Select(o => o.Until))
            .Concat(state.HomeworkEndedUntil is { } ended ? new[] { ended } : Array.Empty<DateTimeOffset>())
            .Where(t => t > now && t < midnight).Distinct().Order().ToList();
    }

    private static DateTimeOffset Local(DateTime at, TimeZoneInfo zone) => new(at, zone.GetUtcOffset(at));

    private static string Time(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (then, today) = (TimeZoneInfo.ConvertTime(at, zone), TimeZoneInfo.ConvertTime(now, zone).Date);
        if (then.TimeOfDay == TimeSpan.Zero && then.Date == today.AddDays(1)) return "midnight";
        var time = then.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return then.Date == today || (then.Date == today.AddDays(1) && then.Hour < 12) ? time
            : then.Date == today.AddDays(1) ? $"{time} tomorrow" : $"{time} on {then.ToString("dddd", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))}";
    }
}
