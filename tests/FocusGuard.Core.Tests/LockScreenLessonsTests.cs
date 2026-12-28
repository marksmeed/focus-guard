using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

/// <summary>The lessons on the screen outside the account hours. Every lesson here is made up.</summary>
public class LockScreenLessonsTests
{
    private static LessonsDay Day(int day, params string[] subjects) => new()
    {
        Date = new(2027, 1, day), Title = $"January {day}", Text = subjects.Length == 0 ? "School is closed." : null,
        Lessons = subjects.Select((s, i) => new LessonLine($"{9 + i:00}:00", s, "", Over: s.StartsWith("Over"))).ToList(),
    };
    private static LessonsCard Lessons(string child, params LessonsDay[] days) => new() { Child = child, From = "From GO 4 Schools", Days = days.ToList() };
    private static HomeworkCard Card(params LessonsCard[] lessons) => new()
    {
        Lessons = lessons.ToList(), Children = lessons.Length < 2 ? new() : new() { new HomeworkChild { Id = "", Name = "Sam" }, new HomeworkChild { Id = "b", Name = "Ben" } },
    };

    [Fact]
    public void WithoutLessonsThereIsNoCard()
    {
        Assert.Null(LockScreenLessons.For(null));
        Assert.Null(LockScreenLessons.For(new HomeworkCard()));
        Assert.Null(LockScreenLessons.For(Card(Lessons("", Day(12), Day(13)))));
    }

    [Fact]
    public void ItStartsAtTheFirstDayWithALessonStillToCome()
    {
        Assert.Equal(0, LockScreenLessons.For(Card(Lessons("", Day(12, "Over Maths", "Art"), Day(13, "French"))))!.Start);
        var evening = LockScreenLessons.For(Card(Lessons("", Day(12, "Over Maths", "Over Art"), Day(13, "French"))))!;
        Assert.Equal((1, 2), (evening.Start, evening.Days.Count)); // Today can still be looked at.
        Assert.Equal(0, LockScreenLessons.For(Card(Lessons("", Day(12, "Over Maths"))))!.Start);
        Assert.Equal("", evening.Days[0].Children.Single().Name);
    }

    [Fact]
    public void ChildrenAreMatchedByDate()
    {
        var both = LockScreenLessons.For(Card(Lessons("b", Day(12), Day(13, "Science"), Day(18, "PE")), Lessons("", Day(12), Day(13), Day(14, "Maths"))))!;
        Assert.Equal(new[] { 13, 14, 18 }, both.Days.Select(d => d.Date.Day)); // Not the 12th, when nobody has lessons.
        Assert.All(both.Days, d => Assert.Equal(new[] { "Sam", "Ben" }, d.Children.Select(c => c.Name)));
        Assert.Equal(("School is closed.", null), (both.Days[0].Children[0].Text, both.Days[0].Children[1].Text));
        Assert.Equal("Not here yet.", both.Days[1].Children[1].Text); // It never says there are none when it doesn't know.
        Assert.Equal("From GO 4 Schools", both.From);
    }
}
