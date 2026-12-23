using System.Xml.Linq;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class StartupAppsTests
{
    private static Func<string, bool> Files(params string[] files) => f => files.Contains(f, StringComparer.OrdinalIgnoreCase);

    [Theory]
    [InlineData(@"""C:\Program Files (x86)\Steam\steam.exe"" -silent", @"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe -silent", @"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam", @"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData(@"C:/Program Files (x86)/Steam/steam.exe", @"C:\Program Files (x86)\Steam\steam.exe")]
    public void Finds_the_program_in_a_command(string command, string program) =>
        Assert.Equal(new StartupCommand(program), StartupApps.Read(command, Files(@"C:\Program Files (x86)\Steam\steam.exe")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"""C:\Games\game.exe")]
    [InlineData(@"C:\Gone\gone.exe -x")]
    [InlineData(@"\\server\share\game.exe")]
    [InlineData("game.exe")]
    public void Leaves_a_command_it_cannot_judge(string? command) =>
        Assert.Null(StartupApps.Read(command, f => !f.Contains("Gone")));

    [Fact]
    public void Finds_the_app_an_updater_opens() => Assert.Equal("Discord.exe",
        StartupApps.Read(@"""C:\Users\Sam\AppData\Local\Discord\Update.exe"" --processStart Discord.exe", _ => true)?.Starts);

    [Fact]
    public void Stops_apps_that_are_not_always_allowed()
    {
        static Rule App(string exe, Group group) => new() { Id = exe, Name = exe, Group = group, ExeNames = new() { exe } };
        var config = new LimiterConfig { DefaultGroup = Group.Always, OtherBrowsersBlocked = true, Rules = new() { App("a.exe", Group.Always), App("s.exe", Group.Scheduled), App("b.exe", Group.Blocked) } };
        bool Stop(LimiterConfig c, string exe) => StartupApps.ShouldStop(new RuleEngine(c, new LimiterState()), new AppInfo(@"C:\Apps\" + exe));

        Assert.False(Stop(config, "a.exe"));
        Assert.True(Stop(config, "s.exe"));
        Assert.True(Stop(config, "b.exe"));
        Assert.False(Stop(config, "new.exe"));
        Assert.True(Stop(config with { DefaultGroup = Group.Blocked }, "new.exe"));
        Assert.True(Stop(config, "firefox.exe"));
        Assert.False(Stop(config with { OtherBrowsersBlocked = false }, "firefox.exe"));
    }

    [Theory]
    //          stop   parent noted  off    ours
    [InlineData(true, false, false, false, false, StartupStep.Stop)]
    [InlineData(true, false, true, true, true, StartupStep.Leave)]
    [InlineData(true, false, true, false, false, StartupStep.Stop)]     // Turned back on in Task Manager.
    [InlineData(true, false, false, true, false, StartupStep.Leave)]    // Already off: not ours to put back later.
    [InlineData(true, true, true, true, true, StartupStep.Lend)]
    [InlineData(true, true, true, false, false, StartupStep.Leave)]
    [InlineData(true, true, false, false, false, StartupStep.Leave)]
    [InlineData(true, true, true, true, false, StartupStep.Leave)]      // The parent turned it off themselves.
    [InlineData(false, false, true, true, true, StartupStep.PutBack)]
    [InlineData(false, false, true, true, false, StartupStep.Forget)]   // Turned off in Task Manager since.
    [InlineData(false, false, true, false, false, StartupStep.Forget)]
    [InlineData(false, false, false, true, true, StartupStep.Leave)]
    [InlineData(false, false, false, false, false, StartupStep.Leave)]
    public void Decides_what_to_do(bool stop, bool parentHere, bool noted, bool off, bool ours, StartupStep expected) =>
        Assert.Equal(expected, StartupApps.Decide(stop, parentHere, noted, off, ours));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)] // The parent turned "always allowed" off, so it has times like any other group.
    public void An_app_in_a_group_that_is_always_allowed_may_start_with_the_PC(bool always, bool stop)
    {
        var config = DefaultConfig.AddKnownFolders(AppGroups.Ensure(DefaultConfig.Create())) with { Enabled = true, DefaultGroup = Group.Blocked };
        config = config with { Groups = config.Groups.Select(g => g.Id == AppGroups.UtilitiesId ? g with { AlwaysAllowed = always } : g).ToList() };
        var drive = config.Rules.Single(r => r.Id == "google-drive");
        Assert.Equal(AppGroups.UtilitiesId, drive.GroupId);
        var engine = new RuleEngine(config, new LimiterState());
        var app = new AppInfo(@"C:\Program Files\Google\Drive File Stream\1.0\GoogleDriveFS.exe", "CN=x, O=Google LLC");
        Assert.Equal("google-drive", engine.MatchApp(app)?.Id);
        Assert.Equal(stop, StartupApps.ShouldStop(engine, app));
    }

    [Fact]
    public void Leaves_a_program_that_is_waiting_to_be_checked()
    {
        const string path = @"C:\Program Files\Printer\status.exe";
        var before = new LimiterConfig { Enabled = true, DefaultGroup = Group.Blocked };
        var (config, _) = RunningScan.LeaveOpen(before, new[] { new FoundProgram(path, "Printer status", null, "AB12") });
        bool Stop(LimiterConfig c, string? print) => StartupApps.ShouldStop(new RuleEngine(c, new LimiterState()), new AppInfo(path, null, print));

        Assert.True(Stop(before, "AB12"));
        Assert.False(Stop(config, "AB12"));
        Assert.True(Stop(config, "CD34")); // Another file put in its place.
    }

    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0", true)]
    [InlineData("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", true)]
    [InlineData("../Users/Sam/x_abc", false)]
    [InlineData(@"..\x_abc", false)]
    [InlineData("a*_abc", false)]
    [InlineData("a_b_c", false)]
    [InlineData("a_b\n", false)]
    [InlineData("nothing", false)]
    public void Knows_a_package_family_name(string name, bool expected) => Assert.Equal(expected, StartupApps.IsPackageFamily(name));

    [Fact]
    public void Reads_a_store_packages_startup_tasks()
    {
        var manifest = XDocument.Parse("""
            <Package xmlns="p" xmlns:desktop="d" xmlns:uap5="u"><Applications>
              <Application Id="A" Executable="App/Music.exe"><Extensions>
                <desktop:Extension Category="windows.startupTask" Executable="App\Start.exe"><desktop:StartupTask TaskId="Music" Enabled="true"/></desktop:Extension>
                <uap5:Extension Category="windows.startupTask"><uap5:StartupTask TaskId="Other"/></uap5:Extension>
              </Extensions></Application></Applications></Package>
            """);
        Assert.Equal(new[] { new StorePackageStartup("Music", @"C:\W\M\App\Start.exe"), new StorePackageStartup("Other", @"C:\W\M\App\Music.exe") },
            StartupApps.InManifest(manifest, @"C:\W\M"));
    }

    [Theory]
    [InlineData(@"C:\Games\Steam\steam.exe", Group.Blocked, true)]
    [InlineData(@"c:\games\steam\STEAM.exe", Group.Scheduled, true)]
    [InlineData(@"C:\Games\Steam\steam.exe", Group.Always, false)] // Just allowed.
    [InlineData(@"C:\Games\Other\steam.exe", Group.Blocked, false)]
    // A Store app's own starter, and another version of it.
    [InlineData(@"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.3.0.0_x64__zpdnekdrzrea0\Spotify.exe", Group.Blocked, true)]
    [InlineData(@"C:\Program Files\WindowsApps\SpotifyAB.Other_1.3.0.0_x64__zpdnekdrzrea0\Spotify.exe", Group.Blocked, false)]
    public void Says_which_apps_wont_start_with_the_PC(string path, Group group, bool expected)
    {
        var stopped = new[] { @"C:\Games\Steam\steam.exe", @"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.2.0.0_x64__zpdnekdrzrea0\SpotifyStartupTask.exe" };
        Assert.Equal(expected, StartupApps.IsStopped(new SeenApp { Path = path, Group = group }, stopped));
        Assert.False(StartupApps.IsStopped(new SeenApp { Path = path, Group = Group.Scheduled, GroupAlways = true }, stopped));
    }

    /// <summary>With apps on no list allowed, a browser the website rules can't reach is still blocked, so the Apps page must say so.</summary>
    [Theory]
    [InlineData(true, Group.Blocked)]
    [InlineData(false, Group.Always)]
    public void A_blocked_browser_on_no_list_is_shown_as_stopped(bool othersBlocked, Group expected)
    {
        const string path = @"C:\Program Files\Mozilla Firefox\firefox.exe";
        var engine = new RuleEngine(new LimiterConfig { DefaultGroup = Group.Always, OtherBrowsersBlocked = othersBlocked }, new LimiterState());
        var app = new SeenApp { Path = path, Group = engine.GroupForPath(null, path) };
        Assert.Equal(expected, app.Group);
        Assert.Equal(othersBlocked, StartupApps.IsStopped(app, new[] { path }));
        Assert.Equal(Group.Always, engine.GroupForPath(null, @"C:\Games\a.exe"));
    }

    [Fact]
    public void Notes_keep_the_name_and_the_program()
    {
        var note = StartupNote.Read(new StartupNote(new byte[] { 2, 0 }, "A|B; C", @"C:\Games\a.exe").Write())!;
        Assert.Equal(new byte[] { 2, 0 }, note.Before);
        Assert.Equal(("A|B; C", @"C:\Games\a.exe"), (note.ShownName, note.Program));
        // From before the program was noted.
        var old = StartupNote.Read("0200;Steam")!;
        Assert.Equal(("Steam", null), (old.ShownName, old.Program));
        Assert.Equal("0200;Steam", old.Write());
        Assert.Empty(StartupNote.Read("zz;Steam")!.Before);
        Assert.Null(StartupNote.Read("nothing"));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Steam", "Steam")]
    [InlineData("Steam|Discord|steam", "Discord and Steam")]
    [InlineData("E|D|C|B|A", "A, B, C and 2 more")]
    public void Names_the_apps(string names, string expected) =>
        Assert.Equal(expected, StartupApps.Names(names.Split('|', StringSplitOptions.RemoveEmptyEntries)));

    private static ScheduledProgram? Task(string principal, string actions) => ScheduledProgram.Read(System.Xml.Linq.XDocument.Parse(
        $"<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Principals><Principal id=\"Author\">{principal}</Principal></Principals><Actions Context=\"Author\">{actions}</Actions></Task>"));

    private const string Person = "<UserId>S-1-5-21-1-2-3-1001</UserId><LogonType>InteractiveToken</LogonType>";
    private const string Opens = "<Exec><Command>\"C:\\Apps\\up date.exe\"</Command><Arguments>--quiet</Arguments></Exec>";

    [Fact]
    public void Reads_the_program_a_scheduled_task_opens_for_the_person()
    {
        Assert.Equal(new ScheduledProgram("S-1-5-21-1-2-3-1001", "\"C:\\Apps\\up date.exe\"", "--quiet"), Task(Person, Opens));
        Assert.Null(Task("<GroupId>S-1-5-32-545</GroupId>", Opens)!.User); // whoever is signed in
    }

    [Theory]
    [InlineData("<UserId>S-1-5-18</UserId>", Opens)] // as Windows
    [InlineData("<UserId>S-1-5-21-1-2-3-1001</UserId><LogonType>Password</LogonType>", Opens)]
    [InlineData("<UserId>S-1-5-21-1-2-3-1001</UserId><LogonType>S4U</LogonType>", Opens)]
    [InlineData(Person, Opens + Opens)]
    [InlineData(Person, "<ComHandler><ClassId>{0}</ClassId></ComHandler>")]
    [InlineData(Person, "<Exec><Command> </Command></Exec>")]
    [InlineData("", Opens)]
    public void Leaves_other_scheduled_tasks_alone(string principal, string actions) => Assert.Null(Task(principal, actions));
}
