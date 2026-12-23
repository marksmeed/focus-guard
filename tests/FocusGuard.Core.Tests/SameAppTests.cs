using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SameAppTests
{
    private static RuleSummary Summary(Rule r) => new(r.Id, SameApp.Name(r), r.Kind, r.Group) { Same = SameApp.Key(r) };

    [Fact]
    public void CopiesOfOneAppAreOneLine()
    {
        var rules = new[]
        {
            new Rule { Id = "a", Name = "Claude", ExeNames = { "claude.exe" }, SignedBy = { "O=Anthropic, PBC" }, FollowsAiHelpers = true },
            new Rule { Id = "b", Name = "Claude", PathContains = { @"C:\Program Files\WindowsApps\Claude_" }, FollowsAiHelpers = true },
            new Rule { Id = "c", Name = "Claude", ExeNames = { "claude.exe" }, Folders = { "app-1.2" }, FollowsAiHelpers = true },
            new Rule { Id = "d", Name = "Minecraft", ExeNames = { "Minecraft.exe" } },
        }.Select(Summary);
        var lines = SameApp.Lines(rules);
        Assert.Equal(2, lines.Count);
        Assert.Equal(new[] { "a", "b", "c" }, lines.Single(l => l.Name == "Claude").Ids);
    }

    [Fact]
    public void AProgramCantJoinAnotherAppsLineByItsNameAlone()
    {
        var rules = new[]
        {
            new Rule { Id = "real", Name = "Minecraft", ExeNames = { "Minecraft.exe" }, SignedBy = { "O=Mojang AB" } },
            new Rule { Id = "fake", Name = "Minecraft", ExeNames = { "Minecraft.exe" } },
            new Rule { Id = "other", Name = "Minecraft", ExeNames = { "Minecraft.exe" }, SignedBy = { "O=Someone Else" } },
            new Rule { Id = "fake2", Name = "Minecraft", ExeNames = { "mc.exe" } },
        }.Select(Summary);
        Assert.All(SameApp.Lines(rules), l => Assert.Single(l.Ids));
    }

    [Fact]
    public void StoreAppsGoByTheirProtectedPackageFolder()
    {
        var a = new Rule { Id = "a", Name = "WhatsApp", PathContains = { @"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.24.1.0_x64__cv1g1gvanyjgm\" } };
        var b = a with { Id = "b", PathContains = new() { @"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.25.0.0_x64__cv1g1gvanyjgm\" } };
        var notStore = a with { Id = "c", PathContains = new() { @"C:\Users\Sam\WindowsApp\cv1g1gvanyjgm\" } };
        Assert.Equal("store:cv1g1gvanyjgm", SameApp.Key(a));
        Assert.Equal(SameApp.Key(a), SameApp.Key(b));
        Assert.Null(SameApp.Key(notStore));
    }

    [Theory]
    [InlineData("WhatsApp.Root", "WhatsApp.Root.exe", "WhatsApp")]
    [InlineData("WhatsApp", "WhatsApp.Root.exe", "WhatsApp")]
    [InlineData("Node.js", "node.exe", "Node.js")]
    [InlineData("Version 2.1", "Version 2.1.exe", "Version 2.1")]
    public void AFileNameShowsAsTheAppsName(string name, string exe, string shown) =>
        Assert.Equal(shown, SameApp.Name(new Rule { Name = name, ExeNames = { exe } }));

    [Fact]
    public void WebsitesAreNeverMerged() =>
        Assert.Null(SameApp.Key(new Rule { Kind = RuleKind.Site, Name = "YouTube", SignedBy = { "x" } }));
}
