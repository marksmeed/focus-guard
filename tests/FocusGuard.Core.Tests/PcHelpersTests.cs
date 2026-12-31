using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SignersTests
{
    [Theory]
    [InlineData("CN=Intel Corporation, O=Intel Corporation, C=US", "Intel Corporation", true)]
    [InlineData("CN=x, O=\"Dolby Laboratories, Inc.\", C=US", "Dolby Laboratories, Inc.", true)]
    [InlineData("CN=x, O=Realtek Semiconductor Corp., C=TW", "Realtek Semiconductor Corp", true)]
    [InlineData("CN=x, O=Intelligent Games Ltd, C=GB", "Intel Corporation", false)]
    [InlineData("CN=x, O=Acerola Studio, C=GB", "Acer Incorporated", false)]
    [InlineData("CN=\"O=Dell Inc, x\", O=Kid Games, C=GB", "Dell Inc", false)]
    [InlineData("CN=\"x, O=Dell Inc\", C=GB", "Dell Inc", false)]
    [InlineData("O=Dell Inc, O=Kid Games", "Dell Inc", false)]
    [InlineData("not a certificate", "Dell Inc", false)]
    [InlineData(null, "Dell Inc", false)]
    public void OnlyTheWholeCompanyNameCounts(string? subject, string company, bool expected) =>
        Assert.Equal(expected, Signers.IsBy(subject, company));
}

public class PcHelpersTests
{
    [Theory]
    [InlineData("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", C=US", "AMD External Events Client Module", true)]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, C=US", "AMD External Events Client Module", true)]
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, C=US", "AMD External Events Client Module", false)]
    [InlineData("CN=Valve Corp., O=Valve Corp., C=US", "AMD External Events Client Module", false)]
    [InlineData("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", C=US", "Some Game", false)]
    [InlineData(null, "AMD External Events Client Module", false)]
    [InlineData("CN=Google LLC, O=Google LLC, C=US", "Google Chrome | Google Chrome | chrome.exe", false)]
    [InlineData("CN=Google LLC, O=Google LLC, C=US", "Google Chrome", false)]
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, C=US", "PWA Identity Proxy Host | Microsoft Edge", false)]
    [InlineData("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", C=US", "External Events | chrome.exe", false)]
    public void APartOfADriverIsKnownByItsSignerAndDetails(string? signer, string details, bool known) =>
        Assert.Equal(known, PcHelpers.IsDriverPart(new ProgramFacts(signer, details)));

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void NothingWithABrowserEngineIsAPartOfADriver(bool? engine) =>
        Assert.False(PcHelpers.IsDriverPart(new ProgramFacts("O=\"Advanced Micro Devices, Inc.\"", "External Events", engine)));

    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard\");
    private const string Widgets = "MicrosoftWindows.Client.WebExperience_524.1_x64__cw5n1h2txyewy";

    private static bool IsHelper(string path, string? publisher = null, string details = "", string? package = Widgets) =>
        PcHelpers.IsHelper(path, Folders, new ProgramLookup(_ => new ProgramFacts(publisher, details),
            name => name == package ? @"C:\Program Files\WindowsApps\" + name : null));

    [Theory]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\NvContainer\nvcontainer.exe", "CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US", "NVIDIA Container")]
    [InlineData(@"C:\Program Files\Realtek\Audio\HDA\RtkNGUI64.exe", "CN=x, O=Realtek Semiconductor Corp., C=TW", "Realtek HD Audio Manager")]
    [InlineData(@"C:\Program Files\VIA\VIAudioi\VDeck\VDeck.exe", "CN=x, O=VIA Technologies Inc., C=TW", "VIA HD Audio CPL")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe", "CN=x, O=Microsoft Corporation", "Microsoft Edge Update")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\159.0.4402.72\identity_helper.exe", "CN=x, O=Microsoft Corporation", "PWA Identity Proxy Host")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\PlatformExperienceHelper\platform_experience_helper.exe", "CN=x, O=Google LLC", "Google Chrome")]
    [InlineData(@"c:\program files\lghub\lghub_agent.exe", "O=Logitech Inc", "LGHUB Agent")]
    [InlineData(@"C:\Program Files (x86)\Lenovo\VantageService\3.13.43.0\LenovoVantage-(LenovoServiceBridgeAddin).exe", "O=Lenovo", " | Lenovo.Vantage.AddinHost | Lenovo.Vantage.AddinHost.exe | Lenovo.Vantage.AddinHost.exe")]
    [InlineData(@"C:\Program Files\Adobe\Acrobat DC\Acrobat\Browser\WCChromeExtn\WCChromeNativeMessagingHost.exe", "CN=Adobe Inc., O=Adobe Inc., C=US", "Adobe Create PDF plug-in listener for Chrome")]
    [InlineData(@"C:\Program Files\Common Files\microsoft shared\ClickToRun\AppVShNotify.exe", "CN=x, O=Microsoft Corporation", "Microsoft Application Virtualization Client Shell Notifier | Microsoft Office | AppVShNotify.exe")]
    [InlineData(@"C:\Program Files (x86)\Common Files\Adobe\Adobe Desktop Common\IPCBox\AdobeIPCBroker.exe", "CN=Adobe Inc., O=Adobe Inc., C=US", "Creative Cloud Interprocess Service")]
    public void SignedHelpersInTheirMakersFolderAreLeftOpen(string path, string publisher, string details)
    {
        Assert.True(IsHelper(path, publisher, details));
        Assert.False(IsHelper(path, null, details)); // unsigned, or changed since it was signed
        Assert.False(IsHelper(path, "O=Valve Corp.", details)); // someone else's program put in the folder
    }

    [Theory]
    [InlineData("root\\Office16\\MSACCESS.EXE", "Microsoft Access | Microsoft Office | MSACCESS.EXE", false, true)]
    [InlineData("Office16\\MSPUB.EXE", "Microsoft Publisher | Microsoft Publisher | MSPUB.EXE", false, true)]
    [InlineData("root\\Office16\\VISIO.EXE", "Microsoft Visio | Microsoft Office | VISIO.EXE", false, true)]
    [InlineData("root\\Office16\\WINPROJ.EXE", "Microsoft Project | Microsoft Office | WINPROJ.EXE", false, true)]
    [InlineData("root\\Office16\\ONENOTEM.EXE", "Send to OneNote Tool | Microsoft OneNote | OneNoteM.exe", true, false)]
    [InlineData("root\\vfs\\ProgramFilesCommonX64\\Microsoft Shared\\OFFICE16\\ai.exe", "Artificial Intelligence (AI) Host for the Microsoft® Windows® Operating System and Platform x64. | Microsoft Office | ai.exe", true, false)]
    [InlineData("root\\Office16\\OUTLOOK.EXE", "Microsoft Outlook | Microsoft Outlook | Outlook.exe", false, false)] // Up to each parent.
    [InlineData("root\\Office16\\lync.exe", "Skype for Business | Microsoft Office | Lync.exe", false, false)]
    public void OfficePartsAreHelpersAndSomeAppsOnlyStayOpen(string file, string details, bool helper, bool app)
    {
        const string microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation";
        bool IsOpenApp(string path, string publisher) => PcHelpers.IsOpenApp(path, Folders, new ProgramLookup(_ => new ProgramFacts(publisher, details), _ => null));
        var path = @"C:\Program Files\Microsoft Office\" + file;
        Assert.Equal(helper, IsHelper(path, microsoft, details)); // Only a helper's web pages are left open with it.
        Assert.Equal(app, IsOpenApp(path, microsoft));
        Assert.Equal(app, PcHelpers.IsShown(path, Folders, new ProgramLookup(_ => new ProgramFacts(microsoft, details), _ => null)));
        foreach (var (other, publisher) in new[] { (path, "O=Valve Corp."), (path.Replace("Program Files", "Games"), microsoft) })
            Assert.False(IsHelper(other, publisher, details) || IsOpenApp(other, publisher));
    }

    [Fact]
    public void AShortNameAtTheStartOfAWordStillCounts() =>
        Assert.False(IsHelper(@"C:\Program Files\HP\OMENCommandCenter.exe", "CN=HP Inc., O=HP Inc.", "HP System Event"));

    [Fact]
    public void AdobesNodeJsIsStillAScriptRunner() =>
        Assert.False(IsHelper(@"C:\Program Files\Adobe\Adobe Creative Cloud Experience\libs\node.exe", "CN=OpenJS Foundation, O=OpenJS Foundation", "Node.js JavaScript Runtime"));

    [Theory]
    [InlineData(@"C:\Users\kid\Downloads\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA Container")]
    [InlineData(@"D:\Program Files\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA Container")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA GeForce NOW")] // renamed
    [InlineData(@"C:\Program Files\NVIDIA Corporation\x.exe", "O=NVIDIA Corporation", "NVIDIA Web Helper Service")]
    [InlineData(@"C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe", "O=\"Advanced Micro Devices, Inc.\"", "AMD Software")]
    [InlineData(@"C:\Program Files\Lenovo\SLBrowser.exe", "O=Lenovo", "Lenovo Browser")]
    [InlineData(@"C:\Program Files\Lenovo\Lenovo Hotkey.exe", "O=Lenovo", "Some other program")] // the name on the outside
    [InlineData(@"C:\Program Files\Intel\x.exe", "O=Intelligent Games Ltd", "Thunderbolt")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeUpdate\game.exe", "O=Microsoft Corporation", "Minecraft")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "O=Microsoft Corporation", "Microsoft Edge")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "O=Google LLC", "Google Chrome")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\PlatformExperienceHelper\platform_experience_helper.exe", "O=Google LLC", "Google Chrome | Google Chrome | chrome.exe | chrome_exe")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\1\msedgewebview2.exe", "O=Microsoft Corporation", "Microsoft Edge WebView2")]
    [InlineData(@"C:\Program Files\Common Files\microsoft shared\ink\game.exe", null, "TabTip")]
    [InlineData(@"C:\Program Files\Common Files\microsoft shared\ClickToRun\appvlp.exe", "O=Microsoft Corporation", "Microsoft Application Virtualization Virtual Process Launcher")] // opens other programs
    public void OtherProgramsAreStillOrdinaryApps(string path, string? publisher, string details) =>
        Assert.False(IsHelper(path, publisher, details));

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\" + Widgets + @"\Dashboard\Widgets.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\MicrosoftWindows.Fun_1.0_x64__cw5n1h2txyewy\game.exe", false)] // made up: Windows doesn't have it
    [InlineData(@"C:\Users\kid\WindowsApps\" + Widgets + @"\Widgets.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\game.exe", false)]
    [InlineData("", false)]
    public void StorePackagesMustReallyBeInstalled(string path, bool expected) => Assert.Equal(expected, IsHelper(path));

    [Fact]
    public void OrdinaryStoreAppsAreNotHelpersEvenWhenInstalled()
    {
        const string solitaire = "Microsoft.MicrosoftSolitaireCollection_4.1_x64__8wekyb3d8bbwe";
        Assert.False(IsHelper($@"C:\Program Files\WindowsApps\{solitaire}\Solitaire.exe", package: solitaire));
    }

    [Fact]
    public void AWebViewBelongsToTheProgramThatStartedIt()
    {
        var t = new DateTime(2026, 12, 22);
        const string view = @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\1\msedgewebview2.exe";
        var running = new Dictionary<int, RunningProgram>
        {
            [1] = new(0, t, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"),
            [2] = new(1, t.AddMinutes(1), view),
            [3] = new(2, t.AddMinutes(2), view), // its own helper process
            [4] = new(9, t, view),               // the program that started it has gone
            [5] = new(6, t, view),
            [6] = new(0, t.AddMinutes(5), @"C:\Allowed\app.exe"), // a later program that got the old number
            [7] = new(7, t, view),
        };
        RunningProgram? Look(int id) => running.GetValueOrDefault(id);
        Assert.Same(running[1], PcHelpers.WebViewHost(3, Look));
        Assert.Null(PcHelpers.WebViewHost(4, Look));
        Assert.Null(PcHelpers.WebViewHost(5, Look));
        Assert.Null(PcHelpers.WebViewHost(7, Look));
    }

    [Fact]
    public void AcrobatsWebPagesBelongToTheProgramThatStartedThem()
    {
        var t = new DateTime(2026, 12, 22);
        static bool IsPart(string path) => PcHelpers.IsWebPart(path, "Adobe Acrobat");
        const string part = @"C:\Program Files\Adobe\Acrobat DC\Acrobat\acrocef_1\AcroCEF.exe";
        var running = new Dictionary<int, RunningProgram>
        {
            [1] = new(0, t, @"C:\Program Files\Adobe\Acrobat DC\Acrobat\Acrobat.exe"),
            [2] = new(1, t.AddMinutes(1), part),
            [3] = new(2, t.AddMinutes(2), part),
            [4] = new(5, t.AddMinutes(1), part),
            [5] = new(0, t, @"C:\Windows\explorer.exe"),
        };
        Assert.True(IsPart(part));
        Assert.False(IsPart(running[1].Path!));
        Assert.True(PcHelpers.IsWebPart(running[1].Path!, "Adobe AcroCEF | Adobe Acrobat | AcroCEF.exe | AcroCEF"));
        Assert.Same(running[1], PcHelpers.StarterOf(3, running.GetValueOrDefault, IsPart));
        Assert.Same(running[5], PcHelpers.StarterOf(4, running.GetValueOrDefault, IsPart));
    }

    [Theory]
    [InlineData(@"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe", true)]
    [InlineData(@"C:\Windows\explorer.exe", false)]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", false)]
    [InlineData(@"C:\Windows\Temp\SearchHost.exe", false)]
    [InlineData(@"C:\Users\kid\SearchHost.exe", false)]
    public void OnlyAFewOfWindowsProgramsMayShowWebContent(string path, bool expected) =>
        Assert.Equal(expected, PcHelpers.IsWindowsWebViewHost(path, Folders));
}

public class AppReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static SeenApp App(string path, string name, string? ruleId = null, Group group = Group.Blocked) =>
        new() { Path = path, ExeName = path.Split('\\').Last(), DisplayName = name, Starts = 3, RuleId = ruleId, RuleName = ruleId, Group = group };

    private static ActivityEntry Closed(string name, int minutesAgo) => new(Now.AddMinutes(-minutesAgo), ActivityType.Blocked, name, "Not on the allowed list");

    private static string Report(SeenApp[] apps, params ActivityEntry[] activity) =>
        AppReport.Build("0.7.1", "Windows 11 Home 24H2 (build 26100.4652)", "ESET Security (on)", new LimiterConfig { Enabled = true }, AppReport.Closed(apps, activity), Now,
            p => p.Contains("Sound") ? "CN=\"Sound, Inc.\", O=\"Sound, Inc.\", C=US" : null, _ => false,
            new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard"), new[] { "Sam Smith", "sam" });

    [Fact]
    public void ListsClosedProgramsWithTheirPathSignerAndCount()
    {
        var text = Report(new[] { App(@"C:\Program Files\Sound\snd.exe", "Sound helper") }, Closed("snd", 60), Closed("snd", 5));
        Assert.StartsWith("FocusCollie 0.7.1, Windows 11 Home 24H2 (build 26100.4652)" + Environment.NewLine + "Antivirus: ESET Security (on)", text);
        Assert.Contains("snd.exe (Sound helper)", text);
        Assert.Contains(@"C:\Program Files\Sound\snd.exe", text);
        Assert.Contains("Signed by: Sound, Inc.", text);
        Assert.Contains("Closed 2 times, last on 22 December 2026 09:55. Now: on no list.", text);
    }

    [Fact]
    public void KeepsProgramsAParentHasSinceAllowed()
    {
        var text = Report(new[] { App(@"C:\x\audio.exe", "Audio", "audio", Group.Always) }, Closed("audio", 60));
        Assert.Contains("always allowed by a parent", text);
    }

    [Fact]
    public void LeavesOutWebsitesPeopleAndAppsTheParentHasSorted()
    {
        var text = Report(new[]
            {
                App(@"C:\Users\Sam Smith\AppData\Local\Helper\helper.exe", "Helper"),
                App(@"C:\Users\Sam Smith\OneDrive - Smith Family\odd.exe", "Odd"),
                App(@"D:\Sam Smith\two.exe", "Sam's helper"),
                App(@"C:\Games\blockgame.exe", "Block Game", "blockgame"),
                App(@"C:\Games\timed.exe", "Timed Game", "timed", Group.Scheduled),
                App(@"C:\x\neverclosed.exe", "Never closed"),
            },
            Closed("helper", 5), Closed("odd", 5), Closed("two", 5), Closed("blockgame", 5), Closed("timed", 5), Closed("YouTube", 5),
            new ActivityEntry(Now, ActivityType.Asked, "neverclosed", "Asked for 30 minutes"));
        Assert.Contains(@"C:\Users\(user)\AppData\Local\Helper\helper.exe", text);
        Assert.DoesNotContain("Sam", text);
        Assert.DoesNotContain("Family", text);
        Assert.Contains(@"(another folder)\odd.exe", text);
        Assert.Contains("two.exe ((user)'s helper)", text);
        Assert.DoesNotContain("Game", text);
        Assert.DoesNotContain("YouTube", text);
        Assert.DoesNotContain("neverclosed", text);
    }

    [Fact]
    public void SaysSoWhenNothingWasClosed() => Assert.Contains("No programs on no list were closed", Report(Array.Empty<SeenApp>()));
}
