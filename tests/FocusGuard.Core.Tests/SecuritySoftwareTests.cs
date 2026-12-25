using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SecuritySoftwareTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private const string Engine = @"C:\Program Files\New Maker\Antivirus\engine.exe";

    private static bool Is(string path, string? publisher, string details = "", bool engineRuns = true) =>
        SecuritySoftware.IsSecuritySoftware(path, Folders,
            p => p == Engine ? new ProgramFacts("CN=x, O=New Maker Ltd", "") : new ProgramFacts(publisher, details),
            () => engineRuns ? new[] { @"C:\ProgramData\Microsoft\Windows Defender\Platform\4\MsMpEng.exe", Engine } : Array.Empty<string>());

    /// <summary>Looking for a browser engine reads the program's whole folder, and this is asked about every program every second.</summary>
    [Fact]
    public void AnEngineIsOnlyLookedForInSecuritySoftware()
    {
        var looked = 0;
        bool Found(string publisher, bool engine) => SecuritySoftware.IsSecuritySoftware(@"C:\Program Files\Some Maker\app.exe", Folders,
            _ => new ProgramFacts(publisher, "") { Engine = new(() => { looked++; return engine; }) }, () => Array.Empty<string>());
        Assert.False(Found("O=Kid Games", false));
        Assert.Equal(0, looked);
        Assert.True(Found("O=Sophos Ltd", false));
        Assert.False(Found("O=Sophos Ltd", true));
        Assert.Equal(2, looked);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastUI.exe", "CN=x, O=Avast Software s.r.o., C=CZ")]
    [InlineData(@"C:\Program Files\ESET\ESET Security\eguiproxy.exe", "CN=x, O=\"ESET, spol. s r.o.\", C=SK")]
    [InlineData(@"C:\Program Files\ESET\ESET Security\egui.exe", "CN=\"ESET, spol. s r.o.\", O=\"ESET, spol. s r.o.\", L=Bratislava, C=SK")]
    [InlineData(@"C:\Program Files\ESET\ESET Security\ekrn.exe", "CN=\"ESET, spol. s r.o.\", O=\"ESET, spol. s r.o.\", L=Bratislava, C=SK")]
    [InlineData(@"C:\Program Files (x86)\TotalAV\TotalAV.exe", "O=Protected.net Group Limited")]
    [InlineData(@"C:\Program Files (x86)\McAfee\x\y.exe", "O=\"McAfee, LLC\"")]
    [InlineData(@"C:\ProgramData\Sophos\AutoUpdate\ui.exe", "O=Sophos Ltd")]
    [InlineData(@"C:\Program Files\HP\Sure Click\servers\BrService.exe", "O=\"Bromium, Inc.\"")]
    public void KnownSecurityCompaniesAreLeftAlone(string path, string publisher)
    {
        Assert.True(Is(path, publisher));
        Assert.False(Is(path, null));
        Assert.False(Is(path, "O=Kid Games"));
    }

    [Theory]
    [InlineData(@"C:\Program Files\AVAST Software\Browser\Application\x.exe", "O=Avast Software s.r.o.", "Avast Secure Browser")]
    [InlineData(@"C:\Program Files\Bitdefender\x\obk.exe", "O=Bitdefender SRL", "Bitdefender Safepay")]
    [InlineData(@"C:\Program Files\HP\Sure Click\x\x.exe", "O=\"Bromium, Inc.\"", "HP Sure Click Secure Browser")]
    [InlineData(@"C:\Program Files\Fortinet\FortiClient\FortiClient.exe", "O=Fortinet, Inc.", "FortiClient")]
    [InlineData(@"C:\Program Files\Piriform\CCleaner 7\CCleaner.exe", "O=Gen Digital Inc.", "CCleaner 7")]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastBrowser.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Program Files\Norton\Neo\x.exe", "O=Gen Digital Inc.", "Norton Neo | Norton Neo")]
    [InlineData(@"C:\Program Files\Norton\x\x.exe", "O=Gen Digital Inc.", "Avast Browser | Avast | x.exe")]
    [InlineData(@"C:\Program Files\Norton\x\chrome.exe", "O=Gen Digital Inc.", "")]
    [InlineData(@"C:\Program Files\Norton\x\y.exe", "O=Gen Digital Inc.", " |  | launcher.exe | ")]
    [InlineData(@"C:\Users\kid\Downloads\AvastUI.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Program Files\AvastUI.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", "O=Valve Corp.", "Steam")]
    public void TheirBrowsersAndEverythingElseFollowTheRules(string path, string publisher, string details) =>
        Assert.False(Is(path, publisher, details));

    [Theory]
    [InlineData("ESET Operating Memory Scanner | ESET Security")]
    [InlineData("Operations centre | Neon theme helper")]
    [InlineData("Browser protection service | WebAdvisor")]
    public void PartsOfOtherWordsDontMakeABrowser(string details) =>
        Assert.True(Is(@"C:\Program Files\ESET\ESET Security\x.exe", "O=\"ESET, spol. s r.o.\"", details));

    [Fact]
    public void EsetsProxyWindowIsLeftOpen() => Assert.True(SecuritySoftware.IsSecuritySoftware(
        @"C:\Program Files\ESET\ESET Security\eguiProxy.exe", Folders,
        _ => new ProgramFacts("CN=\"ESET, spol. s r.o.\", O=\"ESET, spol. s r.o.\", L=Bratislava, C=SK", "ESET Proxy GUI | ESET Security | eguiProxy.exe | eguiProxy.exe"),
        () => Array.Empty<string>()));

    [Fact]
    public void AMakersGamesInTheSameTopFolderAreNotItsAntivirus()
    {
        const string engine = @"C:\Program Files (x86)\Tencent\QQPCMgr\1\engine.exe";
        bool Check(string path) => SecuritySoftware.IsSecuritySoftware(path, Folders, _ => new ProgramFacts("O=Tencent Ltd", ""), () => new[] { engine });
        Assert.True(Check(@"C:\Program Files (x86)\Tencent\QQPCMgr\1\tray.exe"));
        Assert.False(Check(@"C:\Program Files (x86)\Tencent\Game\game.exe"));
    }

    [Fact]
    public void AProgramWithABrowserEngineBesideItIsABrowser() =>
        Assert.False(SecuritySoftware.IsSecuritySoftware(@"C:\Program Files\Norton\x\y.exe", Folders,
            _ => new ProgramFacts("O=Gen Digital Inc.", "Norton", HasBrowserEngine: true), Array.Empty<string>));

    [Fact]
    public void AFolderThatCantBeLookedInDoesntCountAgainstAntivirus()
    {
        ProgramFacts Facts(string _) => new("O=Gen Digital Inc.", "Norton", HasBrowserEngine: null);
        Assert.True(SecuritySoftware.IsSecuritySoftware(@"C:\Program Files\Norton\x\y.exe", Folders, Facts, Array.Empty<string>));
        Assert.False(RunningScan.MayLeaveOpen(@"C:\Program Files\Acme\acme.exe", "Acme", Facts(""), Folders, AppCategories.BuiltIn, null));
    }

    [Fact]
    public void AnyMakerCountsWhenWindowsRunsItsAntivirusProtected()
    {
        const string ui = @"C:\Program Files\New Maker\Antivirus\ui\tray.exe";
        Assert.True(Is(ui, "O=New Maker Ltd"));
        Assert.False(Is(ui, "O=New Maker Ltd", engineRuns: false));
        Assert.False(Is(ui, "O=Valve Corp.")); // a game put in the antivirus folder
        Assert.True(Is(@"C:\Program Files\New Maker\Window\ui.exe", "O=New Maker Ltd")); // beside the engine's folder
        Assert.False(Is(@"C:\Program Files\Other\game.exe", "O=New Maker Ltd"));
        Assert.False(Is(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4\game.exe", "O=Microsoft Corporation"));
    }
}
