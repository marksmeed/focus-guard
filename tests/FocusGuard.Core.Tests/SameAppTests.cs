using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SameAppTests
{
    private const string ClaudeStore = @"C:\Program Files\WindowsApps\Claude_1.0.3.0_x64__pzs8sxrjxfjjc\app\claude.exe";
    private const string ClaudeStoreNewer = @"C:\Program Files\WindowsApps\Claude_1.1.0.0_x64__pzs8sxrjxfjjc\app\Claude Helper.exe";
    private const string WhatsAppStore = @"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.24.1.0_x64__cv1g1gvanyjgm\WhatsApp.Root.exe";

    private static List<RuleSummary> Summaries(LimiterConfig config, Func<Rule, string?>? signer = null) =>
        config.Rules.Select(r => new RuleSummary(r.Id, SameApp.Name(r), r.Kind, r.Group) { Same = SameApp.Key(r, signer?.Invoke(r)) }).ToList();

    private static LimiterConfig Sorted(params (string Path, string Name)[] apps)
    {
        var config = AppGroups.Ensure(new LimiterConfig());
        foreach (var (path, name) in apps) config = RuleEditor.SetAppGroup(config, path, Group.Scheduled, name, "games");
        return config;
    }

    [Fact]
    public void StoreCopiesAParentSortedAreOneLine()
    {
        var config = Sorted((ClaudeStore, "Claude"), (ClaudeStoreNewer, "Claude"), (WhatsAppStore, "WhatsApp"), (@"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.25.0.0_x64__cv1g1gvanyjgm\WhatsApp.exe", "WhatsApp"));
        var lines = SameApp.Lines(Summaries(config));
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal(2, l.Ids.Count));
    }

    [Fact]
    public void FocusGuardsOwnShortFormForStoreAppsCounts()
    {
        var own = new Rule { Id = "a", Name = "WhatsApp", PathContains = { @"\WindowsApps\5319275A.WhatsAppDesktop_" } };
        Assert.Equal("store:5319275a.whatsappdesktop", SameApp.Key(own));
        Assert.Equal(SameApp.Key(own), SameApp.Key(Sorted((WhatsAppStore, "WhatsApp")).Rules[0]));
    }

    [Fact]
    public void OnlyWindowsOwnStoreFolderCounts()
    {
        var config = Sorted((@"D:\Games\WindowsApps\5319275A.WhatsAppDesktop_1_x64__cv1g1gvanyjgm\WhatsApp.exe", "WhatsApp"),
            (@"C:\Users\Sam\AppData\Local\WindowsApps\Claude_1_x64__pzs8sxrjxfjjc\claude.exe", "Claude"));
        Assert.All(config.Rules.Where(r => r.Kind == RuleKind.App), r => Assert.Null(SameApp.Key(r)));
        // A folder the child can write to can't borrow the short form either.
        Assert.Null(SameApp.Key(new Rule { Folders = { @"D:\WindowsApps\Claude_*_x64__pzs8sxrjxfjjc\" } }));
    }

    [Fact]
    public void SignedCopiesGoByTheMakerOfTheFileWhenTheRuleKeepsNone()
    {
        var config = Sorted((@"C:\Users\Sam\AppData\Local\AnthropicClaude\app-1.2.0\claude.exe", "Claude"), (@"C:\Users\Sam\AppData\Local\AnthropicClaude\app-1.2.0\resources\claude-helper.exe", "Claude"),
            (@"C:\Users\Sam\Downloads\claude.exe", "Claude"));
        string? Signer(Rule r) => r.Folders.Any(f => f.Contains("AnthropicClaude")) ? Signers.Organisation("CN=\"Anthropic, PBC\", O=\"Anthropic, PBC\", L=San Francisco, S=California, C=US") : null;
        var claude = SameApp.Lines(Summaries(config, Signer)).Where(l => l.Name == "Claude").ToList();
        Assert.Equal(2, claude.Count);
        Assert.Contains(claude, l => l.Ids.Count == 2);
        // The maker kept on a rule is the same maker.
        var installed = config.Rules.First(r => r.Folders.Any(f => f.Contains("AnthropicClaude")));
        Assert.Equal(SameApp.Key(new Rule { SignedBy = { "O=Anthropic, PBC" } }), SameApp.Key(installed, Signer(installed)));
    }

    [Fact]
    public void AMakerHiddenInsideAnotherPartOfTheCertificateDoesntCount()
    {
        var maker = Signers.Organisation("CN=\"Bad Games, O=Blocky Studios\", O=Bad Games Ltd, C=GB");
        Assert.Equal("Bad Games Ltd", maker);
        var real = new Rule { Id = "real", Name = "Blocky", ExeNames = { "Blocky.exe" }, SignedBy = { "O=Blocky Studios" } };
        var other = new Rule { Id = "other", Name = "Blocky", ExeNames = { "Blocky.exe" }, Folders = { @"C:\Users\Sam\Downloads\" } };
        Assert.NotEqual(SameApp.Key(real), SameApp.Key(other, maker));
    }

    [Fact]
    public void AProgramCantJoinAnotherAppsLineByItsNameAlone()
    {
        var rules = new[]
        {
            new Rule { Id = "real", Name = "Minecraft", ExeNames = { "Minecraft.exe" }, SignedBy = { "O=Mojang AB" } },
            new Rule { Id = "fake", Name = "Minecraft", ExeNames = { "Minecraft.exe" } },
            new Rule { Id = "other", Name = "Minecraft", ExeNames = { "Minecraft.exe" }, SignedBy = { "O=Someone Else" } },
        }.Select(r => new RuleSummary(r.Id, SameApp.Name(r), r.Kind, r.Group) { Same = SameApp.Key(r) });
        Assert.All(SameApp.Lines(rules), l => Assert.Single(l.Ids));
    }

    [Fact]
    public void AiHelpersFocusGuardSortedGoTogether()
    {
        var rules = new[]
        {
            new Rule { Id = "a", Name = "Claude", ExeNames = { "claude.exe" }, SignedBy = { "O=Anthropic, PBC" }, FollowsAiHelpers = true },
            new Rule { Id = "b", Name = "Claude", PathContains = { @"\WindowsApps\Claude_" }, FollowsAiHelpers = true },
        }.Select(r => new RuleSummary(r.Id, SameApp.Name(r), r.Kind, r.Group) { Same = SameApp.Key(r) });
        Assert.Single(SameApp.Lines(rules));
    }

    [Theory]
    [InlineData("WhatsApp.Root", "WhatsApp.Root.exe", "WhatsApp")]
    [InlineData("Microsoft.Photos", "Microsoft.Photos.exe", "Microsoft.Photos")]
    [InlineData("Microsoft.Media.Player", "Microsoft.Media.Player.exe", "Microsoft.Media.Player")]
    [InlineData("Tree.Root", "Other.exe", "Tree.Root")]
    public void OnlyARootFileNameIsShortened(string name, string exe, string shown) =>
        Assert.Equal(shown, SameApp.Name(new Rule { Name = name, ExeNames = { exe } }));

    [Fact]
    public void WebsitesAreNeverMerged() =>
        Assert.Null(SameApp.Key(new Rule { Kind = RuleKind.Site, Name = "YouTube", SignedBy = { "x" } }));
}
