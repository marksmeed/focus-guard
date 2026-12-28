using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class AppPartsTests
{
    private const string Mozilla = "CN=Mozilla Corporation, O=Mozilla Corporation, C=US", Other = "CN=x, O=Someone Else Ltd, C=GB";
    private const string Folder = @"C:\Program Files\Mozilla Firefox\", Firefox = Folder + "firefox.exe", Helper = Folder + "crashhelper.exe";
    private const string HelperSays = "Firefox | Firefox | crashhelper.exe | crashhelper";
    private static readonly Rule Rule = new() { Id = "firefox", Name = "Firefox", ExeNames = new() { "firefox.exe" }, Folders = new() { Folder }, Group = Group.Always };

    private static Rule? AppRule(string path = Helper, string? publisher = Mozilla, string says = HelperSays, string? appSigner = Mozilla, string app = Firefox, Rule? rule = null)
    {
        var config = new LimiterConfig { Rules = new() { rule ?? Rule } };
        var engine = new RuleEngine(config, new LimiterState(), TimeZoneInfo.Utc);
        return AppParts.AppRule(path, publisher, says, config.Rules, p => p == app ? appSigner : null, p => engine.MatchApp(new AppInfo(p)));
    }

    [Theory]
    [InlineData("crashhelper.exe", "Firefox | Firefox | crashhelper.exe | crashhelper")]
    [InlineData("updater.exe", "Firefox Software Updater | Firefox | updater.exe | ")]
    [InlineData("opera_autoupdate.exe", "Opera auto-updater | Opera auto-updater | opera_autoupdate.exe | ")]
    [InlineData("opera_autoupdate.exe", " | Opera Internet Browser | opera_autoupdate.exe | ")]
    [InlineData("crashpad_handler.exe", " |  | crashpad_handler.exe | ")]
    [InlineData("CRWindowsClientService.exe", "Adobe Crash Reporter Service | Adobe Crash Reporter |  | ")]
    [InlineData("WsToastNotification.exe", "WsToastNotification | WsToastNotification | WsToastNotification.exe | ")]
    [InlineData("AcrobatNotificationClient.exe", "Notification Manager for Adobe Acrobat |  |  | ")]
    [InlineData("WindowsPackageManagerServer.exe", "WindowsPackageManagerServer.exe | Microsoft Desktop App Installer | WindowsPackageManagerServer.exe | WindowsPackageManagerServer")]
    public void Knows_the_parts_nobody_opens(string file, string says)
    {
        Assert.True(AppParts.IsPart(@"C:\Any\" + file, Other, says));
        Assert.False(AppParts.IsPart(@"C:\Any\" + file, null, says)); // not signed, so it can say anything
    }

    [Theory]
    [InlineData("firefox.exe", "Firefox | Firefox | firefox.exe | firefox")]
    [InlineData("firefox.exe", "Firefox Updater | Firefox | firefox.exe | updater")] // a browser never counts
    [InlineData("chrome.exe", "Google Chrome | Google Chrome | chrome.exe | chrome_exe")]
    [InlineData("CrashBandicoot.exe", "Crash Bandicoot | Crash Bandicoot | CrashBandicoot.exe | ")]
    [InlineData("game.exe", "A Game | Game Updater | game.exe | ")] // only its product name
    [InlineData("updater.exe", "A Game |  | game.exe | ")] // a new file name says nothing
    public void Ordinary_apps_are_not_parts(string file, string says) => Assert.False(AppParts.IsPart(@"C:\Any\" + file, Other, says));

    [Fact]
    public void A_crash_helper_or_updater_goes_with_its_app()
    {
        Assert.Equal("firefox", AppRule()?.Id);
        Assert.Equal("firefox", AppRule(Folder + "updater.exe", says: "Firefox Software Updater | Firefox | updater.exe | ")?.Id);
        Assert.Equal("firefox", AppRule(Folder + @"parts\crashhelper.exe")?.Id);
    }

    [Fact]
    public void Only_when_the_same_company_signed_both()
    {
        Assert.Null(AppRule(publisher: null));
        Assert.Null(AppRule(publisher: Other));
        Assert.Null(AppRule(appSigner: null)); // the app isn't there, or isn't signed
        Assert.Null(AppRule(appSigner: Other));
    }

    [Fact]
    public void Not_from_another_folder_or_for_other_programs()
    {
        Assert.Null(AppRule(@"C:\Users\sam\Downloads\crashhelper.exe"));
        Assert.Null(AppRule(@"C:\crashhelper.exe"));
        Assert.Null(AppRule(Folder + "other.exe", says: "Other | Firefox | other.exe | "));
        Assert.Null(AppRule(Folder + "notes.exe", says: "Firefox notification | Firefox | notes.exe | ")); // closed quietly, but on no list
        Assert.Null(AppRule(rule: Rule with { SignedBy = new() { "O=Someone Else Ltd" } })); // the rule itself doesn't cover this copy
    }

    [Fact]
    public void Closed_without_a_message_unless_opened_from_the_desktop()
    {
        static Origin From(StartedBy by, string path = Helper) => new(1, new RunningProgram(0, DateTime.UtcNow, path), by);
        var quiet = new QuietStart();
        quiet.NoteOpen(1);
        Assert.True(quiet.AppliesToPart(From(StartedBy.Program)));
        Assert.True(quiet.AppliesToPart(From(StartedBy.Windows)));
        Assert.False(quiet.AppliesToPart(From(StartedBy.Person)));
        Assert.True(quiet.AppliesToPart(From(StartedBy.Person, @"C:\Program Files\WindowsApps\Maker.Notes_1.0.0.0_x64__abc\notes.exe"))); // Windows starts these for the person
        Assert.False(quiet.AppliesToPart(null));
        // A download the child opened from a browser is explained, but not the browser's own helper.
        const string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        Assert.False(quiet.AppliesToPart(From(StartedBy.Program, @"C:\Games\updater.exe") with { Starter = chrome }));
        Assert.True(quiet.AppliesToPart(From(StartedBy.Program) with { Starter = Firefox }));
    }

    [Fact]
    public void A_part_is_not_waiting_to_be_sorted()
    {
        var seen = new SeenAppsTracker();
        seen.Observe(1, Helper, null, Group.Blocked, DateTimeOffset.UtcNow, partOf: "firefox");
        Assert.False(seen.Find(Helper)!.IsUnsorted);
        Assert.True((seen.Find(Helper)! with { Installed = true }).IsUnsorted); // people can open it from the Start menu
        seen.Observe(1, Helper, null, Group.Blocked, DateTimeOffset.UtcNow);
        Assert.True(seen.Find(Helper)!.IsUnsorted);
    }
}
