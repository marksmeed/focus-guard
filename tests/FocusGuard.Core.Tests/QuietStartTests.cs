using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class QuietStartTests
{
    private static readonly DateTime SignedIn = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
    private const string Helper = @"C:\Program Files\Maker\Helper.exe";
    private const string Explorer = @"C:\Windows\explorer.exe", ServiceHost = @"C:\Windows\System32\svchost.exe", WebView = @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\1\msedgewebview2.exe";

    private static bool Applies(QuietStart quiet, int startedAfter, int? lookedAfter = null, bool listed = false, StartedBy by = StartedBy.Program, int id = 1, string path = Helper) =>
        quiet.Applies(id, _ => listed, SignedIn, SignedIn.AddSeconds(lookedAfter ?? startedAfter + 1),
            () => new Origin(id, new RunningProgram(0, SignedIn.AddSeconds(startedAfter), path), by));

    [Fact]
    public void What_starts_with_the_pc_is_closed_quietly()
    {
        Assert.True(Applies(new QuietStart(), 20));
        Assert.True(Applies(new QuietStart(), 20, listed: true, by: StartedBy.Person)); // Windows opens start-up apps from the desktop too
        Assert.True(Applies(new QuietStart(), 240)); // a slow helper
    }

    [Fact]
    public void An_app_the_child_opens_is_explained()
    {
        Assert.False(Applies(new QuietStart(), 120, by: StartedBy.Person));
        Assert.False(Applies(new QuietStart(), 120, listed: true)); // a blocked game, opened from its launcher
    }

    [Fact]
    public void Later_programs_are_explained_unless_they_keep_starting_themselves()
    {
        var quiet = new QuietStart();
        Assert.False(Applies(quiet, 3600));
        Assert.True(Applies(quiet, 30));
        Assert.True(Applies(quiet, 600));
        Assert.True(Applies(quiet, 1100)); // again within 10 minutes of the last time
        Assert.False(Applies(quiet, 1150, by: StartedBy.Person));
        Assert.False(Applies(quiet, 1150, path: @"C:\Games\Other.exe"));
        Assert.False(Applies(quiet, 1800)); // perhaps a launcher the child used, which has closed itself
    }

    [Fact]
    public void What_windows_starts_is_quiet_at_any_time_unless_the_parent_has_a_rule_for_it()
    {
        Assert.True(Applies(new QuietStart(), 7200, by: StartedBy.Windows)); // an updater, at its set time
        Assert.False(Applies(new QuietStart(), 7200, listed: true, by: StartedBy.Windows));
    }

    [Fact]
    public void An_app_that_was_open_gets_its_warning()
    {
        var quiet = new QuietStart();
        quiet.NoteOpen(1);
        Assert.False(Applies(quiet, 20, 120));
        quiet.KeepOnly(new HashSet<int>());
        Assert.True(Applies(quiet, 20, 120));
    }

    [Fact]
    public void Nothing_is_quiet_when_the_sign_in_time_is_not_known_or_does_not_fit()
    {
        var quiet = new QuietStart();
        Assert.False(quiet.Applies(1, _ => false, null, SignedIn, () => new Origin(1, new RunningProgram(0, SignedIn, Helper), StartedBy.Windows)));
        Assert.False(quiet.Applies(1, _ => false, SignedIn, SignedIn, () => null));
        Assert.False(Applies(quiet, -5, 10));
        Assert.False(Applies(quiet, 20, -10));
    }

    /// <summary>Processes by number: the one that started it, seconds after signing in, and its file.</summary>
    private static Origin? OriginOf(int id, params (int Id, int Parent, int Started, string Path)[] running) =>
        Origin.Of(id, i => running.Where(r => r.Id == i).Select(r => new RunningProgram(r.Parent, SignedIn.AddSeconds(r.Started), r.Path)).FirstOrDefault(), Explorer, ServiceHost);

    [Fact]
    public void Says_what_started_a_program()
    {
        Assert.Equal(StartedBy.Person, OriginOf(9, (1, 0, 0, Explorer), (9, 1, 100, Helper))!.By);
        Assert.Equal(StartedBy.Windows, OriginOf(9, (1, 0, -60, ServiceHost), (9, 1, 100, Helper))!.By);
        Assert.Equal(StartedBy.Program, OriginOf(9, (1, 0, 0, @"C:\Other.exe"), (9, 1, 100, Helper))!.By);
        Assert.Equal(StartedBy.Program, OriginOf(9, (9, 1, 100, Helper))!.By);
        Assert.Equal(StartedBy.Program, OriginOf(9, (1, 0, 200, Explorer), (9, 1, 100, Helper))!.By); // the number was used again
        Assert.Equal(StartedBy.Person, OriginOf(9, (1, 0, -60, ServiceHost), (9, 1, 100, @"C:\Program Files\WindowsApps\Maker.App_1.0_x64__abc\App.exe"))!.By);
        Assert.Null(OriginOf(9));
    }

    [Fact]
    public void The_parts_of_an_app_go_by_the_app()
    {
        var running = new[] { (1, 0, 0, Explorer), (2, 1, 200, Helper), (3, 2, 201, Helper), (4, 2, 202, WebView), (5, 4, 203, WebView) };
        foreach (var part in new[] { 2, 3, 4, 5 })
        {
            var origin = OriginOf(part, running)!;
            Assert.Equal((2, StartedBy.Person), (origin.Id, origin.By));
            Assert.False(new QuietStart().Applies(part, _ => false, SignedIn, SignedIn.AddSeconds(210), () => origin));
        }
    }

    [Fact]
    public void The_web_part_of_an_app_that_was_open_is_not_closed_before_the_app()
    {
        var quiet = new QuietStart();
        quiet.NoteOpen(2);
        var origin = OriginOf(4, (1, 0, -60, ServiceHost), (2, 1, 20, Helper), (4, 2, 250, WebView));
        Assert.False(quiet.Applies(4, _ => false, SignedIn, SignedIn.AddSeconds(260), () => origin));
    }

    [Fact]
    public void A_web_part_left_behind_is_closed_quietly()
    {
        var origin = OriginOf(4, (4, 2, 7000, WebView));
        Assert.True(new QuietStart().Applies(4, _ => false, SignedIn, SignedIn.AddSeconds(7200), () => origin));
    }

    [Fact]
    public void A_web_part_goes_by_the_rule_for_its_app()
    {
        var origin = OriginOf(4, (1, 0, -60, ServiceHost), (2, 1, 7000, Helper), (4, 2, 7001, WebView));
        Assert.False(new QuietStart().Applies(4, p => p == Helper, SignedIn, SignedIn.AddSeconds(7200), () => origin));
        Assert.True(new QuietStart().Applies(4, _ => false, SignedIn, SignedIn.AddSeconds(7200), () => origin));
    }

    private static readonly DateTimeOffset T = new(2026, 12, 23, 8, 0, 30, TimeSpan.Zero);
    private static BlockEvent Closed(string name) => new(T, name, "Blocked", null, "r") { Quiet = true };

    [Fact]
    public void One_message_once_things_settle_and_never_a_second()
    {
        var message = new QuietMessage();
        Assert.Null(message.Next([], T));
        Assert.Null(message.Next([Closed("A"), Closed("a"), Closed("B")], T));
        Assert.Null(message.Next([Closed("C")], T.AddSeconds(15)));
        Assert.Null(message.Next([], T.AddSeconds(30)));
        Assert.Contains("3 programs", message.Next([], T.AddSeconds(35)));
        Assert.Null(message.Next([Closed("D")], T.AddMinutes(1)));
        Assert.Null(message.Next([], T.AddMinutes(5)));
    }

    [Fact]
    public void The_message_does_not_wait_for_ever()
    {
        var message = new QuietMessage();
        for (var s = 0; s < 120; s += 10) Assert.Null(message.Next([Closed("App " + s)], T.AddSeconds(s)));
        Assert.NotNull(message.Next([Closed("Last")], T.AddSeconds(120)));
    }
}
