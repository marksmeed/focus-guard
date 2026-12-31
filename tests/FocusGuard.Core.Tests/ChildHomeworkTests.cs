using System.Security.Cryptography;
using System.Text;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

/// <summary>The homework list on the child's page, and the websites it can come from. All of the homework here is made up.</summary>
public class ChildHomeworkTests
{
    // Wednesday 23 Dec 2026, UTC.
    private static DateTimeOffset At(int hour, int day = 23) => new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);
    private static DateOnly Dec(int day) => new(2026, 12, day);
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static HomeworkProviders Known => HomeworkProviders.BuiltIn;
    private static HomeworkProvider Go => Known.Find("go4schools")!;

    private static LimiterConfig On(params (string Id, DayOfWeek? Day)[] sources) =>
        sources.Aggregate(ChildHomework.SetOn(new LimiterConfig(), true), (c, s) => ChildHomework.AddSource(c, Known, s.Id, s.Day));

    private static HomeworkFound Found(LimiterConfig config, params HomeworkTask[] tasks) =>
        new() { Source = "go4schools", Stamp = config.HomeworkList!.Sources.First(s => s.Id == "go4schools").Stamp, Tasks = tasks.ToList() };
    private static HomeworkTask Task(string key, string subject, DateOnly? due = null, string title = "Something") => new() { Key = key, Subject = subject, Title = title, Due = due };
    private static HomeworkCard? Card(LimiterConfig config, HomeworkBook book, DateTimeOffset? now = null) => ChildHomework.Card(config, book, Known, now ?? At(16), Utc);
    private static string[] Lines(HomeworkCard? card) => card!.Rows.Select(r => $"{r.Due}: {r.Subject}, {r.From}").ToArray();

    // ---------- On and off ----------

    [Fact]
    public void ItIsOffUntilAParentTurnsItOn()
    {
        Assert.Null(DefaultConfig.Create().HomeworkList);
        Assert.Null(Card(new LimiterConfig(), new() { Tasks = { Task("1", "French") } }));
        Assert.Empty(ChildHomework.ReadStamps(new LimiterConfig(), Known));
        Assert.Empty(Card(On(), new())!.Rows);
    }

    [Fact]
    public void TurningItOffForgetsEverything()
    {
        var config = On(("go4schools", null), ("sparxmaths", DayOfWeek.Wednesday));
        Assert.Single(ChildHomework.ReadStamps(config, Known));
        var off = ChildHomework.SetOn(config, false);
        Assert.Null(off.HomeworkList);
        Assert.Empty(ChildHomework.ReadStamps(off, Known));
        Assert.Empty(ChildHomework.SetOn(off, true).HomeworkList!.Sources);
    }

    [Fact]
    public void TheSavedFileGoesWithoutASpareCopy()
    {
        var folder = Directory.CreateTempSubdirectory("homework").FullName;
        try
        {
            var store = new Store(folder);
            store.SaveHomework(new() { Tasks = { Task("1", "French") } });
            store.SaveHomework(new() { Tasks = { Task("2", "Art") } });
            Assert.Equal("Art", Assert.Single(store.LoadHomework().Tasks).Subject);
            store.SaveHomework(null);
            Assert.Empty(Directory.GetFileSystemEntries(folder));
            Assert.Empty(store.LoadHomework().Tasks);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void RemovingAWebsiteForgetsOnlyWhatCameFromIt()
    {
        var config = On(("go4schools", null), ("sparxmaths", DayOfWeek.Wednesday));
        var book = ChildHomework.Add(ChildHomework.Take(new(), config, Known, Found(config, Task("1", "Science")), At(16)), config, Task("", "French"), At(16), Utc);
        book = ChildHomework.Tick(book, config, Known, "sparxmaths|2026-12-23", true, At(16), Utc);
        var kept = ChildHomework.Keep(book, ChildHomework.RemoveSource(config, "go4schools"));
        Assert.Equal("French", Assert.Single(kept.Tasks).Subject);
        Assert.Empty(kept.CheckedAt);
        Assert.Single(kept.Done);
        Assert.Empty(ChildHomework.Keep(kept, ChildHomework.RemoveSource(config, "sparxmaths")).Done);
    }

    [Fact]
    public void AddingAWebsiteAgainStartsANewSignIn()
    {
        var first = On(("go4schools", null));
        Assert.Equal(first.HomeworkList!.Sources[0].Stamp, ChildHomework.AddSource(first, Known, "go4schools", null).HomeworkList!.Sources[0].Stamp);
        var again = ChildHomework.AddSource(ChildHomework.RemoveSource(first, "go4schools"), Known, "go4schools", null);
        Assert.NotEqual(first.HomeworkList.Sources[0].Stamp, again.HomeworkList!.Sources[0].Stamp);
        Assert.Throws<ArgumentException>(() => ChildHomework.Take(new(), again, Known, Found(first, Task("1", "Old")), At(16)));
    }

    [Fact]
    public void AWebsiteNeedsTheListOnAndAReminderNeedsADay()
    {
        Assert.Throws<ArgumentException>(() => ChildHomework.AddSource(new(), Known, "go4schools", null));
        Assert.Throws<ArgumentException>(() => ChildHomework.AddSource(On(), Known, "nothing", null));
        Assert.Throws<ArgumentException>(() => ChildHomework.AddSource(On(), Known, "sparxmaths", null));
        Assert.Throws<ArgumentException>(() => ChildHomework.AddSource(On(), Known, "sparxmaths", (DayOfWeek)9));
    }

    // ---------- What the child sees ----------

    [Fact]
    public void TheListIsInOrderOfWhenItIsDue()
    {
        var config = On(("go4schools", null), ("sparxmaths", DayOfWeek.Friday));
        var book = ChildHomework.Take(new(), config, Known, Found(config, Task("1", "Science", Dec(24)), Task("2", "History", new(2027, 1, 4))), At(16));
        book = ChildHomework.Add(book, On(), Task("", "French", Dec(27)), At(16), Utc);
        book = ChildHomework.Add(book, On(), Task("", "Art"), At(16), Utc);
        var card = Card(config, book)!;
        Assert.Equal(new[] { "Due tomorrow: Science, GO 4 Schools", "Due Friday: Maths, Every Friday", "Due Sunday: French, Added by you", "Due 4 January: History, GO 4 Schools", ": Art, Added by you" }, Lines(card));
        Assert.Equal(new[] { true, false, false, false, false }, card.Rows.Select(r => r.Soon));
        Assert.Equal(new[] { false, true, true, false, true }, card.Rows.Select(r => r.CanTick));
        Assert.Equal(new[] { "go4schools", "sparxmaths", null, "go4schools", null }, card.Rows.Select(r => r.Source));
    }

    [Fact]
    public void LateHomeworkShowsForAWeek()
    {
        var config = On(("go4schools", null));
        var typed = ChildHomework.Add(new(), On(), Task("", "French", Dec(15)), At(16, 15), Utc);
        typed = ChildHomework.Add(typed, On(), Task("", "Art", Dec(16)), At(16, 15), Utc);
        var book = ChildHomework.Take(typed, config, Known, Found(config, Task("1", "Science", Dec(29)), Task("2", "History", Dec(22)), Task("3", "Maths", Dec(24)), Task("4", "Music", Dec(15))), At(16));
        var card = Card(config, book)!;
        // First what can still be in on time.
        Assert.Equal(new[] { "Due tomorrow: Maths, GO 4 Schools", "Late: due 16 Dec: Art, Added by you", "Late: due yesterday: History, Not ticked on GO 4 Schools", "Due Tuesday: Science, GO 4 Schools" }, Lines(card));
        Assert.Equal(new[] { false, true, true, false }, card.Rows.Select(r => r.Late));
        Assert.Equal(new[] { true, false, false, false }, card.Rows.Select(r => r.Soon));
        // Ticked, it goes like any other. Too old, it is forgotten.
        var ticked = ChildHomework.Tick(book, config, Known, card.Rows[1].Id, true, At(16), Utc);
        Assert.Equal("Art", Card(config, ticked)!.Rows[^1].Subject);
        Assert.DoesNotContain(ticked.Tasks, t => t.Subject == "French");
    }

    [Theory]
    [InlineData(23, "Due today")]
    [InlineData(24, "Due tomorrow")]
    [InlineData(29, "Due Tuesday")]
    [InlineData(30, "Due 30 December")]
    [InlineData(22, "Late: due yesterday")]
    [InlineData(17, "Late: due Thursday")]
    [InlineData(16, "Late: due 16 Dec")]
    public void DaysAreInPlainWords(int day, string text) => Assert.Equal(text, ChildHomework.DueText(Dec(day), Dec(23)));

    [Fact]
    public void WhatIsTickedStaysUntilTheEndOfTheDay()
    {
        var config = On();
        var book = ChildHomework.Add(new(), On(), Task("", "French", Dec(27)), At(16), Utc);
        var id = Card(config, book)!.Rows[0].Id;
        var ticked = ChildHomework.Tick(book, config, Known, id, true, At(16), Utc);
        Assert.True(Card(config, ticked, At(23))!.Rows[0].Done);
        Assert.False(Card(config, ChildHomework.Tick(ticked, config, Known, id, false, At(17), Utc))!.Rows[0].Done);
        Assert.Empty(Card(config, ticked, At(1, 24))!.Rows);
        // And is forgotten altogether later.
        Assert.Equal("Art", Assert.Single(ChildHomework.Add(ticked, On(), Task("", "Art"), At(16).AddDays(30), Utc).Tasks).Subject);
    }

    [Fact]
    public void AReminderComesBackEachWeekButNotInTheHolidays()
    {
        var config = On(("sparxmaths", DayOfWeek.Wednesday));
        var book = ChildHomework.Tick(new(), config, Known, "sparxmaths|2026-12-23", true, At(16), Utc);
        Assert.True(Card(config, book)!.Rows[0].Done);
        Assert.Equal("Due 30 December: Maths, Every Wednesday".Replace("30 December", "Wednesday"), Assert.Single(Lines(Card(config, book, At(9, 24)))));
        var holiday = config with { SpecialDays = new() { new() { Id = "h", Name = "Christmas", From = Dec(19), To = new(2027, 1, 3) } } };
        Assert.Empty(Card(holiday, new())!.Rows);
        Assert.Equal("Due Wednesday: Maths, Every Wednesday", Assert.Single(Lines(Card(holiday, new(), At(9).AddDays(9)))));
    }

    [Fact]
    public void HomeworkFromAWebsiteIsTickedThere()
    {
        var config = On(("go4schools", null));
        var book = ChildHomework.Take(new(), config, Known, Found(config, Task("1", "Science")), At(16));
        Assert.Throws<ArgumentException>(() => ChildHomework.Tick(book, config, Known, "go4schools|1", true, At(16), Utc));
        Assert.Throws<ArgumentException>(() => ChildHomework.Tick(book, config, Known, "other", true, At(16), Utc));
    }

    // ---------- What the parent sees ----------

    [Fact]
    public void AParentSeesWhatIsNextForEachChild()
    {
        var one = On(("go4schools", null), ("sparxmaths", DayOfWeek.Wednesday));
        Assert.Equal(("Next, your child signs in to GO 4 Schools on their own page.", true), ChildHomework.NextStep(Card(one, new())!, "", null));
        Assert.Equal("Not signed in yet.", ChildHomework.StateText(Card(one, new())!.Sources[0], At(16), Utc));
        Assert.Null(ChildHomework.NextStep(Card(On(), new())!, "", null));

        var two = ChildHomework.SetChild(one, null, "Ben", "Sam");
        var ben = two.HomeworkList!.Children[1].Id;
        Assert.Equal(("Ben has no websites yet. Next, add the ones their school uses.", false), ChildHomework.NextStep(Card(two, new())!, ben, "Ben"));
        two = ChildHomework.AddSource(two, Known, "sparxmaths", DayOfWeek.Monday, ben);
        Assert.Null(ChildHomework.NextStep(Card(two, new())!, ben, "Ben"));
        two = ChildHomework.AddSource(two, Known, "go4schools", null, ben);

        // Sam signs in, which says nothing about Ben.
        var book = ChildHomework.Take(new(), two, Known, Found(two, Task("1", "Science")), At(16));
        Assert.Null(ChildHomework.NextStep(Card(two, book)!, "", "Sam"));
        Assert.Equal(("Next, Ben signs in to GO 4 Schools on their own page.", true), ChildHomework.NextStep(Card(two, book)!, ben, "Ben"));
        Assert.Equal("Working. Checked today at 16:00.", ChildHomework.StateText(Card(two, book)!.Sources[0], At(17), Utc));

        var ended = ChildHomework.Take(book, two, Known, Found(two) with { Problem = HomeworkProblem.SignIn }, At(9, 24));
        Assert.Equal(("GO 4 Schools needs Sam to sign in again, on their own page.", true), ChildHomework.NextStep(Card(two, ended)!, "", "Sam"));
        Assert.Equal("Needs signing in to again. Checked yesterday at 16:00.", ChildHomework.StateText(Card(two, ended)!.Sources[0], At(10, 24), Utc));
        var down = ChildHomework.Take(book, two, Known, Found(two) with { Problem = HomeworkProblem.NotRead }, At(9, 24));
        Assert.Null(ChildHomework.NextStep(Card(two, down)!, "", "Sam"));
        Assert.StartsWith("It couldn’t be read just now.", ChildHomework.StateText(Card(two, down)!.Sources[0], At(10, 24), Utc));
    }

    // ---------- When a website can't be read ----------

    [Fact]
    public void AFailedCheckKeepsTheOldListAndSaysSo()
    {
        var config = On(("go4schools", null));
        Assert.Equal("Sign in to GO 4 Schools to see your homework and lessons from there.", ChildHomework.ProblemText(Card(config, new())!.Sources[0]));
        Assert.Null(ChildHomework.CheckedText(Card(config, new())!, At(16), Utc));

        var book = ChildHomework.Take(new(), config, Known, Found(config, Task("1", "Science")), At(16));
        Assert.Null(ChildHomework.ProblemText(Card(config, book)!.Sources[0]));
        Assert.Equal("Checked today at 16:00", ChildHomework.CheckedText(Card(config, book)!, At(17), Utc));

        foreach (var (problem, says) in new[] { (HomeworkProblem.SignIn, "needs you to sign in again"), (HomeworkProblem.NotRead, "couldn’t be checked") })
        {
            var failed = ChildHomework.Take(book, config, Known, Found(config) with { Problem = problem }, At(9, 24));
            var card = Card(config, failed, At(10, 24))!;
            Assert.Equal("Science", Assert.Single(card.Rows).Subject);
            Assert.Contains(says, ChildHomework.ProblemText(card.Sources[0]));
            Assert.Contains("There may be newer homework", ChildHomework.ProblemText(card.Sources[0]));
            Assert.Equal("Checked yesterday at 16:00", ChildHomework.CheckedText(card, At(10, 24), Utc));
            Assert.Null(ChildHomework.ProblemText(Card(config, ChildHomework.Take(failed, config, Known, Found(config), At(11, 24)))!.Sources[0]));
        }
    }

    [Fact]
    public void AfterSigningInItSaysWhatIsHappening()
    {
        var config = On(("go4schools", null));
        var source = Card(config, new())!.Sources[0];
        Assert.StartsWith("You’re signed in. Getting your homework", ChildHomework.ProblemText(source, HomeworkStep.SignedIn));
        Assert.StartsWith("Checking GO 4 Schools", ChildHomework.ProblemText(source, HomeworkStep.Checking));
        Assert.StartsWith("You signed in, but GO 4 Schools asked again", ChildHomework.ProblemText(source, HomeworkStep.AskedAgain));
        Assert.StartsWith("FocusCollie couldn’t get your homework", ChildHomework.ProblemText(source with { Problem = HomeworkProblem.NotRead }));
        Assert.Contains("A parent can allow it", ChildHomework.ProblemText(source with { ParentNeeded = true }, HomeworkStep.SignedIn));
        Assert.Null(ChildHomework.ProblemText(source with { Problem = null }));
    }

    [Theory]
    [InlineData("www.go4schools.com", true)]
    [InlineData(".www.go4schools.com", true)]
    [InlineData(".go4schools.com", true)]
    [InlineData("login.microsoftonline.com", false)]
    [InlineData("ools.com", false)]
    [InlineData("x.www.go4schools.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheWebsitesOwnSignInIsKept(string? domain, bool own) => Assert.Equal(own, Go.OwnsCookie(domain));

    [Theory]
    [InlineData("https://www.go4schools.com/sso/account/login?x=1", true)]
    [InlineData("https://www.go4schools.com/students/", false)]
    [InlineData("https://login.microsoftonline.com/sso/", false)]
    [InlineData("", false)]
    public void ItKnowsTheWebsitesSignInPage(string address, bool asks) => Assert.Equal(asks, Go.AsksToSignIn(address));

    // ---------- Two children on one account ----------

    private static LimiterConfig Two(LimiterConfig config, out string ben)
    {
        var both = ChildHomework.SetChild(config, null, "Ben", "Sam");
        ben = both.HomeworkList!.Children[1].Id;
        return both;
    }

    [Fact]
    public void EachChildHasTheirOwnHomework()
    {
        var one = On(("go4schools", null), ("sparxmaths", DayOfWeek.Thursday));
        var book = ChildHomework.Add(ChildHomework.Take(new(), one, Known, Found(one, Task("1", "Science")), At(16)), one, Task("", "Art"), At(16), Utc);
        Assert.Empty(Card(one, book)!.Children);

        var config = ChildHomework.AddSource(Two(one, out var ben), Known, "go4schools", null, ben);
        var bens = config.HomeworkList!.Sources.Single(s => s.Child == ben);
        Assert.Equal(2, ChildHomework.ReadStamps(config, Known).Distinct().Count());
        // The same website, and homework that has the same number there.
        book = ChildHomework.Take(ChildHomework.Keep(book, config), config, Known, new() { Source = "go4schools", Stamp = bens.Stamp, Tasks = { Task("1", "Music") } }, At(17));
        book = ChildHomework.Add(book, config, Task("", "Drama") with { Child = ben }, At(17), Utc);

        var card = Card(config, book, At(18))!;
        Assert.Equal(new[] { "Sam", "Ben" }, card.Children.Select(c => c.Name));
        Assert.Equal(new[] { "Art", "Maths", "Science" }, card.For("").Rows.Select(r => r.Subject).Order());
        Assert.Equal(new[] { "Drama", "Music" }, card.For(ben).Rows.Select(r => r.Subject).Order());
        Assert.Equal("Checked today at 16:00", ChildHomework.CheckedText(card.For(""), At(18), Utc));
        Assert.Equal("Checked today at 17:00", ChildHomework.CheckedText(card.For(ben), At(18), Utc));
        Assert.All(card.For(ben).Rows.Where(r => !r.CanTick), r => Assert.Equal("go4schools", r.Source));

        // A problem with one sign-in says nothing about the other.
        var failed = ChildHomework.Take(book, config, Known, new() { Source = "go4schools", Stamp = bens.Stamp, Problem = HomeworkProblem.SignIn }, At(18));
        Assert.Null(Card(config, failed)!.For("").Sources[0].Problem);
        Assert.Equal(HomeworkProblem.SignIn, Assert.Single(Card(config, failed)!.For(ben).Sources).Problem);
    }

    [Fact]
    public void RemovingAChildLeavesTheOther()
    {
        var one = On(("go4schools", null));
        var config = ChildHomework.AddSource(Two(one, out var ben), Known, "go4schools", null, ben);
        var stamps = config.HomeworkList!.Sources.ToDictionary(s => s.Child, s => s.Stamp);
        HomeworkBook book = new();
        foreach (var child in new[] { "", ben })
        {
            book = ChildHomework.Take(book, config, Known, new() { Source = "go4schools", Stamp = stamps[child], Tasks = { Task("1", "Read") } }, At(16));
            book = ChildHomework.Add(book, config, Task("", "Typed") with { Child = child }, At(16), Utc);
        }
        foreach (var (gone, left) in new[] { ("", ben), (ben, "") })
        {
            var after = ChildHomework.RemoveChild(config, gone);
            var kept = ChildHomework.Keep(book, after);
            Assert.Equal(stamps[left], Assert.Single(ChildHomework.ReadStamps(after, Known)));
            Assert.Equal(2, kept.Tasks.Count);
            var card = Card(after, kept)!;
            Assert.Empty(card.Children);
            Assert.Equal(left == ben ? "Ben" : "Sam", card.OnlyChild!.Name);
            Assert.Equal(left, card.OnlyChild.Id);
            Assert.All(card.Rows, r => Assert.Equal(left, r.Child));
            Assert.Equal(3, ChildHomework.Add(kept, after, Task("", "More") with { Child = left }, At(16), Utc).Tasks.Count);
            Assert.Throws<ArgumentException>(() => ChildHomework.Add(kept, after, Task("", "More") with { Child = gone }, At(16), Utc));
            Assert.Throws<ArgumentException>(() => ChildHomework.AddSource(after, Known, "go4schools", null, gone));
            Assert.Throws<ArgumentException>(() => ChildHomework.RemoveChild(after, left));
            // There is one name already, so only the new one is needed.
            Assert.Equal(2, ChildHomework.SetChild(after, null, "Zoe", null).HomeworkList!.Children.Count);
        }
    }

    [Fact]
    public void OneChildsTicksDontPushOutTheOthers()
    {
        var config = ChildHomework.AddSource(Two(On(), out var ben), Known, "sparxmaths", DayOfWeek.Wednesday, ben);
        var sparx = Assert.Single(Card(config, new())!.For(ben).Rows);
        var book = ChildHomework.Tick(new(), config, Known, sparx.Id, true, At(9), Utc);
        for (var i = 0; i < 120; i++)
        {
            book = ChildHomework.Add(book, config, Task("", $"Art {i}"), At(10), Utc);
            book = ChildHomework.Tick(book, config, Known, book.Tasks[^1].Key, true, At(10).AddSeconds(i), Utc);
        }
        Assert.True(Assert.Single(Card(config, book)!.For(ben).Rows).Done);
        Assert.Equal(101, book.Done.Count);
    }

    [Fact]
    public void HomeworkSentWithoutAChildIsTheFirstOnes()
    {
        var task = Ipc.Deserialize<HomeworkTask>("""{"subject":"Art","child":null}""")!;
        Assert.Equal("", Assert.Single(ChildHomework.Add(new(), On(), task, At(16), Utc).Tasks).Child);
    }

    [Fact]
    public void NamesAreChecked()
    {
        var config = Two(On(), out var ben);
        Assert.Equal("Benjamin", ChildHomework.SetChild(config, ben, " Benjamin ", null).HomeworkList!.Children[1].Name);
        foreach (var (id, name, first) in new (string?, string?, string?)[] { (ben, "sam", null), (ben, "", null), (ben, new string('a', 21), null), ("other", "Zoe", null), (null, "Ben", null), (null, null, null) })
            Assert.Throws<ArgumentException>(() => ChildHomework.SetChild(config, id, name, first));
        Assert.Throws<ArgumentException>(() => ChildHomework.SetChild(On(), null, "Ben", null));
        Assert.Throws<ArgumentException>(() => ChildHomework.SetChild(new LimiterConfig(), null, "Ben", "Sam"));
        for (var i = 3; i <= ChildHomework.MostChildren; i++) config = ChildHomework.SetChild(config, null, $"Child {i}", null);
        Assert.Throws<ArgumentException>(() => ChildHomework.SetChild(config, null, "One more", null));
        Assert.Null(ChildHomework.SetOn(config, false).HomeworkList);
    }

    [Fact]
    public void ANewAddressWaitsForAParent()
    {
        var config = On(("go4schools", null));
        var moved = Known with { Providers = new() { Go with { Addresses = new() { "www.go4schools.com", "new.go4schools.com" } } } };
        var card = ChildHomework.Card(config, new(), moved, At(16), Utc)!;
        Assert.True(card.Sources[0].ParentNeeded);
        Assert.Contains("A parent can allow it", ChildHomework.ProblemText(card.Sources[0]));
        Assert.False(ChildHomework.Card(ChildHomework.AddSource(config, moved, "go4schools", null), new(), moved, At(16), Utc)!.Sources[0].ParentNeeded);
        // One it no longer uses changes nothing.
        Assert.False(ChildHomework.Card(config, new(), Known with { Providers = new() { Go with { SignIn = new() } } }, At(16), Utc)!.Sources[0].ParentNeeded);
    }

    // ---------- What anyone on the PC can send ----------

    [Fact]
    public void WhatIsSentIsOnlyEverShortPlainText()
    {
        var config = On(("go4schools", null));
        var book = ChildHomework.Take(new(), config, Known, Found(config, Enumerable.Range(0, ChildHomework.MostRead).Select(i => Task($"{i}", "Sci\u202Eence\r\n\tnow", null, new string('x', 5000))).ToArray()), At(16));
        Assert.Equal(ChildHomework.MostRead, book.Tasks.Count);
        Assert.Equal("Science now", book.Tasks[0].Subject);
        Assert.Equal(ChildHomework.MaxTitle, book.Tasks[0].Title.Length);
        Assert.All(book.Tasks, t => Assert.Equal("go4schools", t.Source));
        Assert.Throws<ArgumentException>(() => ChildHomework.Take(new(), config, Known, Found(config) with { Stamp = "wrong" }, At(16)));
        Assert.Throws<ArgumentException>(() => ChildHomework.Take(new(), new LimiterConfig(), Known, Found(config), At(16)));
        // Cut between two halves of one picture character would leave half of it.
        Assert.DoesNotContain(ChildHomework.Take(new(), config, Known, Found(config, Task("1", "Art", null, string.Concat(Enumerable.Repeat("🎨", 200)))), At(16)).Tasks[0].Title.EnumerateRunes(), r => r == Rune.ReplacementChar);
    }

    [Fact]
    public void TypedHomeworkIsChecked()
    {
        void Refused(HomeworkTask task) => Assert.Throws<ArgumentException>(() => ChildHomework.Add(new(), On(), task, At(16), Utc));
        Refused(Task("", "  "));
        Refused(Task("", new string('a', ChildHomework.MaxSubject + 1)));
        Refused(Task("", "Art", null, new string('a', ChildHomework.MaxTitle + 1)));
        Refused(Task("", "Art", Dec(22)));
        Refused(Task("", "Art", new(2036, 1, 1)));
        var full = Enumerable.Range(0, ChildHomework.MostTyped).Aggregate(new HomeworkBook(), (b, i) => ChildHomework.Add(b, On(), Task("", $"Art {i}"), At(16), Utc));
        Assert.Throws<ArgumentException>(() => ChildHomework.Add(full, On(), Task("", "Art"), At(16), Utc));
    }

    [Fact]
    public void MoreThanFitsIsNotPassedOffAsAllOfIt()
    {
        var config = On(("go4schools", null));
        var book = ChildHomework.Take(new(), config, Known, Found(config, Task("old", "Art")), At(16));
        book = ChildHomework.Take(book, config, Known, Found(config, Enumerable.Range(0, ChildHomework.MostRead + 1).Select(i => Task($"{i}", "Art")).ToArray()), At(17));
        Assert.Equal("old", Assert.Single(book.Tasks).Key);
        Assert.Equal(HomeworkProblem.NotRead, book.Problems["go4schools"]);
    }

    [Fact]
    public void TickingMakesRoomForMore()
    {
        var (config, book) = (On(), new HomeworkBook());
        for (var i = 0; i < 400; i++)
        {
            book = ChildHomework.Add(book, On(), Task("", $"Art {i}"), At(9).AddMinutes(i), Utc);
            book = ChildHomework.Tick(book, config, Known, book.Tasks[^1].Key, true, At(9).AddMinutes(i), Utc);
        }
        Assert.InRange(book.Tasks.Count, 1, 101);
        Assert.InRange(book.Done.Count, 1, 101);
    }

    [Fact]
    public void AReminderOnlyBecomesReadWhenAParentAgrees()
    {
        var config = On(("sparxmaths", DayOfWeek.Wednesday));
        var sparx = Known.Find("sparxmaths")!;
        var read = Known with { Providers = new() { sparx with { Kind = HomeworkProvider.Read, Reading = Go.Reading } } };
        Assert.True(ChildHomework.Card(config, new(), read, At(16), Utc)!.Sources[0].ParentNeeded);
        Assert.Empty(ChildHomework.ReadStamps(config, read));
        Assert.Single(ChildHomework.ReadStamps(ChildHomework.AddSource(config, read, "sparxmaths", null), read));
    }

    private const string Stamp = "0123456789abcdef0123456789abcdef";

    private static string Folder(string stamp) => $@"C:\Users\Sam Lee\AppData\Local\FocusGuard\Homework\{stamp}\EBWebView";

    [Fact]
    public void OnlyABrowserWithASignInFolderInUseIsOurs()
    {
        var ours = new[] { "msedgewebview2.exe", "--embedded-browser-webview=1", "--webview-exe-name=FocusGuard.Tray.exe", "--webview-exe-version=0.9.0+a1", $"--user-data-dir={Folder(Stamp)}", "--noerrdialogs", "--edge-webview-host-pid=9944", "--mojo-named-platform-channel-pipe=9944.5216.28", "/pfhostedapp:64062d3d" };
        Assert.True(ChildHomework.IsOwnBrowser(ours, new[] { Stamp }));
        Assert.False(ChildHomework.IsOwnBrowser(ours, Array.Empty<string>()));
        Assert.False(ChildHomework.IsOwnBrowser(null, new[] { Stamp }));
        Assert.False(ChildHomework.IsOwnBrowser(new[] { "msedgewebview2.exe" }, new[] { Stamp }));
        foreach (var folder in new[] { Folder(new string('f', 32)), @"C:\Other\EBWebView" }) Assert.False(ChildHomework.IsOwnBrowser(new[] { "msedgewebview2.exe", $"--user-data-dir={folder}" }, new[] { Stamp }), folder);
    }

    [Fact]
    public void ABrowserStartedDifferentlyIsNotOurs()
    {
        var ours = new[] { "msedgewebview2.exe", $"--user-data-dir={Folder(Stamp)}" };
        foreach (var name in new[] { "remote-debugging-port=9", "Load-Extension=C:\\a b", "proxy-server=x", $"user-data-dir={Folder(Stamp)}" })
            foreach (var start in new[] { "--", "-", "/", " --" })
                Assert.False(ChildHomework.IsOwnBrowser(ours.Append(start + name).ToList(), new[] { Stamp }), start + name);
        foreach (var other in new[] { "--", "www.example.com", "" }) Assert.False(ChildHomework.IsOwnBrowser(ours.Append(other).ToList(), new[] { Stamp }), other);
    }

    // ---------- Reading a page ----------

    private static HomeworkPageRow Row(string due = "4 Jan 2027", string key = "1", string title = "Forces test", bool done = false) => new() { Key = key, Subject = "Science", Title = title, Due = due, Done = done };

    [Fact]
    public void ThePagesRowsBecomeHomework()
    {
        var tasks = ChildHomework.FromPage(Go, new[] { Row(" 4 Jan 2027 "), Row("7 Sep 2027", "2"), Row("7 Sept 2027", "3"), Row("nonsense", "4", done: true) }, Dec(23))!;
        Assert.Equal(new DateOnly?[] { new(2027, 1, 4), new(2027, 9, 7), new(2027, 9, 7) }, tasks.Select(t => t.Due));
        Assert.Empty(ChildHomework.FromPage(Go, Array.Empty<HomeworkPageRow>(), Dec(23))!);
    }

    [Fact]
    public void ARowThatIsNotAsExpectedFailsTheWholeRead()
    {
        Assert.Null(ChildHomework.FromPage(Go, new[] { Row(), Row("04/01/2027", "2") }, Dec(23)));
        Assert.Equal("16 Dec", Assert.Single(ChildHomework.FromPage(Go, new[] { Row("16 Dec 2026"), Row("15 Dec 2026", "2"), Row("1 Sep 2026", "3") }, Dec(23))!).Due!.Value.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(ChildHomework.FromPage(Go, new[] { Row(key: "") }, Dec(23)));
        Assert.Null(ChildHomework.FromPage(Go, new[] { Row(title: " ") }, Dec(23)));
    }

    // ---------- The list of websites ----------

    [Fact]
    public void AWebsitesWindowOpensNothingElse()
    {
        foreach (var good in new[] { "https://www.go4schools.com/students/", "https://www.go4schools.com/sso/account/login?x=1", "https://login.microsoftonline.com/common/oauth2" }) Assert.True(Go.MayOpen(good), good);
        foreach (var bad in new[]
                 {
                     "http://www.go4schools.com/", "https://go4schools.com/", "https://www.go4schools.com.example.com/", "https://x.www.go4schools.com/", "https://www.go4schools.com@example.com/", "https://me@www.go4schools.com/",
                     "https://www.go4schools.com:8443/", "https://accounts.google.com/", "https://www.microsoft.com/", "file:///C:/Windows/win.ini", "javascript:alert(1)", "data:text/html,x", "about:blank", "", null, "edge://settings",
                 }) Assert.False(Go.MayOpen(bad), bad);
        Assert.True(Go.IsSignedIn("https://www.go4schools.com/students/"));
        foreach (var not in new[] { "https://www.go4schools.com/sso/account/login", "https://login.microsoftonline.com/students/", "https://www.go4schools.com/" }) Assert.False(Go.IsSignedIn(not), not);
    }

    [Fact]
    public void SparxIsOnlyEverAReminder()
    {
        var sparx = Known.Find("sparxmaths")!;
        Assert.False(sparx.IsRead);
        Assert.Null(sparx.Reading);
        Assert.Empty(ChildHomework.ReadStamps(On(("sparxmaths", DayOfWeek.Monday)), Known));
        var config = On(("sparxmaths", DayOfWeek.Monday));
        Assert.Throws<ArgumentException>(() => ChildHomework.Take(new(), config, Known, new() { Source = "sparxmaths", Stamp = config.HomeworkList!.Sources[0].Stamp }, At(16)));
    }

    [Fact]
    public void GoogleClassroomIsOnlyEverAButton()
    {
        var classroom = Known.Find("googleclassroom")!;
        Assert.False(classroom.IsRead);
        var config = On(("googleclassroom", null), ("sparxmaths", DayOfWeek.Wednesday));
        Assert.Empty(ChildHomework.ReadStamps(config, Known));
        var typed = ChildHomework.Add(new(), config, new() { Subject = "Zoology" }, At(16), Utc);
        var row = Card(config, typed)!.Rows[^1]; // After everything that says when it is due, or was typed in.
        Assert.Equal(("Google Classroom", "googleclassroom", false, false, false), (row.Subject, row.Source, row.CanTick, row.Soon, row.Late));
        Assert.Equal(row, Assert.Single(Card(config, typed)!.Rows, r => r.Link));
        Assert.Throws<ArgumentException>(() => ChildHomework.Tick(typed, config, Known, row.Id, true, At(16), Utc));
        Assert.Throws<ArgumentException>(() => ChildHomework.Take(new(), config, Known, new() { Source = "googleclassroom", Stamp = config.HomeworkList!.Sources[0].Stamp }, At(16)));
        Assert.Null(ChildHomework.NextStep(Card(On(("googleclassroom", null)), new())!, "", null));
    }

    [Fact]
    public void ALinkIsForGoogleClassroomAndNotTheRestOfGoogle()
    {
        static string Link(string address, string more = "") => $$"""{"id":"a","name":"A","kind":"link","start":"https://{{address}}/","addresses":["{{address}}"]{{more}}}""";
        Assert.True(Assert.Single(Parse(List(Link("classroom.google.com"))).Providers).IsLink);
        Assert.Single(Parse(List(Link("hw.example.com"))).Providers);
        foreach (var bad in new[] { Link("www.google.com"), Link("sites.google.com"), Link("www.youtube.com"), Link("a.classroom.google.com"), Link("classroom.google.com", ",\"signInPath\":\"/a\""), Reminder("classroom.google.com", "https://classroom.google.com/"), Link("classroom.google.com").Replace("link", "read") })
            Assert.Throws<InvalidDataException>(() => Parse(List(bad)));
    }

    private static string List(string providers, int version = 2, string kind = "homework-providers") => $$"""{"kind":"{{kind}}","version":{{version}},"providers":[{{providers}}]}""";
    private static string Reminder(string address, string start) => $$"""{"id":"a","name":"A","kind":"reminder","subject":"Maths","start":"{{start}}","addresses":["{{address}}"]}""";
    private static HomeworkProviders Parse(string json) => HomeworkProviders.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void AListCanNameNewWebsitesAndKindsForLater()
    {
        var list = Parse(List(Reminder("hw.example.com", "https://hw.example.com/x") + """,{"id":"b","name":"B","kind":"later","new":1}"""));
        Assert.Equal("a", Assert.Single(list.Providers).Id);
    }

    [Theory]
    [InlineData("www.google.com")]
    [InlineData("m.youtube.com")]
    [InlineData("chatgpt.com")]
    [InlineData("discord.com")]
    [InlineData("co.uk")]
    [InlineData("*.example.com")]
    [InlineData("example.com/a")]
    [InlineData("EXAMPLE.com")]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("example.com:444")]
    [InlineData("")]
    public void AListCannotAddJustAnyAddress(string address) =>
        Assert.Throws<InvalidDataException>(() => Parse(List(Reminder(address, $"https://{address}/"))));

    [Fact]
    public void ABadListIsRefused()
    {
        var good = Reminder("hw.example.com", "https://hw.example.com/");
        foreach (var json in new[]
                 {
                     List(good, 0), List(good, kind: "ai-sites"), List(""), List($"{good},{good}"), List("null"), List(Reminder("hw.example.com", "http://hw.example.com/")), List(Reminder("hw.example.com", "https://other.example.com/")),
                     List(good.Replace("\"id\":\"a\"", "\"id\":\"../a\"")), List(good.Replace("\"subject\":\"Maths\",", "")), List(good.Replace("reminder", "read")), List(good.Replace("[\"hw", "[null,\"www.youtube.com\",\"hw")), List(good.Replace("}", ",\"signIn\":[\"login.live.com\"]}")),
                     Json(Go with { SignIn = new() { "login.example.com" } }), Json(Go with { SignInPath = "/" }), Json(Go with { SignInPath = null }), Json(Go with { SignIn = new() }), Json(Go with { SignInAgain = "" }), List(good.Replace("}", ",\"signInAgain\":\"#a\"}")), Json(Go with { SignInPath = "/students" }), Json(Go with { Reading = Go.Reading! with { Rows = "" } }), Json(Go with { Reading = null }),
                 }) Assert.Throws<InvalidDataException>(() => Parse(json));
        Assert.NotNull(Parse(Json(Go)));

        static string Json(HomeworkProvider p) => List(System.Text.Json.JsonSerializer.Serialize(p));
    }

    [Fact]
    public void ADownloadedListIsCheckedEveryTimeItIsLoaded()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var folder = Directory.CreateTempSubdirectory("homework").FullName;
        try
        {
            var store = new Store(folder);
            var data = Encoding.UTF8.GetBytes(List(Reminder("hw.example.com", "https://hw.example.com/")));
            store.SaveDownloadedHomeworkProviders(data, key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            Assert.Equal(2, store.LoadDownloadedHomeworkProviders(publicKey)?.Version);
            Assert.Null(store.LoadDownloadedHomeworkProviders());
            File.WriteAllBytes(store.HomeworkProvidersPath, Encoding.UTF8.GetBytes(List(Reminder("other.example.com", "https://other.example.com/"))));
            Assert.Null(store.LoadDownloadedHomeworkProviders(publicKey));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe", true)]
    [InlineData(@"c:\program files\focusguard\focusguard.tray.exe", true)]
    [InlineData(@"C:\Program Files\FocusGuard\sub\FocusGuard.Tray.exe", false)]
    [InlineData(@"C:\Users\sam\FocusGuard.Tray.exe", false)]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Service.exe", false)]
    public void OnlyTheInstalledTrayMayShowWebPages(string path, bool may) =>
        Assert.Equal(may, PcHelpers.IsOwnWebViewHost(path, new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard")));
}
