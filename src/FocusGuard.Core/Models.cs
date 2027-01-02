using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>Which of the three groups an app or website belongs to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Group
{
    /// <summary>Allowed at all times, even in homework mode.</summary>
    Always,
    /// <summary>Allowed only inside the configured schedule windows.</summary>
    Scheduled,
    /// <summary>Allowed only while a parent override is active.</summary>
    Blocked,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleKind
{
    App,
    Site,
}

/// <summary>A recurring window of time, e.g. weekdays 18:00 to 19:30.</summary>
public sealed record ScheduleWindow
{
    public List<DayOfWeek> Days { get; init; } = new();

    /// <summary>Local start time, "HH:mm".</summary>
    public TimeOnly Start { get; init; }

    /// <summary>Local end time, "HH:mm". An end at or before the start means the window runs past midnight.</summary>
    public TimeOnly End { get; init; }
}

/// <summary>
/// A named set of apps that share allowed times, e.g. "Games" weekdays 16:00–19:30. Apps in the "At set times" group
/// point at one of these with <see cref="Rule.GroupId"/>.
/// </summary>
public sealed record AppGroup
{
    /// <summary>Stable id, e.g. "games".</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>When the group's apps are allowed.</summary>
    public List<ScheduleWindow> Schedule { get; init; } = new();
    /// <summary>Cap on minutes a day on school days (Monday to Friday), and at weekends too unless <see cref="WeekendLimitMinutes"/> is set. Null means no limit.</summary>
    public int? DailyLimitMinutes { get; init; }
    /// <summary>Cap on minutes a day on Saturday and Sunday. Null means the same as <see cref="DailyLimitMinutes"/>; 0 means no limit at weekends.</summary>
    public int? WeekendLimitMinutes { get; init; }

    /// <summary>The limit in minutes on that day of the week, or null for none.</summary>
    public int? LimitOn(DayOfWeek day) => LimitOn(day, DailyLimitMinutes, WeekendLimitMinutes);

    internal static int? LimitOn(DayOfWeek day, int? schoolDays, int? weekends)
    {
        var minutes = day is DayOfWeek.Saturday or DayOfWeek.Sunday && weekends is { } weekend ? weekend : schoolDays;
        return minutes > 0 ? minutes : null;
    }

    /// <summary>Allowed at any time, in homework mode too. The times and the daily limit are kept, but don't count while this is on.</summary>
    public bool AlwaysAllowed { get; init; }

    /// <summary>Whether the group's apps and websites work in homework mode too, e.g. Videos for learning. Null (groups saved before this) means the same as <see cref="AlwaysAllowed"/>.</summary>
    public bool? AllowInHomework { get; init; }
    [JsonIgnore] public bool InHomework => AllowInHomework ?? AlwaysAllowed;

    /// <summary>What an app in this group is shown as: "Games times", or just "Utilities" when it is always allowed.</summary>
    [JsonIgnore] public string Label => AlwaysAllowed ? Name : $"{Name} times";
}

/// <summary>One app or website and the group it belongs to.</summary>
public sealed record Rule
{
    /// <summary>Stable id used by overrides, e.g. "minecraft".</summary>
    public string Id { get; init; } = "";

    /// <summary>Friendly name shown to the child and parent.</summary>
    public string Name { get; init; } = "";

    public RuleKind Kind { get; init; } = RuleKind.App;

    public Group Group { get; init; } = Group.Blocked;

    /// <summary>For apps: executable file names, e.g. "Minecraft.exe". Case-insensitive.</summary>
    public List<string> ExeNames { get; init; } = new();

    /// <summary>
    /// For apps: when set, a match on <see cref="ExeNames"/> counts only if the program is in one of these folders,
    /// so one "launcher.exe" doesn't stand for every "launcher.exe". A whole path (e.g. "C:\\Games\\Foo\\") or a
    /// fragment (e.g. "\\Google\\Chrome\\Application\\"). Version folders such as "app-1.2.3" are ignored.
    /// </summary>
    public List<string> Folders { get; init; } = new();

    /// <summary>
    /// For apps: when set, a match on <see cref="ExeNames"/> also needs a valid code signature whose subject
    /// names one of these. "O=Google LLC" means exactly that company; other text can be anywhere in it. Used for apps that are always allowed, so a look-alike isn't.
    /// </summary>
    public List<string> SignedBy { get; init; } = new();

    /// <summary>For apps: path fragments, e.g. "\\Steam\\steamapps\\". Any process whose full path contains one matches.</summary>
    public List<string> PathContains { get; init; } = new();

    /// <summary>For apps: code-signing publisher names, e.g. "Valve". Matches the certificate subject.</summary>
    public List<string> Publishers { get; init; } = new();

    /// <summary>For sites: domains, e.g. "youtube.com". Subdomains match too.</summary>
    public List<string> Domains { get; init; } = new();

    /// <summary>
    /// Only used when <see cref="Group"/> is <see cref="Group.Scheduled"/> and the rule has no <see cref="GroupId"/>
    /// (older configs). New rules take their times from their app group.
    /// </summary>
    public List<ScheduleWindow> Schedule { get; init; } = new();

    /// <summary>For "At set times": the app group (e.g. "games") whose times apply.</summary>
    public string? GroupId { get; init; }

    /// <summary>
    /// Whether it works in homework mode, chosen on the Homework page. Null, the usual, goes by its group: always allowed,
    /// or in an app group that is allowed for homework. True can be for something that is blocked at other times.
    /// </summary>
    public bool? AllowInHomework { get; init; }

    /// <summary>True when FocusGuard sorted this app into its group, not a parent.</summary>
    public bool AutoSorted { get; init; }

    /// <summary>For an AI helper's own program, such as ChatGPT: it goes by the ready-made website group "AI helpers" (see <see cref="AiApps"/>) until a parent moves it.</summary>
    public bool FollowsAiHelpers { get; init; }

    /// <summary>For an app FocusGuard sorted: the "not checked yet" rule this took the place of, to put back if a parent undoes it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Rule? Replaced { get; init; }

    /// <summary>True when this one rule covers an app with its helpers, so moving any of them moves them all.</summary>
    public bool WithHelpers { get; init; }

    /// <summary>Running when the PC was checked, and left open until a parent or the updated lists decide (see <see cref="RunningScan"/>).</summary>
    public bool Unchecked { get; init; }

    /// <summary>For an unsigned app that is waiting to be checked, or is a tool on our list: only this very file counts, so the rule ends when the file changes.</summary>
    public string? Sha256 { get; init; }
}

public sealed record LimiterConfig
{
    public int Version { get; init; } = 1;

    /// <summary>
    /// False closes nothing: FocusGuard only notes which apps run so the parent can sort them. A fresh install turns this
    /// on and starts <see cref="Learning"/>.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>The group used for apps and sites that match no rule. Blocked by default.</summary>
    public Group DefaultGroup { get; init; } = Group.Blocked;

    /// <summary>Set while FocusGuard is learning about this PC. Apps on no list stay open until a parent ends it.</summary>
    public LearningPlan? Learning { get; init; }

    /// <summary>
    /// Set by a fresh install that skips learning: the running programs are checked as soon as FocusGuard is ready, and
    /// until then apps on no list stay open.
    /// </summary>
    public bool CheckFirst { get; init; }

    /// <summary>What happens to apps on no list now, which isn't always the parent's setting for them (<see cref="DefaultGroup"/>).</summary>
    [JsonIgnore] public Group UnlistedGroup => Learning is not null || CheckFirst ? Group.Always : DefaultGroup;

    /// <summary>Send FocusGuard the names of programs it doesn't know (see <see cref="UnknownPrograms"/>). Null until a parent has said yes or no.</summary>
    public bool? SendUnknown { get; init; }

    /// <summary>Nothing is sent before this, so the parent can read the list first.</summary>
    public DateTimeOffset? SendUnknownFrom { get; init; }

    /// <summary>
    /// The parent said yes to names going within minutes. A yes from before that was possible keeps to what it said then:
    /// each name waits a day (see <see cref="UnknownPrograms.Wait"/>).
    /// </summary>
    public bool SendSoon { get; init; }

    /// <summary>Paths of programs the parent has taken off the list to send.</summary>
    public List<string> SendLeaveOut { get; init; } = new();

    /// <summary>Apply the website rules in Chrome and Edge. Off until a parent has looked through the list and turns it on.</summary>
    public bool WebsitesOn { get; init; }

    /// <summary>What happens to websites on no list: Blocked (default) or Always. Separate from apps.</summary>
    public Group SiteDefaultGroup { get; init; } = Group.Blocked;

    /// <summary>What a parent chose for the ready-made website groups (see <see cref="SiteListGroups"/>).</summary>
    public List<SiteListChoice> SiteLists { get; init; } = new();

    /// <summary>True once the starter websites have been added, so ones the parent removes don't come back.</summary>
    public bool SitesStarted { get; init; }

    /// <summary>The edition of the starter list (<see cref="SiteCatalog.Edition"/>) this PC has been given.</summary>
    public int SitesEdition { get; init; } = 1;

    /// <summary>True once the starter apps for school (see <see cref="DefaultConfig.AddStarterApps"/>) have been added, so ones the parent changes or removes don't come back.</summary>
    public bool AppsStarted { get; init; }

    /// <summary>True once the Utilities group (see <see cref="AppGroups.AddUtilities"/>) has been added, so it doesn't come back when the parent deletes it.</summary>
    public bool UtilitiesStarted { get; init; }

    /// <summary>True once the AI helpers group has been mentioned on the Activity page of a PC that already had FocusGuard.</summary>
    public bool AiHelpersStarted { get; init; }

    /// <summary>True once the running programs have been checked (see <see cref="RunningScan"/>), which happens by itself only once.</summary>
    public bool ProgramsChecked { get; init; }

    /// <summary>True once rules for individual developers' programs have been tied to the person (see <see cref="DeveloperRules"/>), which happens only once.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool DevelopersTold { get; init; }

    /// <summary>Windows user names to enforce for. Empty means every user signed in to the PC.</summary>
    /// <remarks>Kept for older settings and for showing the child's name; enforcement goes by <see cref="ExemptUserSids"/> once set.</remarks>
    public List<string> EnforcedUsers { get; init; } = new();

    /// <summary>
    /// Accounts (by SID, which stays the same if an account is renamed) that are NOT limited: the parent's own
    /// accounts. When set, every other account is limited, including any created later.
    /// </summary>
    public List<string>? ExemptUserSids { get; init; }

    /// <summary>The time zone the rules use, saved the first time FocusGuard runs, so changing Windows' time zone doesn't move them.</summary>
    public string? TimeZoneId { get; init; }

    /// <summary>PBKDF2 hash of the parent PIN. Null until a PIN is set.</summary>
    public PinHash? ParentPin { get; init; }

    public List<Rule> Rules { get; init; } = new();

    /// <summary>App groups with their allowed times (Games, Videos, Social, ...).</summary>
    public List<AppGroup> Groups { get; init; } = new();

    /// <summary>Daily limits for single websites. They only count while the website rules are on.</summary>
    public List<SiteLimit> SiteLimits { get; init; } = new();

    /// <summary>Extra time for revision. Null until a parent sets it.</summary>
    public RewardPlan? Rewards { get; init; }

    /// <summary>When the limited accounts can use the PC at all. Null until a parent sets it, which means any time.</summary>
    public PcHours? PcHours { get; init; }

    /// <summary>A parent locked the limited accounts by hand. Null when they aren't. Holds while blocking is off too.</summary>
    public ParentLock? ParentLock { get; init; }

    /// <summary>
    /// Since when a parent has stopped this PC taking the parent PIN, from their phone. Null while it is taken. Only holds
    /// while a phone is connected, and a new PIN set with Forgot PIN ends it, so a parent always has a way in.
    /// </summary>
    public DateTimeOffset? PinOffSince { get; init; }

    /// <summary>When homework mode starts and ends by itself. Null until a parent sets it: then it only runs when started by hand.</summary>
    public HomeworkTimes? Homework { get; init; }

    /// <summary>The list of homework on the child's page. Null while it is off (see <see cref="ChildHomework"/>).</summary>
    public HomeworkListSettings? HomeworkList { get; init; }

    /// <summary>School holidays and one-off days, when weekend times apply and homework mode doesn't start by itself.</summary>
    public List<SpecialDay> SpecialDays { get; init; } = new();

    /// <summary>When true, the services lock their own permissions so administrators can't stop them.</summary>
    public bool HardenServices { get; init; }

    /// <summary>Install signed updates from the parent's hosting automatically. On by default.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>Install beta versions on this PC too (see <see cref="Updates.BetaFeedUrl"/>). Off unless a parent turns it on.</summary>
    public bool BetaUpdates { get; init; }

    /// <summary>How many minutes before an app or website closes the child is told (see <see cref="Core.ClosingNotice"/>).</summary>
    public int ClosingNotice { get; init; } = Core.ClosingNotice.Default;

    /// <summary>The language FocusCollie shows its words in on this PC, such as "de". Null for the one Windows is in (see <see cref="Words"/>).</summary>
    public string? Language { get; init; }

    /// <summary>Put new games, video and social apps into those groups automatically. On by default.</summary>
    public bool AutoSortApps { get; init; } = true;

    /// <summary>Sorts a parent undid, so those apps aren't put back into the group (see <see cref="OwnChanges.Undo"/>).</summary>
    public List<Rule> UndoneSorts { get; init; } = new();

    /// <summary>Keep a list of the websites visited (names only, on this PC, for 30 days). On by default.</summary>
    public bool SiteHistoryOn { get; init; } = true;

    /// <summary>Keep the words searched for on Google, Bing and YouTube in that list too. Off unless a parent turns it on.</summary>
    public bool SearchWordsOn { get; init; }

    /// <summary>With the website rules on, Google, Bing, DuckDuckGo and YouTube leave out adult results, and most other search engines are blocked. On by default.</summary>
    public bool SafeSearchOn { get; init; } = true;

    /// <summary>With the website rules on, Google shows no AI answers (see <see cref="NoAiAnswers"/>). Off by default, because it also closes Incognito windows.</summary>
    public bool NoAiAnswersOn { get; init; }

    /// <summary>Send the names of websites on no list, so they can be looked up (see <see cref="UnknownSites"/>). Null until a parent chooses; only yes sends.</summary>
    public bool? SendSites { get; init; }

    /// <summary>Turn off the browsers' own games, such as Chrome's dinosaur. Off by default, so the games work.</summary>
    public bool BrowserGamesOff { get; init; }

    /// <summary>
    /// Block browsers the website rules can't reach, such as Firefox and Opera, unless a parent has listed them. Works with
    /// website rules off too. On for new installs. Null (settings from before the switch) keeps what those versions did:
    /// blocked while website rules are on, so an update neither starts closing Firefox nor stops.
    /// </summary>
    public bool? OtherBrowsersBlocked { get; init; }
    [JsonIgnore] public bool BlocksOtherBrowsers => OtherBrowsersBlocked ?? WebsitesOn;

    /// <summary>A parent has been told about that list and has kept it or turned it off.</summary>
    public bool SiteHistoryTold { get; init; }

    /// <summary>Stop apps the rules don't always allow from opening by themselves when the PC starts. On by default.</summary>
    public bool StopStartupApps { get; init; } = true;

    /// <summary>
    /// Have Windows itself refuse to open an app FocusGuard has closed, until it is allowed again (see <see cref="AppRules"/>).
    /// Null until it has been chosen, which counts as off. FocusGuard turns it on once for a PC where nobody has chosen
    /// (see <see cref="AppRules.TurnsOnByItself"/>), and says so; after that only a parent changes it.
    /// </summary>
    public bool? StopAppsOpening { get; init; }

    /// <summary>Whether Windows is asked to refuse closed apps.</summary>
    [JsonIgnore] public bool StopsAppsOpening => StopAppsOpening == true;

    /// <summary>The parent's email address, for a one-time code if the PIN is forgotten. Kept only on this PC.</summary>
    public string? ParentEmail { get; init; }

    /// <summary>
    /// A parent's phone has been connected, so an emailed code isn't enough to change the PIN (<see cref="PinApproval"/>).
    /// Stays true if the phone is disconnected, until the last one is removed at the PC with the PIN.
    /// </summary>
    public bool HadPhone { get; init; }

    /// <summary>The secret shared with the parent's authenticator app (<see cref="Authenticator"/>). Null when none is set up.</summary>
    public string? AuthenticatorSecret { get; init; }

    /// <summary>Hash of the parent's <see cref="MemorableWord"/>, which can set a new PIN by itself. Null when there is none.</summary>
    public PinHash? MemorableWord { get; init; }

    /// <summary>Antivirus (<see cref="AntivirusProduct.Id"/>) that a parent said has a password on its settings.</summary>
    public List<string> AntivirusWithPassword { get; init; } = new();

    /// <summary>A parent who can't use their phone pressed Forgot PIN, and this is the wait before a code is enough by itself. Null when there is none.</summary>
    public WaitingPinReset? PinReset { get; init; }

    /// <summary>The parent's own Windows account, when they chose to have one (<see cref="ParentAccounts"/>). Null when they didn't.</summary>
    public ParentAccount? ParentAccount { get; init; }

    /// <summary>When the parent email and the memorable word were last changed. Null when that was before this was kept.</summary>
    public DateTimeOffset? EmailChangedAt { get; init; }
    public DateTimeOffset? WordChangedAt { get; init; }
    /// <summary>When the phone connected first was last removed, at the PC or by another phone. Null when none was.</summary>
    public DateTimeOffset? FirstPhoneRemovedAt { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OverrideKind
{
    /// <summary>Everything is allowed until the override ends.</summary>
    FreeTime,
    /// <summary>Only the Always group is allowed until the override ends.</summary>
    HomeworkMode,
    /// <summary>One rule (or the default group for unlisted items) is allowed until the override ends.</summary>
    UnlockItem,
}

public sealed record Override
{
    /// <summary>The longest one can last: "All day" from just after midnight.</summary>
    public const int MaxMinutes = 24 * 60;

    public OverrideKind Kind { get; init; }

    /// <summary>For <see cref="OverrideKind.UnlockItem"/>: the rule id, "*unlisted*" for items that match no rule, <see cref="PcHours.RuleId"/> for the PC itself, "site:example.com" for one unlisted site, or "group:games" for the extra time in a group that a child has earned.</summary>
    public string? RuleId { get; init; }

    public DateTimeOffset Until { get; init; }

    /// <summary>Who started it: "pin" on the PC, "phone", or "reward" for extra time the child had earned.</summary>
    public string Source { get; init; } = "pin";
}

public sealed record LimiterState
{
    public List<Override> Overrides { get; init; } = new();

    /// <summary>A parent ended homework mode during one of its set times: it stays off until then, when that time is over.</summary>
    public DateTimeOffset? HomeworkEndedUntil { get; init; }

    /// <summary>"Ask for time" requests waiting for a parent.</summary>
    public List<TimeRequest> PendingRequests { get; init; } = new();

    /// <summary>While set and in the future, enforcement and the watchdogs pause so FocusGuard can be updated or removed.</summary>
    public DateTimeOffset? MaintenanceUntil { get; init; }

    /// <summary>Things to check up to this time have been seen by a parent in the Parent panel (they stay in Activity).</summary>
    public DateTimeOffset? AlertsSeenUpTo { get; init; }

    /// <summary>Changes FocusGuard made by itself up to this time have been seen by a parent, on the PC or a phone.</summary>
    public DateTimeOffset? ChangesSeenUpTo { get; init; }

    /// <summary>The version that ran last, to notice an update.</summary>
    public string? RanVersion { get; init; }

    /// <summary>The antivirus on this PC. Null until FocusGuard has looked.</summary>
    public List<FoundAntivirus>? Antivirus { get; init; }

    /// <summary>Antivirus that came or went since a parent last looked.</summary>
    public List<AntivirusNews> AntivirusNews { get; init; } = new();

    /// <summary>How long each app group has been used today, for daily limits.</summary>
    public GroupUsage Usage { get; init; } = new();

    /// <summary>Extra time the child has earned (see <see cref="Core.Rewards"/>).</summary>
    public RewardState Reward { get; init; } = new();

    /// <summary>How long each app group was open on each of the last days, for the weekly summary (see <see cref="Core.OpenTime"/>).</summary>
    public List<GroupUsage> OpenTime { get; init; } = new();
    /// <summary>The first day that was counted, as yyyy-MM-dd.</summary>
    public string? OpenTimeSince { get; init; }

    /// <summary>When each account (by SID) was last let in to a covered screen outside the PC's hours, so a restart doesn't reset the count.</summary>
    public Dictionary<string, List<DateTimeOffset>> PcCovers { get; init; } = new();

    /// <summary>When a parent was last told that learning has finished.</summary>
    public DateTimeOffset? LearningToldAt { get; init; }
    /// <summary>When everything on the PC had been checked, before the days of learning were over.</summary>
    public DateTimeOffset? LearningReadyAt { get; init; }

    /// <summary>Wrong parent PIN guesses and lockouts, so a restart doesn't reset the count.</summary>
    public PinAttempts? PinAttempts { get; init; }
    /// <summary>The same for the memorable word.</summary>
    public PinAttempts? WordAttempts { get; init; }

    /// <summary>How far Windows' clock is from the real time, in seconds, if someone changed it.</summary>
    public double ClockCorrectionSeconds { get; init; }
}

/// <summary>Seconds per app group on one day.</summary>
public sealed record GroupUsage
{
    /// <summary>The local day this counts, as yyyy-MM-dd.</summary>
    public string Day { get; init; } = "";

    /// <summary>App group id to seconds used. Limited websites (<see cref="SiteLimit.UsageKey"/>) and revision (<see cref="Rewards.UsageKey"/>) are counted here too.</summary>
    public Dictionary<string, int> Seconds { get; init; } = new();
}
