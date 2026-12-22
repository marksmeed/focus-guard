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

    [Theory]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastUI.exe", "CN=x, O=Avast Software s.r.o., C=CZ")]
    [InlineData(@"C:\Program Files\ESET\ESET Security\eguiproxy.exe", "CN=x, O=\"ESET, spol. s r.o.\", C=SK")]
    [InlineData(@"C:\Program Files (x86)\McAfee\x\y.exe", "O=\"McAfee, LLC\"")]
    [InlineData(@"C:\ProgramData\Sophos\AutoUpdate\ui.exe", "O=Sophos Ltd")]
    public void KnownSecurityCompaniesAreLeftAlone(string path, string publisher)
    {
        Assert.True(Is(path, publisher));
        Assert.False(Is(path, null));
        Assert.False(Is(path, "O=Kid Games"));
    }

    [Theory]
    [InlineData(@"C:\Program Files\AVAST Software\Browser\Application\x.exe", "O=Avast Software s.r.o.", "Avast Secure Browser")]
    [InlineData(@"C:\Program Files\Bitdefender\x\obk.exe", "O=Bitdefender SRL", "Bitdefender Safepay")]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastBrowser.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Users\kid\Downloads\AvastUI.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Program Files\AvastUI.exe", "O=Avast Software s.r.o.", "")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", "O=Valve Corp.", "Steam")]
    public void TheirBrowsersAndEverythingElseFollowTheRules(string path, string publisher, string details) =>
        Assert.False(Is(path, publisher, details));

    [Fact]
    public void AnyMakerCountsWhenWindowsRunsItsAntivirusProtected()
    {
        const string ui = @"C:\Program Files\New Maker\Antivirus\ui\tray.exe";
        Assert.True(Is(ui, "O=New Maker Ltd"));
        Assert.False(Is(ui, "O=New Maker Ltd", engineRuns: false));
        Assert.False(Is(ui, "O=Valve Corp.")); // a game put in the antivirus folder
        Assert.False(Is(@"C:\Program Files\New Maker\Game\game.exe", "O=New Maker Ltd")); // the same maker's other programs
        Assert.False(Is(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4\game.exe", "O=Microsoft Corporation"));
    }
}
