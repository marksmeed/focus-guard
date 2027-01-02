using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// Messages between the tray app (running as the signed-in user) and the service (running as SYSTEM),
/// sent as one JSON object per line over a named pipe. The service checks the PIN itself; the tray is never trusted.
/// </summary>
public static class Ipc
{
    public const string PipeName = "FocusGuard";

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Store.JsonOptions).ReplaceLineEndings("");

    public static T? Deserialize<T>(string line) => JsonSerializer.Deserialize<T>(line, Store.JsonOptions);
}

public static class IpcCommands
{
    /// <summary>Get the current mode, recent blocks and requests.</summary>
    public const string Status = "status";
    /// <summary>Start an override. Needs the PIN.</summary>
    public const string StartOverride = "startOverride";
    /// <summary>End all free time, homework mode and unlocks. Needs the PIN.</summary>
    public const string ClearOverrides = "clearOverrides";
    /// <summary>The child asks for time on an item. No PIN.</summary>
    public const string AskForTime = "askForTime";
    /// <summary>Change the PIN. Needs the current PIN.</summary>
    public const string SetPin = "setPin";
    /// <summary>Pause the watchdogs and enforcement so FocusGuard can be updated or removed. Needs the PIN.</summary>
    public const string Maintenance = "maintenance";
    /// <summary>Turn blocking on or off. Needs the PIN.</summary>
    public const string SetEnabled = "setEnabled";
    /// <summary>Start learning about this PC, or start again from now. Needs the PIN.</summary>
    public const string StartLearning = "startLearning";
    /// <summary>End learning, now or after its days, and start blocking. Needs the PIN.</summary>
    public const string EndLearning = "endLearning";
    /// <summary>Told early that blocking can start, the parent wants all of the days first. Needs the PIN.</summary>
    public const string KeepLearning = "keepLearning";
    /// <summary>The programs found on this PC, with what each does and a suggestion (Found). Needs the PIN.</summary>
    public const string WhatWeFound = "whatWeFound";
    /// <summary>Put programs from that list where the parent chose (Choices). Needs the PIN.</summary>
    public const string AcceptFound = "acceptFound";
    /// <summary>Send the names of unknown programs, or not (Enabled). Confirmed: without waiting a day. Needs the PIN.</summary>
    public const string SetSendUnknown = "setSendUnknown";
    /// <summary>Never send one program (ExePath), or allow it again (Enabled). Needs the PIN.</summary>
    public const string SetSendProgram = "setSendProgram";
    /// <summary>Make the message for "Not right?" about one program (ExePath), for the parent to read. SendReport sends it. Needs the PIN.</summary>
    public const string MakeFeedback = "makeFeedback";
    /// <summary>
    /// A parent is about to uninstall an app (ItemName): its uninstaller (ExePath) may run. Without ExePath, Windows removes it.
    /// Gives back UninstallId. Needs the PIN.
    /// </summary>
    public const string Uninstalling = "uninstalling";
    /// <summary>More about that, by the UninstallId that only the Parent panel was given: the uninstaller has started (ProcessId). No PIN.</summary>
    public const string UninstallStarted = "uninstallStarted";
    /// <summary>The same: the app has gone (Enabled), or its uninstaller never started. No PIN, because the panel may have locked by then.</summary>
    public const string UninstallEnded = "uninstallEnded";
    /// <summary>Check the running programs and leave the unknown ones open until they are sorted. Needs the PIN.</summary>
    public const string CheckPrograms = "checkPrograms";
    /// <summary>Put a seen app into a group, adding a rule for it. Needs the PIN.</summary>
    public const string SetAppGroup = "setAppGroup";
    /// <summary>Choose what happens to apps and sites on no list: Blocked (default) or Always. Needs the PIN.</summary>
    public const string SetDefaultGroup = "setDefaultGroup";
    /// <summary>Check the PIN without changing anything, to unlock the Parent panel.</summary>
    public const string VerifyPin = "verifyPin";
    /// <summary>A parent typed the PIN at the stuck-app cover: give this session 10 minutes free of that cover. Needs the PIN.</summary>
    public const string ReprieveStuck = "reprieveStuck";
    /// <summary>End maintenance mode early, after an update. Needs the PIN.</summary>
    public const string EndMaintenance = "endMaintenance";
    /// <summary>Check the update feed now instead of waiting for the next automatic check. No PIN.</summary>
    public const string CheckForUpdates = "checkForUpdates";
    /// <summary>Look for newer lists now, without looking for a new version of FocusGuard. Needs the PIN.</summary>
    public const string CheckLists = "checkLists";
    public const string SetBetaUpdates = "setBetaUpdates";
    /// <summary>How long before an app or website closes the child is told (Minutes). Needs the PIN.</summary>
    public const string SetClosingNotice = "setClosingNotice";
    /// <summary>The language words are shown in on this PC (Language; null for the one Windows is in). Needs the PIN.</summary>
    public const string SetLanguage = "setLanguage";
    /// <summary>How FocusGuard's last check of itself went. Needs the PIN, so a child can't see what they managed to stop.</summary>
    public const string SelfCheck = "selfCheck";
    /// <summary>Has FocusGuard check itself now. Needs the PIN.</summary>
    public const string CheckSelfNow = "checkSelfNow";
    /// <summary>Turn down a request for more time (by its RuleId). Needs the PIN.</summary>
    public const string DeclineRequest = "declineRequest";
    /// <summary>Set the parent email for PIN-reset codes (Email; empty removes it). Needs the PIN.</summary>
    public const string SetParentEmail = "setParentEmail";
    /// <summary>Forgot PIN: email a one-time code to the parent email. WithoutPhone starts the wait instead. No PIN.</summary>
    public const string RequestPinReset = "requestPinReset";
    /// <summary>Start setting up an authenticator app: gives a new secret to scan, which does nothing until SetAuthenticator. Needs the PIN.</summary>
    public const string NewAuthenticator = "newAuthenticator";
    /// <summary>Finish setting it up with a code from the app (AuthCode), or stop using one (Enabled = false). Needs the PIN.</summary>
    public const string SetAuthenticator = "setAuthenticator";
    /// <summary>Set the memorable word (Word), or remove it (empty). Needs the PIN.</summary>
    public const string SetWord = "setWord";
    /// <summary>About a Windows account of the parent's own (<see cref="ParentAccounts"/>): what there is, or what would change. Needs the PIN.</summary>
    public const string ParentAccountInfo = "parentAccountInfo";
    /// <summary>
    /// Make one (AccountName, Password) and make the limited administrators ordinary users. Needs the PIN, and to be sent from
    /// an administrator's account. With a phone connected it first gives an AccountAskId; once a parent has allowed that on a
    /// phone, send the same again with it as Code.
    /// </summary>
    public const string MakeParentAccount = "makeParentAccount";
    /// <summary>What a parent said about AccountAskId (Code): see PinAnswer. No PIN.</summary>
    public const string ParentAccountAnswer = "parentAccountAnswer";
    /// <summary>Allow it (Code). Only from a phone.</summary>
    public const string AllowParentAccount = "allowParentAccount";
    /// <summary>Turn it down, or stop asking. From a phone, or with the PIN.</summary>
    public const string RefuseParentAccount = "refuseParentAccount";
    /// <summary>Make them administrators again. Needs the PIN, and the parent account's password (Password) unless it is sent by a program running as administrator.</summary>
    public const string UndoParentAccount = "undoParentAccount";
    /// <summary>Set its password (Password). Only from a phone, or with the emailed code (Code) and memorable word (Word) after StartParentPassword. At the PC it needs the PIN as well.</summary>
    public const string SetParentPassword = "setParentPassword";
    /// <summary>For a parent without a phone: with the memorable word (Word), starts a 24 hour wait. After that, emails the code. Needs the PIN.</summary>
    public const string StartParentPassword = "startParentPassword";
    /// <summary>Stops that. Needs the PIN, or comes from a phone.</summary>
    public const string CancelParentPassword = "cancelParentPassword";
    /// <summary>Forgot PIN: set a new PIN (NewPin) with the memorable word (Word). No PIN.</summary>
    public const string ResetPinWithWord = "resetPinWithWord";
    /// <summary>Forgot PIN: a parent allows the new PIN typed at the PC (Code: its id). Only from a connected phone.</summary>
    public const string AllowPinReset = "allowPinReset";
    /// <summary>Forgot PIN: what a parent said about the new PIN (Code: its id). No PIN.</summary>
    public const string PinResetAnswer = "pinResetAnswer";
    /// <summary>Forgot PIN: stops everything: the wait, any emailed code and a new PIN waiting to be allowed. Needs the PIN, or a connected phone.</summary>
    public const string CancelPinReset = "cancelPinReset";
    /// <summary>Add or change an app group (AppGroup; empty Id adds one). Needs the PIN.</summary>
    public const string SaveGroup = "saveGroup";
    /// <summary>Remove an app group (GroupId); its apps become Blocked. Needs the PIN.</summary>
    public const string DeleteGroup = "deleteGroup";
    /// <summary>The activity history (blocked apps, requests, approvals), newest first. Needs the PIN.</summary>
    public const string Activity = "activity";
    /// <summary>A parent has seen the things to check up to SeenUpTo, so the Now page stops counting them. Needs the PIN.</summary>
    public const string AlertsSeen = "alertsSeen";
    /// <summary>Which antivirus is on this PC, and whether it has a password. Needs the PIN, so a child can't see that it has none.</summary>
    public const string Antivirus = "antivirus";
    /// <summary>The Windows edition and version, and the antivirus, for About. Needs the PIN.</summary>
    public const string PcFacts = "pcFacts";
    /// <summary>The parent has put a password on an antivirus (ItemId), or it has none any more (Enabled). Needs the PIN.</summary>
    public const string SetAntivirusPassword = "setAntivirusPassword";
    /// <summary>A parent has seen which antivirus came or went, up to SeenUpTo. Needs the PIN.</summary>
    public const string AntivirusNewsSeen = "antivirusNewsSeen";
    /// <summary>A parent has seen what FocusGuard changed by itself up to SeenUpTo. Needs the PIN.</summary>
    public const string ChangesSeen = "changesSeen";
    /// <summary>Take an app out of the group FocusGuard put it in (RuleId, from the Activity entry). Needs the PIN.</summary>
    public const string UndoChange = "undoChange";
    /// <summary>The child pressed OK on a closing countdown: close that app now (RuleId, ItemName). No PIN.</summary>
    public const string CloseNow = "closeNow";
    /// <summary>Set a new PIN (NewPin) with the emailed code (Code). Where that isn't enough, AuthCode is checked as well, or it waits for AllowPinReset. No PIN.</summary>
    public const string ResetPin = "resetPin";
    /// <summary>Turn sorting new apps into groups on or off (Enabled). Needs the PIN.</summary>
    public const string SetAutoSort = "setAutoSort";
    /// <summary>The websites visited in the last 30 days. Needs the PIN.</summary>
    public const string SiteVisits = "siteVisits";
    /// <summary>Turn the list of websites visited on or off (Enabled). Needs the PIN.</summary>
    public const string SetSiteHistory = "setSiteHistory";
    /// <summary>Keep the words searched for in that list, or not (Enabled). Needs the PIN.</summary>
    public const string SetSearchWords = "setSearchWords";
    /// <summary>Delete the list of websites visited, or only the search words in it (OnlySearches). Needs the PIN.</summary>
    public const string DeleteSiteVisits = "deleteSiteVisits";
    /// <summary>Block the browsers' own games, such as Chrome's dinosaur (Enabled). Needs the PIN.</summary>
    public const string SetBrowserGamesOff = "setBrowserGamesOff";
    /// <summary>Safe search in the search engines and YouTube (Enabled). Needs the PIN.</summary>
    public const string SetSafeSearch = "setSafeSearch";
    /// <summary>Google without AI answers (Enabled). Needs the PIN.</summary>
    public const string SetNoAiAnswers = "setNoAiAnswers";
    /// <summary>Whether the names of websites on no list may be sent to be looked up.</summary>
    public const string SetSendSites = "setSendSites";
    /// <summary>The websites whose names were sent.</summary>
    public const string SitesSent = "sitesSent";
    /// <summary>"Not now" to allowing a website that looks fine.</summary>
    public const string DismissSite = "dismissSite";
    /// <summary>Block browsers the website rules can't reach (Enabled). Needs the PIN.</summary>
    public const string SetOtherBrowsers = "setOtherBrowsers";
    /// <summary>Turn stopping blocked apps from starting with the PC on or off (Enabled). Needs the PIN.</summary>
    public const string SetStartup = "setStartup";
    /// <summary>Turns "Stop blocked apps from opening" on or off (<see cref="IpcRequest.Enabled"/>).</summary>
    public const string SetAppRules = "setAppRules";
    public const string AppRulesNote = "appRulesNote";
    /// <summary>Make a code for connecting a parent's phone (see docs/phone-link.md). Needs the PIN.</summary>
    public const string PairPhone = "pairPhone";
    /// <summary>Disconnect a phone (PhoneId). Needs the PIN.</summary>
    public const string RemovePhone = "removePhone";
    /// <summary>This PC stops having the same rules as others (see <see cref="SharedRules"/>), and keeps the ones it has. Needs the PIN.</summary>
    public const string StopSharing = "stopSharing";
    /// <summary>The tray says which websites are open (Sites), and gets back which to close. No PIN: it can't loosen anything.</summary>
    public const string SitesOpen = "sitesOpen";
    /// <summary>The tray says it is still running and looking at the browsers. No PIN.</summary>
    public const string TrayAlive = "trayAlive";
    /// <summary>The tray says that Windows is closing its account to restart or turn off. Answered once the phones' server knows. No PIN.</summary>
    public const string TurningOff = "turningOff";
    /// <summary>From Firefox's extension (<see cref="FirefoxLink"/>): may this page (Sites) open? No PIN.</summary>
    public const string FirefoxPage = "firefoxPage";
    /// <summary>From Firefox's extension: the pages open in its tabs (Sites, BackgroundSites, Searches). Gets back which to close. No PIN.</summary>
    public const string FirefoxTabs = "firefoxTabs";
    /// <summary>Turn website rules on or off (Enabled). Needs the PIN.</summary>
    public const string SetWebsites = "setWebsites";
    /// <summary>Put a website (Site), or a ready-made group of them ("group:porn"), into a group. Needs the PIN.</summary>
    public const string SetSiteGroup = "setSiteGroup";
    /// <summary>What is in a ready-made group (Site, "group:ai"), or whether one website (ItemName) is. Changes nothing. Needs the PIN.</summary>
    public const string LookInGroup = "lookInGroup";
    /// <summary>Take a website off the list (RuleId). Needs the PIN.</summary>
    public const string RemoveSite = "removeSite";
    /// <summary>Choose what happens to websites on no list: Blocked (default) or Always. Needs the PIN.</summary>
    public const string SetSiteDefault = "setSiteDefault";
    /// <summary>Make a report of the programs that were closed, for the parent to read. Sends nothing. Needs the PIN.</summary>
    public const string MakeReport = "makeReport";
    /// <summary>Send the last report made (with an optional Note and Email) to FocusGuard. Needs the PIN.</summary>
    public const string SendReport = "sendReport";
    /// <summary>Set when the PC itself can be used (PcHours). Needs the PIN.</summary>
    public const string SetPcHours = "setPcHours";
    /// <summary>Lock the limited accounts now, until a parent unlocks them, or unlock them (Enabled). Needs the PIN, or a connected phone.</summary>
    public const string SetParentLock = "setParentLock";
    /// <summary>Whether this PC takes the parent PIN (Enabled). Only from a connected phone.</summary>
    public const string SetPinAtPc = "setPinAtPc";
    /// <summary>Set when homework mode runs by itself (HomeworkTimes). Needs the PIN.</summary>
    public const string SetHomeworkTimes = "setHomeworkTimes";
    /// <summary>Set how long a website can be used each day (SiteLimit). Needs the PIN.</summary>
    public const string SetSiteLimit = "setSiteLimit";
    /// <summary>Remove one, by the Site in SiteLimit. Needs the PIN.</summary>
    public const string RemoveSiteLimit = "removeSiteLimit";
    /// <summary>Choose the extra time for revision (Rewards). Needs the PIN.</summary>
    public const string SetRewards = "setRewards";
    /// <summary>The child starts the extra time they earned. No PIN: a parent said yes to it, or to all of it beforehand.</summary>
    public const string UseReward = "useReward";
    /// <summary>Add a holiday or one-off day (SpecialDay). Needs the PIN.</summary>
    public const string AddSpecialDay = "addSpecialDay";
    /// <summary>Remove one, by the Id in SpecialDay. Needs the PIN.</summary>
    public const string RemoveSpecialDay = "removeSpecialDay";
    /// <summary>Let one app (ExePath or RuleId), website (Site) or app group (GroupId) work in homework mode, or not (Enabled). Needs the PIN.</summary>
    public const string SetHomeworkItem = "setHomeworkItem";
    /// <summary>Turn the homework list on the child's page on or off (Enabled). Off deletes it, after a question. Needs the PIN.</summary>
    public const string SetHomeworkList = "setHomeworkList";
    /// <summary>Add a child who shares the account (ChildName, and FirstChildName with the second one), or change a name (with HomeworkChildId). Needs the PIN.</summary>
    public const string SetHomeworkChild = "setHomeworkChild";
    /// <summary>Remove one (HomeworkChildId), which deletes their homework. Needs the PIN, and Confirmed.</summary>
    public const string RemoveHomeworkChild = "removeHomeworkChild";
    /// <summary>Add a homework website (HomeworkSource: Id, Child and Day), change it, or agree to its new address. Needs the PIN.</summary>
    public const string AddHomeworkSource = "addHomeworkSource";
    /// <summary>Stop using one (HomeworkSource: Id and Child), which deletes what came from it. Needs the PIN.</summary>
    public const string RemoveHomeworkSource = "removeHomeworkSource";
    /// <summary>The child types homework in (HomeworkTask). No PIN: it changes nothing but the list.</summary>
    public const string AddHomework = "addHomework";
    /// <summary>The child ticks a line of the list (ItemId), or takes the tick back (Enabled = false). No PIN.</summary>
    public const string TickHomework = "tickHomework";
    /// <summary>A picture of the front page of the website a request is about (RuleId), or of any website (Site). Needs the PIN.</summary>
    public const string PreviewSite = "previewSite";
    /// <summary>The tray took the picture it was asked for, or couldn't (Preview). No PIN: only one the service is waiting for is used.</summary>
    public const string PreviewTaken = "previewTaken";
    /// <summary>The tray read a homework website, or couldn't (HomeworkFound). No PIN: it changes nothing but the list.</summary>
    public const string HomeworkFound = "homeworkFound";
}

public sealed record IpcRequest
{
    public string Command { get; init; } = IpcCommands.Status;
    public string? Pin { get; init; }
    public OverrideKind? Kind { get; init; }
    public string? RuleId { get; init; }
    /// <summary>For AskForTime, DeclineRequest and unlocking: several items at once, instead of RuleId.</summary>
    public List<string>? RuleIds { get; init; }
    /// <summary>For unlocking: requests to turn down in the same go, because the parent allowed only some of them.</summary>
    public List<string>? DeclineRuleIds { get; init; }
    public int Minutes { get; init; }
    /// <summary>For <see cref="IpcCommands.SetParentLock"/>: when the lock ends by itself. 0 for not at all, null to leave that as it is.</summary>
    public int? EndMinutes { get; init; }
    public string? NewPin { get; init; }
    /// <summary>For SetLanguage.</summary>
    public string? Language { get; init; }
    public bool? Enabled { get; init; }
    public string? ExePath { get; init; }
    /// <summary>For UninstallStarted and UninstallEnded.</summary>
    public string? UninstallId { get; init; }
    /// <summary>For UninstallStarted.</summary>
    public int? ProcessId { get; init; }
    public Group? Group { get; init; }
    public string? Email { get; init; }
    public string? Code { get; init; }
    /// <summary>For SetWord and ResetPinWithWord.</summary>
    public string? Word { get; init; }
    /// <summary>For MakeParentAccount: the name of the parent's Windows account.</summary>
    public string? AccountName { get; init; }
    /// <summary>For the parent's Windows account. Never kept or written to a log.</summary>
    public string? Password { get; init; }
    /// <summary>For ResetPin and SetAuthenticator: the code showing in the parent's authenticator app.</summary>
    public string? AuthCode { get; init; }
    /// <summary>For RequestPinReset: the parent can't use a connected phone or authenticator app.</summary>
    public bool WithoutPhone { get; init; }
    public string? ItemName { get; init; }
    /// <summary>For SetAppGroup with Group = Scheduled, and DeleteGroup: the app group's id.</summary>
    public string? GroupId { get; init; }
    /// <summary>For SetSiteGroup: the website, as typed or listed.</summary>
    public string? Site { get; init; }
    /// <summary>For SitesOpen: the websites showing in browser windows.</summary>
    public List<string>? Sites { get; init; }
    /// <summary>For SitesOpen: websites that may still be open in tabs that aren't showing.</summary>
    public List<string>? BackgroundSites { get; init; }
    /// <summary>For FirefoxTabs: the page in front, among those in Sites.</summary>
    public string? FirefoxFront { get; init; }
    /// <summary>For SitesOpen: processes with a Firefox window. Their pages come from Firefox's extension.</summary>
    public List<int>? FirefoxWindows { get; init; }
    /// <summary>For DeleteSiteVisits.</summary>
    public bool OnlySearches { get; init; }
    /// <summary>For SitesOpen: words searched for on the pages showing.</summary>
    public List<SiteSearch>? Searches { get; init; }
    /// <summary>For SitesOpen: the PC is locked, so nobody is looking at them.</summary>
    public bool ScreenLocked { get; init; }
    /// <summary>For SitesOpen: what the browser extensions among those call themselves, by id.</summary>
    public Dictionary<string, string>? Extensions { get; init; }
    /// <summary>For SitesOpen: browsers (process ids) with a window whose address couldn't be read for half a minute.</summary>
    public List<int>? Unreadable { get; init; }
    /// <summary>For AcceptFound.</summary>
    public List<FoundChoice>? Choices { get; init; }
    /// <summary>For SaveGroup.</summary>
    public AppGroup? AppGroup { get; init; }
    /// <summary>For StartOverride: the minutes come after the time it has left, because the child was warned before it ended.</summary>
    public bool AfterItsTime { get; init; }
    /// <summary>For SetPcHours.</summary>
    public PcHours? PcHours { get; init; }
    /// <summary>For SetHomeworkTimes.</summary>
    public HomeworkTimes? HomeworkTimes { get; init; }
    /// <summary>For AddSpecialDay and RemoveSpecialDay.</summary>
    public SpecialDay? SpecialDay { get; init; }
    /// <summary>For SetSiteLimit and RemoveSiteLimit.</summary>
    public SiteLimit? SiteLimit { get; init; }
    /// <summary>For SetRewards.</summary>
    public RewardPlan? Rewards { get; init; }
    /// <summary>For SitesOpen: the page in the window in front, as in Sites, while someone is using the mouse or keyboard. Null otherwise.</summary>
    public string? PageInUse { get; init; }
    /// <summary>For SitesOpen: the process of the window in front, whichever program it is, under the same condition.</summary>
    public int? FrontProcess { get; init; }
    /// <summary>For SetHomeworkChild and RemoveHomeworkChild. Only a new child has no Id.</summary>
    public string? HomeworkChildId { get; init; }
    /// <summary>For SetHomeworkChild.</summary>
    public string? ChildName { get; init; }
    /// <summary>For SetHomeworkChild with the second child: the name of the first.</summary>
    public string? FirstChildName { get; init; }
    /// <summary>For AddHomeworkSource and RemoveHomeworkSource.</summary>
    public HomeworkSource? HomeworkSource { get; init; }
    /// <summary>For AddHomework.</summary>
    public HomeworkTask? HomeworkTask { get; init; }
    /// <summary>For PreviewTaken.</summary>
    public SitePreview? Preview { get; init; }
    /// <summary>For HomeworkFound.</summary>
    public HomeworkFound? HomeworkFound { get; init; }
    /// <summary>For TickHomework and SetAntivirusPassword.</summary>
    public string? ItemId { get; init; }
    /// <summary>For SetPcHours: the parent has said yes to <see cref="IpcResponse.Confirm"/>. For SetSendUnknown: they have read the list, so sending starts at once.</summary>
    public bool Confirmed { get; init; }
    /// <summary>For Status, from the tray: the cover shown outside the PC's hours is on the screen.</summary>
    public bool CoverUp { get; init; }
    /// <summary>For RemovePhone.</summary>
    public string? PhoneId { get; init; }
    /// <summary>For SendReport: what the parent wants to add.</summary>
    public string? Note { get; init; }
    /// <summary>For <see cref="IpcCommands.AlertsSeen"/> and <see cref="IpcCommands.ChangesSeen"/>: the time of the newest one the parent saw.</summary>
    public DateTimeOffset? SeenUpTo { get; init; }

    /// <summary>The items it is about: RuleIds, or else RuleId. Empty when neither is given.</summary>
    public List<string> Targets() =>
        (RuleIds ?? (RuleId is null ? new() : new() { RuleId })).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(Asks.MaxItems).ToList();
}

/// <summary>One list in use, such as the known programs.</summary>
/// <param name="UpdatedAt">When this version was downloaded. Null when it came with FocusGuard itself.</param>
public sealed record ListInUse(string Name, int Version, DateTimeOffset? UpdatedAt);

public sealed record IpcResponse
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public StatusInfo? Status { get; init; }
    public List<ActivityEntry>? Activity { get; init; }
    public List<SiteVisit>? SiteVisits { get; init; }
    /// <summary>For SaveGroup: the id of the group saved.</summary>
    public string? GroupId { get; init; }
    /// <summary>For PairPhone: the code to show as a QR code.</summary>
    public PhoneOffer? PhoneOffer { get; init; }
    /// <summary>How many unknown programs were just left open, when the running programs were checked (see <see cref="RunningScan"/>).</summary>
    public int? LeftOpen { get; init; }
    /// <summary>For CheckPrograms: whether anyone FocusGuard limits was signed in. If not, only the programs that start with the PC could be checked.</summary>
    public bool? ChildSignedIn { get; init; }
    /// <summary>A question to ask the parent first. Nothing was changed. Send it again with Confirmed for yes.</summary>
    public string? Confirm { get; init; }
    /// <summary>For WhatWeFound.</summary>
    public List<FoundItem>? Found { get; init; }
    /// <summary>For WhatWeFound: advice about uninstalling, for apps known by their name on Windows' list.</summary>
    public List<GuideEntry>? UninstallAdvice { get; init; }
    /// <summary>For Uninstalling.</summary>
    public string? UninstallId { get; init; }
    /// <summary>For PreviewSite.</summary>
    public SitePreview? Preview { get; init; }
    /// <summary>For LookInGroup.</summary>
    public SiteListContents? Contents { get; init; }
    /// <summary>For MakeReport and MakeFeedback: exactly the text that SendReport would send.</summary>
    public string? Report { get; init; }
    /// <summary>For RequestPinReset: a code was emailed. False when the wait was started instead.</summary>
    public bool CodeSent { get; init; }
    /// <summary>For NewAuthenticator: the secret, and the text for the QR code.</summary>
    public string? Secret { get; init; }
    public string? SecretLink { get; init; }
    /// <summary>For ResetPin: the new PIN is waiting for a parent to allow it on a phone, under this id.</summary>
    public string? PinAskId { get; init; }
    /// <summary>For MakeParentAccount: waiting for a parent to allow it on a phone, under this id.</summary>
    public string? AccountAskId { get; init; }
    /// <summary>For ParentAccountInfo, and after a change to it.</summary>
    public ParentAccountInfo? ParentAccount { get; init; }
    /// <summary>For PinResetAnswer and ParentAccountAnswer.</summary>
    public PinAnswer? PinAnswer { get; init; }
    public List<SentSite>? SentSites { get; init; }
    /// <summary>For Antivirus, SetAntivirusPassword and AntivirusNewsSeen.</summary>
    public AntivirusInfo? Antivirus { get; init; }
    /// <summary>For SelfCheck and CheckSelfNow.</summary>
    public SelfCheckInfo? SelfCheck { get; init; }
    /// <summary>For PcFacts, in words (see <see cref="Core.PcFacts"/>).</summary>
    public string? Windows { get; init; }
    public string? AntivirusNames { get; init; }
    /// <summary>How "Stop blocked apps from opening" is going on this PC, in words for a parent. Only given with the PIN.</summary>
    public string? AppRulesNote { get; init; }
    /// <summary>For UndoChange: what happened, for the parent.</summary>
    public string? Said { get; init; }

    /// <summary>For SitesOpen: what to do about each site, showing or in the background. Null when this person isn't covered by the rules.</summary>
    public List<SiteVerdict>? Verdicts { get; init; }

    /// <summary>For FirefoxPage and FirefoxTabs.</summary>
    public FirefoxSearch? FirefoxSearch { get; init; }

    public static IpcResponse Success(StatusInfo? status = null) => new() { Ok = true, Status = status };
    public static IpcResponse Fail(string error) => new() { Ok = false, Error = error };
}

/// <param name="RuleId">The rule that blocked it, or the unlisted id; null for notices while blocking is off.</param>
/// <param name="Site">True for a website, which is blocked in the browser rather than closed.</param>
public sealed record BlockEvent(DateTimeOffset At, string ItemName, string Reason, DateTimeOffset? NextAllowedAt, string? RuleId = null, bool Site = false)
{
    /// <summary>It started by itself, so the child isn't told (see <see cref="QuietStart"/>).</summary>
    public bool Quiet { get; init; }
}

/// <summary>A running app that will be closed soon, so the child can save first.</summary>
/// <param name="Reason">Set when the app is already outside its allowed time and is in its short grace period.</param>
/// <param name="Grace">True during that grace period: the app closes at <paramref name="At"/> unless a parent allows it.</param>
/// <param name="Limit">Its daily time runs out then. That time stops counting while a parent allows it.</param>
public sealed record ClosingSoon(string RuleId, string ItemName, DateTimeOffset At, string? Reason = null, bool Grace = false, bool Limit = false);

/// <param name="At">When the child asked. Items asked for in one go share exactly the same time (see <see cref="Asks"/>).</param>
public sealed record TimeRequest(DateTimeOffset At, string RuleId, string ItemName, int Minutes)
{
    /// <summary>It was still open when the child asked, until this moment, so the minutes asked for come after it.</summary>
    public DateTimeOffset? OpenUntil { get; init; }
}

public sealed record RuleSummary(string Id, string Name, RuleKind Kind, Group Group, string? GroupId = null)
{
    /// <summary>What the parent chose for this one thing on the Homework page. Null when it goes by its group.</summary>
    public bool? AllowInHomework { get; init; }
    /// <summary>Rules with the same name and this are one app to a parent (<see cref="SameApp"/>). Null when only this rule is.</summary>
    public string? Same { get; init; }
}

public sealed record StatusInfo
{
    /// <summary>"Normal", "FreeTime" or "HomeworkMode".</summary>
    public string Mode { get; init; } = "Normal";
    public DateTimeOffset? ModeUntil { get; init; }
    public List<Override> ActiveOverrides { get; init; } = new();
    public List<BlockEvent> RecentBlocks { get; init; } = new();
    public List<TimeRequest> PendingRequests { get; init; } = new();
    public List<RuleSummary> Rules { get; init; } = new();
    public bool PinSet { get; init; }
    public DateTimeOffset? MaintenanceUntil { get; init; }
    public bool Enabled { get; init; }
    public Group DefaultGroup { get; init; } = Group.Blocked;
    /// <summary>Set while FocusGuard is learning, and after that until a parent starts blocking.</summary>
    public LearningInfo? Learning { get; init; }
    /// <summary>Whether the names of unknown programs are sent. Null when a parent hasn't been asked.</summary>
    public bool? SendUnknown { get; init; }
    public DateTimeOffset? SendUnknownFrom { get; init; }
    /// <summary>Each name goes within minutes. False for a parent who said yes when a name still waited a day.</summary>
    public bool SendSoon { get; init; }
    public List<SeenApp> SeenApps { get; init; } = new();
    public List<AppGroup> Groups { get; init; } = new();

    /// <summary>When homework mode runs by itself. Null when no parent has set it.</summary>
    public HomeworkTimes? Homework { get; init; }
    /// <summary>A single app, website or ready-made website group has its own choice for homework mode.</summary>
    public bool HomeworkChoices { get; init; }

    /// <summary>When the homework time running now ends, also while free time that a parent started is on instead. Null outside those times.</summary>
    public DateTimeOffset? HomeworkTimeUntil { get; init; }
    /// <summary>When homework mode next starts by itself. Null when it has no set times, or blocking is off.</summary>
    public DateTimeOffset? HomeworkStartsAt { get; init; }

    /// <summary>What the child's own page shows. It opens without the PIN, so it only holds what a child may see.</summary>
    public DaySummary? Day { get; init; }
    /// <summary>The homework on the child's page. Null while a parent has that list off.</summary>
    public HomeworkCard? HomeworkToDo { get; init; }
    /// <summary>The homework websites a parent can choose from.</summary>
    public List<HomeworkProvider> HomeworkWebsites { get; init; } = new();
    /// <summary>Holidays and one-off days that aren't over yet, soonest first.</summary>
    public List<SpecialDay> SpecialDays { get; init; } = new();

    /// <summary>Daily limits for single websites, and today's numbers for the same ones.</summary>
    public List<SiteLimit> SiteLimits { get; init; } = new();
    public List<SiteLimitToday> SiteLimitsToday { get; init; } = new();
    /// <summary>Extra time for revision. Null until a parent sets it.</summary>
    public RewardPlan? Rewards { get; init; }

    /// <summary>When the PC itself can be used. Null when no parent has set it.</summary>
    public PcHours? PcHours { get; init; }
    /// <summary>Names of the accounts on this PC that FocusGuard limits, and whether there are others.</summary>
    public List<string> LimitedAccounts { get; init; } = new();
    /// <summary>The installed programs have been listed and sorted since FocusGuard started.</summary>
    public bool AppsLookedAt { get; init; }
    public bool OtherAccounts { get; init; }
    /// <summary>The PC's hours allow it to be used now. Also true when no hours are set.</summary>
    public bool PcAllowed { get; init; } = true;
    /// <summary>When the PC's hours next start, while it can't be used.</summary>
    public DateTimeOffset? PcOpensAt { get; init; }
    /// <summary>Set while a parent has locked the limited accounts.</summary>
    public ParentLock? ParentLock { get; init; }
    /// <summary>A parent has stopped this PC taking the parent PIN, from their phone.</summary>
    public bool PinOff { get; init; }
    /// <summary>App groups on set times that are closed now, and when they open again today.</summary>
    public List<ClosedGroup> ClosedNow { get; init; } = new();
    /// <summary>The next time today that a group's times open or close.</summary>
    public NextChange? Next { get; init; }
    /// <summary>Website rules are on and a group such as gambling is blocked, which stays blocked when everything is allowed.</summary>
    public bool SeriousBlocked { get; init; }
    /// <summary>Set for the person asking, when their screen is about to lock.</summary>
    public PcTimeLeft? PcTime { get; init; }
    /// <summary>Blocked apps in this session the tray should ask to close the normal way, before the screen is covered.</summary>
    public List<CloseNormally> CloseNormally { get; init; } = new();

    /// <summary>A website the tray should take a picture of now.</summary>
    public PreviewAsk? PreviewWanted { get; init; }

    /// <summary>Website rules are applied in Chrome and Edge.</summary>
    public bool WebsitesOn { get; init; }
    public Group SiteDefaultGroup { get; init; } = Group.Blocked;
    /// <summary>The browsers' own games are blocked.</summary>
    public bool BrowserGamesOff { get; init; }
    /// <summary>Search engines and YouTube leave out adult results, while the website rules are on.</summary>
    public bool SafeSearchOn { get; init; } = true;
    /// <summary>How many minutes before something closes the child is told.</summary>
    public int ClosingNotice { get; init; } = Core.ClosingNotice.Default;
    /// <summary>The language a parent chose for this PC. Null for the one Windows is in.</summary>
    public string? Language { get; init; }
    public bool NoAiAnswersOn { get; init; }
    /// <summary>The extension it needs is in Chrome's store, so a parent can turn it on.</summary>
    public bool NoAiAnswersReady { get; init; }
    /// <summary>A browser in use doesn't have the extension yet, so Google's results are blocked there.</summary>
    public bool NoAiAnswersWaiting { get; init; }
    public bool? SendSites { get; init; }
    /// <summary>Websites that look fine but are blocked, to ask a parent about.</summary>
    public List<SiteQuestion> SiteQuestions { get; init; } = new();
    /// <summary>Browsers the website rules can't reach are blocked unless listed.</summary>
    public bool OtherBrowsersBlocked { get; init; } = true;
    /// <summary>Settings from before the switch: other browsers follow the website rules switch, so turning rules on blocks them.</summary>
    public bool OtherBrowsersFollowWebsites { get; init; }
    /// <summary>Every website rule, plus opened sites on no list.</summary>
    public List<SiteSummary> Sites { get; init; } = new();
    /// <summary>The ready-made website groups (porn, social media, games and so on).</summary>
    public List<SiteListSummary> SiteLists { get; init; } = new();
    /// <summary>When the ready-made groups were last checked for changes. Null before the first download.</summary>
    public DateTimeOffset? SiteListsUpdated { get; init; }
    /// <summary>What is wrong with the ready-made groups, for the parent, or null when they work.</summary>
    public string? SiteListsProblem { get; init; }

    /// <summary>New games, video and social apps go into those groups by themselves.</summary>
    public bool AutoSortApps { get; init; }
    public bool SiteHistoryOn { get; init; }
    public bool SiteHistoryTold { get; init; }
    public bool SearchWordsOn { get; init; }

    /// <summary>Apps the rules don't always allow are stopped from starting with the PC.</summary>
    public bool StopStartupApps { get; init; }
    /// <summary>The names of the apps stopped that way.</summary>
    public List<string> StartupStopped { get; init; } = new();

    /// <summary>Windows itself refuses to open an app FocusGuard has closed (see <see cref="AppRules"/>).</summary>
    public bool StopAppsOpening { get; init; }

    /// <summary>True for something always allowed, by itself or because its app group is.</summary>
    public bool IsAlways(Group group, string? groupId) =>
        group == Group.Always || (group == Group.Scheduled && Groups.Any(g => g.Id == groupId && g.AlwaysAllowed));

    /// <summary>True for something that is never closed, homework mode included, so there's nothing to ask for or unlock.</summary>
    public bool NeverCloses(Group group, string? groupId) =>
        group == Group.Always || (group == Group.Scheduled && Groups.Any(g => g.Id == groupId && g.AlwaysAllowed && g.InHomework));

    /// <summary>The same for one rule, which a parent may have taken out of homework mode by itself.</summary>
    public bool NeverCloses(RuleSummary rule) => NeverCloses(rule.Group, rule.GroupId) && rule.AllowInHomework != false;

    /// <summary>
    /// The websites with a limit today that nothing else can close, so <see cref="Rules"/> alone would leave them out of what can
    /// be asked for and unlocked.
    /// </summary>
    public IEnumerable<SiteLimitToday> OnlyLimited() =>
        !WebsitesOn ? Array.Empty<SiteLimitToday>() : SiteLimitsToday.Where(l => l.LimitMinutes is not null && !Rules.Any(r => r.Id == l.RuleId && !NeverCloses(r)));

    /// <summary>What choosing this does, for messages: "always allowed", "allowed at Games times" and so on.</summary>
    public string Choice(Group group, string? groupId) => group switch
    {
        Group.Always => "always allowed",
        Group.Scheduled when Groups.FirstOrDefault(g => g.Id == groupId) is { } g => g.AlwaysAllowed ? $"in {g.Name}, always allowed" : $"allowed at {g.Name} times",
        Group.Scheduled => "allowed at set times",
        _ => "blocked",
    };

    /// <summary>Seconds each app group (by id) has been used today, for daily limits.</summary>
    public Dictionary<string, int> UsedToday { get; init; } = new();
    /// <summary>Today's limit in minutes for each limited app group (by id): the school-day or the weekend one.</summary>
    public Dictionary<string, int> LimitToday { get; init; } = new();
    /// <summary>Today so far: apps closed, requests for more time, and "check this" alerts.</summary>
    public int ClosedToday { get; init; }
    public int AskedToday { get; init; }
    public int AlertsToday { get; init; }
    /// <summary>How many things FocusGuard changed by itself that no parent has looked at yet, and when the newest was.</summary>
    public int ChangesUnseen { get; init; }
    public DateTimeOffset? ChangesUpTo { get; init; }
    public List<ClosingSoon> ClosingSoon { get; init; } = new();
    /// <summary>The FocusGuard version running, e.g. "0.2.0".</summary>
    public string AppVersion { get; init; } = "";
    /// <summary>A short line about automatic updates, e.g. "Up to date (checked 14:05)".</summary>
    public string UpdateStatus { get; init; } = "";
    /// <summary>A parent asked for beta versions on this PC.</summary>
    public bool BetaUpdates { get; init; }
    /// <summary>The lists that are updated separately from the program itself, for the About page.</summary>
    public List<ListInUse> Lists { get; init; } = new();
    /// <summary>When FocusGuard last looked for newer ones. Null when it hasn't since it started.</summary>
    public DateTimeOffset? ListsCheckedAt { get; init; }
    /// <summary>A check for newer lists that a parent asked for hasn't finished yet.</summary>
    public bool ListsChecking { get; init; }
    /// <summary>What the last check found, if a parent asked for it (see <see cref="ListCheck"/>). Null after an automatic one.</summary>
    public string? ListsResult { get; init; }
    /// <summary>How much of an update has downloaded (0 to 100), or null when nothing is downloading.</summary>
    public int? UpdatePercent { get; init; }
    /// <summary>The version being installed right now: FocusGuard is about to close and open again. Null otherwise.</summary>
    public string? UpdatingTo { get; init; }
    /// <summary>The parent email, masked (e.g. "m*****@example.com"), or null if none is set.</summary>
    public string? ParentEmailMasked { get; init; }
    /// <summary>
    /// An emailed code isn't enough to change the PIN on this PC: it also needs a parent's OK on a connected phone,
    /// a code from their authenticator app, or a 24 hour wait.
    /// </summary>
    public bool PinResetWaits { get; init; }
    /// <summary>An authenticator app is set up for Forgot PIN.</summary>
    public bool AuthenticatorOn { get; init; }
    /// <summary>A memorable word is set for Forgot PIN.</summary>
    public bool WordSet { get; init; }
    /// <summary>The parent has a Windows account of their own, so the child's is an ordinary one.</summary>
    public bool ParentAccountOn { get; init; }
    /// <summary>When a code will be enough by itself, if that wait has been started.</summary>
    public DateTimeOffset? PinResetAt { get; init; }
    /// <summary>That time has come, by the service's clock (Windows' own may be wrong).</summary>
    public bool PinResetReady { get; init; }
    /// <summary>A new PIN typed at the PC with the right code, waiting for a parent to allow it on a phone.</summary>
    public PinAsk? PinAsk { get; init; }
    /// <summary>A Windows account for the parent, waiting for a parent to allow it on a phone.</summary>
    public AccountAsk? AccountAsk { get; init; }
    /// <summary>Parents' phones that can control this PC.</summary>
    public List<PhoneSummary> Phones { get; init; } = new();
    /// <summary>The names of the PCs that have the same rules as this one.</summary>
    public List<string> SharedWith { get; init; } = new();
}
