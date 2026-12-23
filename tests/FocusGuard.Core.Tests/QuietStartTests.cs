using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class QuietStartTests
{
    private static readonly DateTime SignedIn = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
    private const string Helper = @"C:\Program Files\Maker\Helper.exe";

    private static bool Applies(QuietStart quiet, int startedAfter, int? lookedAfter = null, bool listed = false, StartedBy by = StartedBy.Program, int id = 1, string path = Helper) =>
        quiet.Applies(id, path, listed, SignedIn, SignedIn.AddSeconds(startedAfter), SignedIn.AddSeconds(lookedAfter ?? startedAfter + 1), () => by);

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
        Assert.True(Applies(quiet, 3600));
        Assert.False(Applies(quiet, 3700, by: StartedBy.Person));
        Assert.False(Applies(quiet, 3700, path: @"C:\Games\Other.exe"));
    }

    [Fact]
    public void What_windows_starts_is_quiet_at_any_time_unless_the_parent_has_a_rule_for_it()
    {
        Assert.True(Applies(new QuietStart(), 7200, by: StartedBy.Windows)); // an updater, at its set time
        Assert.False(Applies(new QuietStart(), 7200, listed: true, by: StartedBy.Windows));
    }

    [Fact]
    public void An_app_that_was_allowed_gets_its_warning()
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
        Assert.False(quiet.Applies(1, Helper, false, null, SignedIn, SignedIn, () => StartedBy.Program));
        Assert.False(quiet.Applies(1, Helper, false, SignedIn, null, SignedIn, () => StartedBy.Program));
        Assert.False(Applies(quiet, -5, 10));
        Assert.False(Applies(quiet, 20, -10));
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
