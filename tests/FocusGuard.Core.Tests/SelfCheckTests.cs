using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SelfCheckTests
{
    private static SelfCheckResult Result(params (string Id, bool? Ok)[] items) => new(DateTimeOffset.Now, items.Select(i => new SelfCheckItem(i.Id, i.Ok)).ToList());

    [Fact]
    public void What_was_not_tried_is_left_out()
    {
        var result = Result((SelfCheck.Start, false), (SelfCheck.Close, null), (SelfCheck.Guard, true));
        Assert.Equal(new[] { ("Can start programs", false, "No"), ("Backup service is running", true, "Yes") }, SelfCheck.Lines(result));
        Assert.Equal("One thing isn’t working.", SelfCheck.Summary(result));
        Assert.Equal("Everything works.", SelfCheck.Summary(Result((SelfCheck.Close, true), (SelfCheck.Icon, null))));
        Assert.Equal("PC is offline", SelfCheck.Lines(new(DateTimeOffset.Now, new() { new(SelfCheck.Website, false, "PC is offline") }))[0].Said);
    }

    [Fact]
    public void A_parent_is_told_after_two_failures_in_a_row_and_when_it_works_again()
    {
        var trouble = new SelfCheckTrouble();
        Assert.Empty(trouble.Look(Result((SelfCheck.Close, false))).Failing);
        Assert.Empty(trouble.Look(Result((SelfCheck.Close, true))).Fixed); // Only once, so nobody was told.
        trouble.Look(Result((SelfCheck.Close, false)));
        Assert.Equal(new[] { SelfCheck.Close }, trouble.Look(Result((SelfCheck.Close, false))).Failing);
        Assert.Empty(trouble.Look(Result((SelfCheck.Close, null))).Fixed); // Not tried says nothing.
        Assert.Equal(new[] { SelfCheck.Close }, trouble.Look(Result((SelfCheck.Close, true))).Fixed);
        Assert.Empty(trouble.Look(Result((SelfCheck.Close, true))).Fixed);
    }

    private static string Event(int id, string data) => $"""
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>{id}</EventID><TimeCreated SystemTime='2026-12-21T16:02:03.1234567Z'/></System>{data}</Event>
        """;

    private static string Rule(string program, string action = "2", string active = "1", string direction = "2") =>
        $"<EventData><Data Name='RuleName'>x</Data><Data Name='ApplicationPath'>{program}</Data><Data Name='Action'>{action}</Data><Data Name='Active'>{active}</Data><Data Name='Direction'>{direction}</Data></EventData>";

    private const string Ours = @"C:\Program Files\FocusGuard\FocusGuard.Service.exe";

    [Theory]
    [InlineData(2004)]
    [InlineData(2071)]
    [InlineData(2097)]
    public void A_firewall_rule_that_blocks_FocusGuard_is_found(int id)
    {
        Assert.Equal(StoppedBy.Firewall, WindowsLogs.Read(Event(id, Rule(Ours)))?.By);
        Assert.Null(WindowsLogs.Read(Event(id, Rule(Ours, action: "3"))));
        Assert.Null(WindowsLogs.Read(Event(id, Rule(Ours, active: "0"))));
        Assert.Null(WindowsLogs.Read(Event(id, Rule(Ours, direction: "1"))));
        Assert.Null(WindowsLogs.Read(Event(id, Rule(@"C:\Games\game.exe"))));
    }

    [Theory]
    [InlineData(1121)]
    [InlineData(1123)]
    public void Defender_stopping_FocusGuard_is_found_but_not_others(int id)
    {
        Assert.Equal(StoppedBy.Defender, WindowsLogs.Read(Event(id, $"<EventData><Data Name='Process Name'>{Ours}</Data></EventData>"))?.By);
        Assert.Null(WindowsLogs.Read(Event(id, @$"<EventData><Data Name='Process Name'>C:\x.exe</Data><Data Name='Path'>{Ours}</Data></EventData>")));
    }

    [Fact]
    public void An_app_rule_that_stops_FocusGuard_is_found_and_described()
    {
        var found = WindowsLogs.Read(Event(8004, @"<UserData><RuleAndFileData xmlns='x'><FilePath>%PROGRAMFILES%\FOCUSGUARD\FOCUSGUARD.TRAY.EXE</FilePath></RuleAndFileData></UserData>"));
        Assert.Equal(new DateTime(2026, 12, 21, 16, 2, 3), found!.At.UtcDateTime, TimeSpan.FromSeconds(1));
        Assert.Equal("Windows' log says that an app rule stopped FocusCollie (Mon 16:02).", WindowsLogs.Describe(found, new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Anything_else_is_passed_over()
    {
        Assert.Null(WindowsLogs.Read("not xml"));
        Assert.Null(WindowsLogs.Read("<Event/>"));
        Assert.Null(WindowsLogs.Read(Event(9999, Rule(Ours))));
        Assert.StartsWith("*[System[(EventID=1 or EventID=2) and TimeCreated[timediff(@SystemTime) <= 604800000]]]", WindowsLogs.Query(new[] { 1, 2 }, TimeSpan.FromDays(7)));
    }
}
