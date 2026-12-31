using System.Text;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

/// <summary>The lessons on the child's page. Every lesson here is made up.</summary>
public class SchoolLessonsTests
{
    // Tuesday 12 Jan 2027, UTC.
    private static DateTimeOffset At(int hour, int day = 12) => new(2027, 1, day, hour, 0, 0, TimeSpan.Zero);
    private static DateOnly Jan(int day) => new(2027, 1, day);
    private static HomeworkProviders Known => HomeworkProviders.BuiltIn;
    private static LessonsReading Go => Known.Find("go4schools")!.Reading!.Lessons!;

    private static LessonsPageLesson L(string from, string to, string subject, string room = "M4") => new() { From = from, To = to, Subject = subject, Room = room };
    private static LessonsPageDay Day(string name, params LessonsPageLesson[] lessons) => new() { Day = name, Lessons = lessons.ToList() };
    private static LessonsPageDay Closed(string name) => new() { Day = name, Closed = true };
    private static LessonsPage Week(string week, params LessonsPageDay[] days) => new() { Week = week, Days = days.ToList() };
    private static readonly string[] Names = { "Mo", "Tu", "We", "Th", "Fr" };
    private static LessonsPage Usual(string week = "Mon, 11 Jan 2027 - Fri, 15 Jan 2027") => Week(week, Names.Select(n => Day(n, L("08:50", "09:50", $"Maths {n}"), L("14:00", "15:00", "Art", ""))).ToArray());

    private static LimiterConfig On() => ChildHomework.AddSource(ChildHomework.SetOn(new LimiterConfig(), true), Known, "go4schools", null);
    private static HomeworkBook Take(LimiterConfig config, HomeworkBook book, List<SchoolDay>? lessons, DateTimeOffset now, string child = "") =>
        ChildHomework.Take(book, config, Known, new() { Source = "go4schools", Stamp = config.HomeworkList!.Sources.Single(s => s.Child == child).Stamp, Lessons = lessons }, now, TimeZoneInfo.Utc);
    private static HomeworkCard All(LimiterConfig config, HomeworkBook book, DateTimeOffset now) => ChildHomework.Card(config, book, Known, now, TimeZoneInfo.Utc)!;
    private static LessonsCard Card(HomeworkBook book, DateTimeOffset now, LimiterConfig config) => Assert.Single(All(config, book, now).Lessons);
    private static LessonsCard Card(List<SchoolDay> lessons, DateTimeOffset now, DateTimeOffset? read = null)
    {
        var config = On();
        return Card(Take(config, new(), lessons, read ?? now), now, config);
    }

    [Fact]
    public void AWeekOnThePageBecomesDays()
    {
        var days = SchoolLessons.FromPage(Go, Usual())!;
        Assert.Equal(new[] { 11, 12, 13, 14, 15 }, days.Select(d => d.Date.Day));
        Assert.Equal(new Lesson(new(8, 50), new(9, 50), "Maths Tu", "M4"), days[1].Lessons[0]);
        Assert.Equal("", days[1].Lessons[1].Room);
        Assert.True(SchoolLessons.FromPage(Go, Week("Mon, 28 Dec 2026 - Fri, 1 Jan 2027", Names.Select(Closed).ToArray()))!.All(d => d.Closed));
        // A day that isn't on the page doesn't move the others.
        Assert.Equal(new[] { 11, 14 }, SchoolLessons.FromPage(Go, Week("Mon, 11 Jan 2027 - Fri, 15 Jan 2027", Closed("Mo"), Closed("Th")))!.Select(d => d.Date.Day));
        // "Sep" is "Sept" in British English.
        Assert.Equal(new DateOnly(2027, 9, 6), SchoolLessons.FromPage(Go, Week("Mon, 6 Sep 2027 - Fri, 10 Sep 2027", Closed("Mo")))![0].Date);
        Assert.Equal(new DateOnly(2027, 9, 6), SchoolLessons.FromPage(Go, Week("Mon, 6 Sept 2027 - Fri, 10 Sept 2027", Closed("Mo")))![0].Date);
    }

    [Fact]
    public void AWeekThatIsNotAsExpectedIsNotUsed()
    {
        const string week = "Mon, 11 Jan 2027 - Fri, 15 Jan 2027";
        foreach (var page in new[]
                 {
                     Week("This week", Closed("Mo")), Week(week), Week(week, Closed("")), Week(week, Closed("T")), Week(week, Closed("Mo"), Closed("Mo")), Week(week, Closed("Xy")),
                     Week(week, Day("Mo", L("soon", "09:50", "Maths"))), Week(week, Day("Mo", L("08:50", "", "Maths"))), Week(week, Day("Mo", L("09:50", "08:50", "Maths"))), Week(week, Day("Mo", L("08:50", "09:50", " "))),
                 }) Assert.Null(SchoolLessons.FromPage(Go, page));
    }

    [Fact]
    public void TodayAndTomorrowAreShown()
    {
        var card = Card(SchoolLessons.FromPage(Go, Usual())!, At(12));
        Assert.Equal("From GO 4 Schools", card.From);
        Assert.Equal(("Today, Tuesday", null), (card.Today.Title, card.Today.Text));
        Assert.Equal(new LessonLine[] { new("08:50", "Maths Tu", "M4", true), new("14:00", "Art", "", false) }, card.Today.Lessons);
        Assert.Equal(("Tomorrow, Wednesday", null), (card.Next.Title, card.Next.Text));
        Assert.Equal(new LessonLine[] { new("08:50", "Maths We", "M4", false), new("14:00", "Art", "", false) }, card.Next.Lessons);
    }

    [Fact]
    public void OnAFridayTheNextSchoolDayIsMonday()
    {
        var friday = SchoolLessons.FromPage(Go, Usual())!;
        var both = friday.Concat(SchoolLessons.FromPage(Go, Usual("Mon, 18 Jan 2027 - Fri, 22 Jan 2027"))!).ToList();
        Assert.Equal("Monday", Card(both, At(16, 15)).Next.Title);
        var saturday = Card(both, At(16, 16));
        Assert.Equal(("Today, Saturday", "It’s the weekend."), (saturday.Today.Title, saturday.Today.Text));
        Assert.Equal("Tomorrow, Monday", Card(both, At(16, 17)).Next.Title);
    }

    [Fact]
    public void ItSaysWhyThereIsNoSchoolToday()
    {
        var days = SchoolLessons.FromPage(Go, Usual())!;
        Assert.Null(Card(days, At(12)).NoSchool);
        Assert.Null(Card(days, At(23)).NoSchool); // Over, but there was school.
        days[1] = days[1] with { Lessons = new() };
        Assert.Equal("No lessons today on GO 4 Schools", Card(days, At(12)).NoSchool);
        days[1] = days[1] with { Closed = true };
        Assert.Equal("School is closed today", Ipc.Deserialize<LessonsCard>(Ipc.Serialize(Card(days, At(12))))!.NoSchool);
        Assert.Equal("It’s the weekend", Card(days, At(12, 16)).NoSchool);
        // Not known is never the same as no school.
        Assert.Null(Card(days.Where(d => d.Date.Day != 12).ToList(), At(12)).NoSchool);
        Assert.Null(Card(new(), At(12)).NoSchool);
    }

    [Fact]
    public void ItReadsToTheEndOfNextWeek()
    {
        var one = SchoolLessons.FromPage(Go, Usual())!;
        var two = one.Concat(SchoolLessons.FromPage(Go, Usual("Mon, 18 Jan 2027 - Fri, 22 Jan 2027"))!).ToList();
        for (var day = 11; day <= 17; day++)
        {
            Assert.False(SchoolLessons.HasEnough(one, Jan(day)));
            Assert.True(SchoolLessons.HasEnough(two, Jan(day)));
        }
        Assert.False(SchoolLessons.HasEnough(two, Jan(18)));
        // Closed next week as well, so it goes on to the day school is back.
        Assert.False(SchoolLessons.HasEnough(two.Select(d => d with { Lessons = new() }).ToList(), Jan(15)));
    }

    [Fact]
    public void TheChildCanLookAtLaterDays()
    {
        var days = SchoolLessons.FromPage(Go, Usual())!.Concat(SchoolLessons.FromPage(Go, Usual("Mon, 18 Jan 2027 - Fri, 22 Jan 2027"))!).ToList();
        days[4] = days[4] with { Closed = true, Lessons = new() };
        var card = Ipc.Deserialize<LessonsCard>(Ipc.Serialize(Card(days, At(12))))!;
        // One after the other, without the weekend and the day school is closed.
        Assert.Equal(new[] { "Tomorrow, Wednesday", "Thursday", "Monday", "Tuesday 19 January", "Wednesday 20 January", "Thursday 21 January", "Friday 22 January" }, card.Later.Select(d => d.Title));
        Assert.Equal(card.Next.Date, card.Later[0].Date);
        // Every day that is known, for the lock screen.
        Assert.Equal(new int?[] { 12, 13, 14, 15, 18, 19, 20, 21, 22 }, card.Days.Select(d => d.Date?.Day));
        Assert.Equal("School is closed.", card.Days[3].Text);
        Assert.Equal(16, Card(days, At(12, 16)).Days[0].Date?.Day);
        Assert.Empty(Card(new(), At(12)).Later);
    }

    [Fact]
    public void InTheHolidaysItSaysWhenSchoolIsBack()
    {
        var now = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
        var closed = new[] { "Mon, 21 Dec 2026 - Fri, 25 Dec 2026", "Mon, 28 Dec 2026 - Fri, 1 Jan 2027" }.SelectMany(w => SchoolLessons.FromPage(Go, Week(w, Names.Select(Closed).ToArray()))!).ToList();
        var card = Card(closed.Concat(SchoolLessons.FromPage(Go, Usual("Mon, 4 Jan 2027 - Fri, 8 Jan 2027"))!).ToList(), now);
        Assert.Equal("School is closed.", card.Today.Text);
        Assert.Equal(("Monday 4 January", 2), (card.Next.Title, card.Next.Lessons.Count));
        // Longer than it looks ahead.
        card = Card(closed, now);
        Assert.Equal(("Next school day", "No lessons up to Friday 1 January."), (card.Next.Title, card.Next.Text));
    }

    [Fact]
    public void ItNeverSaysThereAreNoLessonsWhenItDoesNotKnow()
    {
        var config = On();
        Assert.Empty(All(config, new(), At(12)).Lessons); // Nobody has signed in.
        var card = Card(Take(config, new(), null, At(12)), At(12), config);
        Assert.Equal((card.Today.Text, card.Next.Text), ("Not here yet. FocusCollie tries again by itself.", "Not here yet. FocusCollie tries again by itself."));
        // The website's own empty day.
        Assert.Equal("No lessons on GO 4 Schools.", Card(SchoolLessons.FromPage(Go, Week("Mon, 11 Jan 2027 - Fri, 15 Jan 2027", Day("Tu")))!, At(12)).Today.Text);
    }

    [Fact]
    public void AFailedReadKeepsTheOnesFromBefore()
    {
        var config = On();
        var book = Take(config, new(), SchoolLessons.FromPage(Go, Usual()), At(12));
        book = Take(config, book, null, At(9, 13));
        book = Take(config, book, new(), At(9, 13));
        book = ChildHomework.Take(book, config, Known, new() { Source = "go4schools", Stamp = config.HomeworkList!.Sources[0].Stamp, Problem = HomeworkProblem.SignIn }, At(10, 13), TimeZoneInfo.Utc);
        var card = Card(book, At(12, 13), config);
        Assert.Equal("From GO 4 Schools, checked yesterday", card.From);
        Assert.Equal("Maths We", card.Today.Lessons[0].Subject);
        Assert.Equal(At(12), All(config, book, At(12, 13)).Sources[0].LessonsAt);
        Assert.Equal("From GO 4 Schools, checked 12 January", Card(book, At(12, 14), config).From);
    }

    [Fact]
    public void AShorterReadKeepsTheLaterDays()
    {
        var config = On();
        var (first, second) = (SchoolLessons.FromPage(Go, Usual())!, SchoolLessons.FromPage(Go, Usual("Mon, 18 Jan 2027 - Fri, 22 Jan 2027"))!);
        var book = Take(config, new(), first.Concat(second).ToList(), At(9, 15));
        book = Take(config, book, first.Select(d => d with { Lessons = new() }).ToList(), At(12, 15));
        var card = Card(book, At(12, 15), config);
        Assert.Empty(card.Today.Lessons);
        Assert.Equal(("Monday", 2), (card.Next.Title, card.Next.Lessons.Count));
    }

    [Fact]
    public void WhatIsSentIsOnlyEverShortPlainText()
    {
        var config = On();
        var day = new SchoolDay { Date = Jan(12), Lessons = { new(new(14, 0), new(15, 0), new string('a', 500) + "\n", "x\u202e\ty"), new(new(9, 0), new(10, 0), "First", null!) } };
        var card = Card(Take(config, new(), new() { day, day, day with { Date = Jan(11) }, day with { Date = new(2030, 1, 1) } }, At(12)), At(12), config);
        Assert.Equal(new[] { "First", new string('a', 39) + "…" }, card.Today.Lessons.Select(l => l.Subject));
        Assert.Equal(new[] { "", "x y" }, card.Today.Lessons.Select(l => l.Room));
        Assert.Equal("Next school day", card.Next.Title);
        var many = Enumerable.Range(0, 400).Select(i => day with { Date = Jan(12).AddDays(i) }).ToList();
        Assert.Empty(Take(config, new(), many, At(12)).Lessons);
        Assert.Empty(Take(config, new(), new() { day with { Lessons = null! } }, At(12)).Lessons);
        Assert.Empty(Take(config, new(), new() { null! }, At(12)).Lessons);
    }

    [Fact]
    public void EachChildHasTheirOwnLessonsAndTheyGoWithTheWebsite()
    {
        var config = ChildHomework.SetChild(On(), null, "Ben", "Sam");
        var ben = config.HomeworkList!.Children[1].Id;
        config = ChildHomework.AddSource(config, Known, "go4schools", null, ben);
        var book = Take(config, new(), SchoolLessons.FromPage(Go, Usual()), At(12), ben);
        Assert.Empty(All(config, book, At(12)).For("").Lessons);
        Assert.Single(All(config, book, At(12)).For(ben).Lessons);
        Assert.Single(ChildHomework.Keep(book, ChildHomework.RemoveChild(config, "")).Lessons);
        Assert.Empty(ChildHomework.Keep(book, ChildHomework.RemoveChild(config, ben)).Lessons);
        Assert.Empty(ChildHomework.Keep(book, ChildHomework.RemoveSource(config, "go4schools", ben)).Lessons);
    }

    [Fact]
    public void LessonsSurviveBeingSavedAndSent()
    {
        var config = On();
        var book = Take(config, new(), SchoolLessons.FromPage(Go, Usual()), At(12));
        Assert.Equal(Ipc.Serialize(book), Ipc.Serialize(Ipc.Deserialize<HomeworkBook>(Ipc.Serialize(book))));
        // Kept by the version before there were lessons.
        Assert.Empty(Ipc.Deserialize<HomeworkBook>("""{"tasks":[]}""")!.Lessons);
    }

    [Fact]
    public void AListWithHalfTheLessonsPartIsRefused()
    {
        var json = Encoding.UTF8.GetString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Known));
        Assert.NotNull(HomeworkProviders.Parse(Encoding.UTF8.GetBytes(json)).Find("go4schools")!.Reading!.Lessons);
        Assert.Throws<InvalidDataException>(() => HomeworkProviders.Parse(Encoding.UTF8.GetBytes(json.Replace("#timetable-tab", ""))));
    }
}
