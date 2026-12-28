namespace FocusGuard.Core;

/// <summary>The page of the Parent panel that holds a setting.</summary>
public enum SettingPage { App, Website, GroupTimes, Homework, AccountHours, Phones, WebsiteTime }

/// <summary>Where a parent can change what an Activity entry is about.</summary>
/// <param name="Label">The words for a menu, when there is more than one place.</param>
/// <param name="Target">For an app or a website, the words to look for on its page. For group times, the group's id.</param>
public sealed record SettingPlace(SettingPage Page, string Label, string? Target = null);

/// <summary>Works out which settings an Activity entry leads to, going by how things are set now.</summary>
public static class ActivityPlaces
{
    /// <summary>The places for this entry, the one that caused it first. Empty when there is nothing to change.</summary>
    public static List<SettingPlace> For(ActivityEntry entry, StatusInfo status)
    {
        var places = new List<SettingPlace>();
        var name = entry.ItemName;
        var reason = entry.Detail ?? "";
        switch (entry.Kind)
        {
            case ActivityType.Blocked:
                if (reason.StartsWith(RuleEngine.HomeworkReason, StringComparison.Ordinal)) places.Add(new(SettingPage.Homework, "Change homework mode"));
                else if (entry.IsClosedSite && status.SiteLimits.FirstOrDefault(l => reason.StartsWith(RuleEngine.LimitReason(l.Name), StringComparison.Ordinal)) is { } limit) places.Add(WebsiteTime(limit));
                else if (GroupBehind(entry, status) is { } group) places.Add(Times(group));
                AddItem(app: !entry.IsClosedSite, site: entry.IsClosedSite);
                break;
            case ActivityType.LimitReached:
                if (entry.Site && status.SiteLimits.FirstOrDefault(l => Same(l.Name, name)) is { } site) places.Add(WebsiteTime(site));
                else if (!entry.Site && Named(name) is { } limited) places.Add(Times(limited));
                break;
            case ActivityType.Sorted:
                AddItem(app: true, site: false);
                if (places.Count == 0) AddItem(app: false, site: true); // A website put in a group.
                break;
            case ActivityType.Visited:
                AddItem(app: false, site: true);
                break;
            case ActivityType.Asked or ActivityType.Allowed or ActivityType.Declined when name == PcHours.MoreTime:
            case ActivityType.Locked when reason.StartsWith("Outside", StringComparison.Ordinal): // Not when a parent locked it by hand.
                places.Add(new(SettingPage.AccountHours, "Change the account hours"));
                break;
            case ActivityType.Asked or ActivityType.Allowed or ActivityType.Declined or ActivityType.Setting:
                AddItem(app: true, site: true);
                if (entry.Kind == ActivityType.Setting && places.Count == 0 && Named(name) is { } changed) places.Add(Times(changed));
                break;
            case ActivityType.Phone:
                places.Add(new(SettingPage.Phones, "See the phones"));
                break;
        }
        return places;

        AppGroup? Named(string group) => status.Groups.FirstOrDefault(g => Same(g.Name, group));

        void AddItem(bool app, bool site)
        {
            if (app && status.SeenApps.Any(a => IsApp(a, name))) places.Add(new(SettingPage.App, $"Find {name} on the Apps page", name));
            if (site && status.Sites.Any(s => Same(s.Name, name))) places.Add(new(SettingPage.Website, $"Find {name} on the Websites page", name));
        }
    }

    private static SettingPlace Times(AppGroup group) => new(SettingPage.GroupTimes, $"Change the times and daily limit for {group.Name}", group.Id);

    private static SettingPlace WebsiteTime(SiteLimit limit) => new(SettingPage.WebsiteTime, $"Change the time limit for {limit.Name}", limit.Site);

    /// <summary>
    /// The group whose times or limit closed it. The group it is in now wins, as that is the one that counts next time;
    /// the name in the entry is for something that has since left the lists.
    /// </summary>
    private static AppGroup? GroupBehind(ActivityEntry entry, StatusInfo status)
    {
        var reason = entry.Detail ?? "";
        var named = status.Groups.FirstOrDefault(g => reason.StartsWith(RuleEngine.LimitReason(g.Name), StringComparison.Ordinal) || reason.StartsWith(RuleEngine.TimesReason(g.Name), StringComparison.Ordinal));
        if (named is null) return null;
        var now = entry.IsClosedSite
            ? status.Sites.Where(s => Same(s.Name, entry.ItemName)).Select(s => (s.Group, s.GroupId)).ToList()
            : status.SeenApps.Where(a => IsApp(a, entry.ItemName)).Select(a => (a.Group, a.GroupId)).ToList();
        if (now.Count == 0 || now.Any(i => i.Group == Group.Scheduled && i.GroupId == named.Id)) return named;
        var id = now.FirstOrDefault(i => i.Group == Group.Scheduled).GroupId;
        return status.Groups.FirstOrDefault(g => g.Id == id);
    }

    // An entry has the rule's name or, for an app on no list, its file's.
    private static bool IsApp(SeenApp app, string name) =>
        Same(app.RuleName, name) || Same(app.DisplayName, name) || Same(Path.GetFileNameWithoutExtension(app.ExeName), name);

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
}
