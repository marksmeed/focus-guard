using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class DeveloperRulesTests
{
    private const string Tool = @"C:\Program Files\Paint Pal\paintpal.exe";
    private static string By(string name) => $"CN={name}, O=Open Source Developer, L=Leeds, C=GB";
    private static readonly string Jane = By("Open Source Developer Jane Smith"), Sam = By("Open Source Developer Sam Jones");

    private static LimiterConfig Old(params string[] folders) => new()
    {
        Rules = { new Rule { Id = "paint", Name = "Paint Pal", Kind = RuleKind.App, Group = Group.Always, ExeNames = { "paintpal.exe" }, Folders = folders.ToList(), SignedBy = { "O=Open Source Developer" } } },
    };

    private static bool Opens(LimiterConfig config, string? publisher, string? print = null, string path = Tool) =>
        new RuleEngine(config, new LimiterState()).MatchApp(new AppInfo(path, publisher, print)) is not null;

    [Fact]
    public void IndividualDevelopersAreToldApart()
    {
        Assert.Equal("Open Source Developer Jane Smith", Signers.Organisation(Jane));
        Assert.False(Signers.IsBy(Sam, Signers.Organisation(Jane)!));
        Assert.True(Signers.IsBy(Jane, Signers.Organisation(Jane)!));
        // One name that starts with the other, either way round.
        var longer = By("Open Source Developer Jane Smithson");
        Assert.False(AppFolders.IsSignedBy(longer, "O=" + Signers.Organisation(Jane)));
        Assert.False(AppFolders.IsSignedBy(Jane, "O=" + Signers.Organisation(longer)));
        Assert.False(AppFolders.IsSignedBy(Jane, "O=Open Source Developer"));
        // Capitals in the shared name don't matter.
        Assert.Equal("Jane Smith", Signers.Organisation("CN=Jane Smith, O=OPEN SOURCE DEVELOPER, C=GB"));
    }

    [Fact]
    public void ANameWithACommaIsReadWhole()
    {
        var signer = By("\"Open Source Developer, Jane Smith\"");
        Assert.Equal("Open Source Developer, Jane Smith", Signers.Organisation(signer));
        Assert.True(AppFolders.IsSignedBy(signer, "O=" + Signers.Organisation(signer)));
        Assert.False(AppFolders.IsSignedBy(Sam, "O=" + Signers.Organisation(signer)));
    }

    [Theory]
    [InlineData("O=Open Source Developer, C=GB")]
    [InlineData("CN=Jane Smith, CN=Sam Jones, O=Open Source Developer, C=GB")]
    [InlineData("CN=Open Source Developer, O=Open Source Developer, C=GB")]
    public void OneWithoutASingleNameIsKnownByItsFile(string signer)
    {
        Assert.Null(Signers.Organisation(signer));
        var print = new string('a', 64);
        LimiterConfig Put(string publisher) => ProgramGuide.Accept(new LimiterConfig(), new[] { new FoundChoice(Tool, Group.Always) }, _ => "Paint Pal", _ => publisher, AppCategories.BuiltIn, _ => print);
        var config = Put(signer);
        Assert.True(Opens(config, signer, print));
        Assert.False(Opens(config, signer, new string('b', 64)));
        // With a name, an update by the same person stays open.
        Assert.True(Opens(Put(Jane), Jane, new string('b', 64)));
        Assert.False(Opens(Put(Jane), Sam, print));
        var checkedFirst = RunningScan.LeaveOpen(new LimiterConfig(), new[] { new FoundProgram(Tool, "Paint Pal", signer, print) }).Config;
        Assert.Equal(print, Assert.Single(checkedFirst.Rules).Sha256);
    }

    [Fact]
    public void AnOrdinaryCompanyIsUnchanged()
    {
        const string signer = "CN=Acme Signing, O=Acme Ltd, C=GB";
        Assert.Equal("Acme Ltd", Signers.Organisation(signer));
        Assert.Equal("Acme Ltd", Signers.CompanyText(signer));
        Assert.False(Signers.IsDeveloper(signer));
        Assert.Equal("Open Source Developers Ltd", Signers.Organisation("CN=Jane Smith, O=Open Source Developers Ltd, C=GB"));
        var config = new LimiterConfig { Rules = { new Rule { Id = "acme", Kind = RuleKind.App, ExeNames = { "acme.exe" }, SignedBy = { "O=Acme Ltd" } } } };
        Assert.False(DeveloperRules.IsDue(config));
        Assert.Same(config, DeveloperRules.Tie(config, Array.Empty<string>(), _ => Jane).Config);
        Assert.DoesNotContain("DevelopersTold", Store.ToJson(config), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnOlderRuleIsTiedToThePersonOnce()
    {
        var (config, names, toChoose) = DeveloperRules.Tie(Old(@"C:\Program Files\Paint Pal\"), Array.Empty<string>(), p => p == Tool ? Jane : null);
        Assert.Empty(toChoose);
        Assert.Equal(new[] { "Paint Pal" }, names);
        Assert.Equal(new[] { "O=Open Source Developer Jane Smith" }, Assert.Single(config.Rules).SignedBy);
        Assert.True(Opens(config, Jane));
        Assert.False(Opens(config, Sam));
        Assert.False(DeveloperRules.IsDue(config));
        Assert.Same(config, DeveloperRules.Tie(config, Array.Empty<string>(), _ => Sam).Config);
        Assert.Contains("Paint Pal", OwnChanges.TiedToDeveloper(names, DateTimeOffset.Now).ItemName);
    }

    [Fact]
    public void AnOlderRuleWithoutItsProgramWaitsForTheParent()
    {
        // Gone, or its signature can't be read.
        var (config, names, toChoose) = DeveloperRules.Tie(Old(@"C:\Program Files\Paint Pal\"), Array.Empty<string>(), _ => null);
        Assert.Empty(names);
        Assert.Equal(new[] { "Paint Pal" }, toChoose);
        Assert.False(Opens(config, Jane));
        // It happens only once.
        config = DeveloperRules.Tie(config, new[] { Tool }, _ => Sam).Config;
        Assert.False(Opens(config, Sam));
        // Until the parent chooses it again, in the place it already has.
        Assert.Equal(Group.Always, Assert.Single(config.Rules).Group);
        config = ProgramGuide.Accept(config, new[] { new FoundChoice(Tool, Group.Always) }, _ => null, _ => Jane, AppCategories.BuiltIn, _ => null);
        Assert.True(Opens(config, Jane));
        Assert.False(Opens(config, Sam));
        Assert.Single(config.Rules, r => r.ExeNames.Contains("paintpal.exe"));
    }

    [Fact]
    public void TheParentIsToldWhatToChooseAgain()
    {
        var one = OwnChanges.ToChooseAgain(new[] { "Paint Pal" }, DateTimeOffset.Now);
        Assert.Equal("Paint Pal needs choosing again", one.ItemName);
        Assert.Contains("so it's closed for now", one.Detail);
        var two = OwnChanges.ToChooseAgain(new[] { "Paint Pal", "Acme Notes" }, DateTimeOffset.Now);
        Assert.Equal("Acme Notes and Paint Pal need choosing again", two.ItemName);
        Assert.Contains("so they're closed for now", two.Detail);
        Assert.True(OwnChanges.IsOne(one));
    }

    [Fact]
    public void AnotherCompanysProgramOrCopiesByTwoPeopleTieNothing()
    {
        Assert.Equal(new[] { "Paint Pal" }, DeveloperRules.Tie(Old(@"C:\Program Files\Paint Pal\"), Array.Empty<string>(), _ => "CN=Acme Ltd, O=Acme Ltd, C=GB").ToChoose);
        const string first = @"C:\Users\Sam\AppData\Local\Paint Pal\app-1\paintpal.exe", second = @"C:\Users\Sam\AppData\Local\Paint Pal\app-2\paintpal.exe";
        var config = Old(@"\AppData\Local\Paint Pal\");
        var (_, names, toChoose) = DeveloperRules.Tie(config, new[] { first, second }, p => p == first ? Jane : Sam);
        Assert.Empty(names);
        Assert.Equal(new[] { "Paint Pal" }, toChoose);
        Assert.True(Opens(DeveloperRules.Tie(config, new[] { first, second }, _ => Jane).Config, Jane, path: first));
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(2, 1, true)]
    [InlineData(3, 2, true)]
    [InlineData(4, 2, false)]
    public void AProgramWithoutASignerIsLookedAtAgain(int readable, int waits, bool tied)
    {
        // As the service has it: an answer is remembered until it is dropped.
        var remembered = new Dictionary<string, string?>();
        var (reads, waited) = (0, 0);
        string? Publisher(string path) => remembered.TryGetValue(path, out var known) ? known : remembered[path] = ++reads >= readable ? Jane : null;
        var old = Old(@"C:\Program Files\Paint Pal\");
        DeveloperRules.LookAgain(old, new[] { Tool }, Publisher, _ => true, p => remembered.Remove(p), () => waited++);
        var (config, names, toChoose) = DeveloperRules.Tie(old, new[] { Tool }, Publisher);
        Assert.Equal(waits, waited);
        Assert.Equal(Math.Min(readable, DeveloperRules.Looks), reads);
        Assert.Equal(new[] { "Paint Pal" }, tied ? names : toChoose);
        Assert.Equal(tied, Opens(config, Jane));
        Assert.False(DeveloperRules.IsDue(config));
    }

    [Fact]
    public void OnlyAProgramThatIsThereWithoutASignerIsWaitedFor()
    {
        int Waits(LimiterConfig config, Func<string, string?> publisherOf, bool there = true)
        {
            var waited = 0;
            DeveloperRules.LookAgain(config, new[] { Tool }, publisherOf, _ => there, _ => { }, () => waited++);
            return waited;
        }
        var old = Old(@"C:\Program Files\Paint Pal\");
        Assert.Equal(0, Waits(old, _ => null, there: false));
        Assert.Equal(0, Waits(old, _ => "CN=Acme Ltd, O=Acme Ltd, C=GB"));
        Assert.Equal(0, Waits(old with { DevelopersTold = true }, _ => null));
        // All rules wait together, also one that another took the place of.
        var rule = Assert.Single(old.Rules);
        var more = old with { Rules = new() { rule, rule with { Id = "two", ExeNames = new() { "two.exe" } }, new Rule { Id = "three", Name = "Three", Replaced = rule with { ExeNames = new() { "three.exe" } } } } };
        Assert.Equal(2, Waits(more, _ => null));
        Assert.Equal(2, Waits(old with { Rules = new() { more.Rules[^1] } }, _ => null));
    }

    [Fact]
    public void WhatIsSentStaysTheSame()
    {
        var folders = new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard");
        var sent = UnknownPrograms.From(Tool, "Paint Pal", Jane, "1.0", new string('a', 64), folders, Array.Empty<string>())!;
        Assert.Equal("Open Source Developer", sent.Company);
        Assert.DoesNotContain("Jane", Store.ToJson(sent));
        Assert.Equal("paint pal|open source developer", UnknownPrograms.Key(sent));
        Assert.Equal(UnknownPrograms.Key(sent), UnknownPrograms.KeyOf(Tool, "Paint Pal", Jane));
    }
}
