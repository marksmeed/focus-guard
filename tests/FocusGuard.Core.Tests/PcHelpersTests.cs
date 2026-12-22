using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class PcHelpersTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard\");

    private static bool IsHelper(string path, string? publisher = null, string details = "") =>
        PcHelpers.IsHelper(path, Folders, _ => new ProgramFacts(publisher, details));

    [Theory]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\NvContainer\nvcontainer.exe", "CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US", "NVIDIA Container")]
    [InlineData(@"C:\Program Files\Realtek\Audio\HDA\RtkNGUI64.exe", "CN=x, O=Realtek Semiconductor Corp., C=TW", "Realtek HD Audio Manager")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\131.0.1\msedgewebview2.exe", "CN=Microsoft Corporation, O=Microsoft Corporation", "Microsoft Edge WebView2")]
    [InlineData(@"c:\program files\lghub\lghub_agent.exe", "O=Logitech Inc", "LGHUB Agent")]
    public void SignedHelpersInTheirMakersFolderAreLeftOpen(string path, string publisher, string details)
    {
        Assert.True(IsHelper(path, publisher, details));
        Assert.False(IsHelper(path, null, details)); // unsigned, or changed since it was signed
        Assert.False(IsHelper(path, "O=Valve Corp.", details)); // someone else's program put in the folder
    }

    [Theory]
    [InlineData(@"C:\Users\kid\Downloads\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA Container")]
    [InlineData(@"D:\Program Files\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA Container")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\nvcontainer.exe", "O=NVIDIA Corporation", "NVIDIA GeForce NOW")] // renamed
    [InlineData(@"C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe", "O=Advanced Micro Devices Inc.", "")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\game.exe", "O=Microsoft Corporation", "Minecraft")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "O=Microsoft Corporation", "Microsoft Edge")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation Games\game.exe", "O=NVIDIA Corporation", "")]
    public void OtherProgramsAreStillOrdinaryApps(string path, string publisher, string details) =>
        Assert.False(IsHelper(path, publisher, details));

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\MicrosoftWindows.Client.WebExperience_524.1_x64__cw5n1h2txyewy\Dashboard\Widgets.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.SecHealthUI_1000.2_x64__8wekyb3d8bbwe\SecHealthUI.exe", true)]
    [InlineData(@"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\MicrosoftWindows.Client.WebExperience_524.1_x64__abcdefghjkmnp\Widgets.exe", false)]
    [InlineData(@"C:\Users\kid\WindowsApps\MicrosoftWindows.Client.WebExperience_524.1_x64__cw5n1h2txyewy\Widgets.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.MicrosoftSolitaireCollection_4.1_x64__8wekyb3d8bbwe\Solitaire.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.GamingApp_2.1_x64__8wekyb3d8bbwe\XboxPcApp.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\game.exe", false)]
    [InlineData("", false)]
    public void OnlyWindowsOwnStorePackagesAreLeftOpen(string path, bool expected) => Assert.Equal(expected, IsHelper(path));

    [Fact]
    public void TheFileIsOnlyReadWhenItsFolderFits()
    {
        Assert.False(PcHelpers.IsHelper(@"C:\Games\game.exe", Folders, _ => throw new InvalidOperationException()));
    }
}

public class AppReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static SeenApp App(string path, string name, string? ruleId = null, Group group = Group.Blocked) =>
        new() { Path = path, ExeName = path.Split('\\').Last(), DisplayName = name, Starts = 3, RuleId = ruleId, RuleName = ruleId, Group = group };

    private static ActivityEntry Closed(string name, int minutesAgo) => new(Now.AddMinutes(-minutesAgo), ActivityType.Blocked, name, "Not on the allowed list");

    private static string Report(SeenApp[] apps, params ActivityEntry[] activity) =>
        AppReport.Build("0.7.1", "Windows 10.0.26100.0", new LimiterConfig { Enabled = true }, AppReport.Closed(apps, activity), Now,
            p => p.Contains("Sound") ? "CN=\"Sound, Inc.\", O=\"Sound, Inc.\", C=US" : null, _ => false);

    [Fact]
    public void ListsClosedProgramsWithTheirPathSignerAndCount()
    {
        var text = Report(new[] { App(@"C:\Program Files\Sound\snd.exe", "Sound helper") }, Closed("snd", 60), Closed("snd", 5));
        Assert.StartsWith("FocusGuard 0.7.1, Windows 10.0.26100.0", text);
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
                App(@"C:\Games\blockgame.exe", "Block Game", "blockgame"),
                App(@"C:\Games\timed.exe", "Timed Game", "timed", Group.Scheduled),
                App(@"C:\x\neverclosed.exe", "Never closed"),
            },
            Closed("helper", 5), Closed("blockgame", 5), Closed("timed", 5), Closed("YouTube", 5),
            new ActivityEntry(Now, ActivityType.Asked, "neverclosed", "Asked for 30 minutes"));
        Assert.Contains(@"C:\Users\(user)\AppData\Local\Helper\helper.exe", text);
        Assert.DoesNotContain("Sam", text);
        Assert.DoesNotContain("Game", text);
        Assert.DoesNotContain("YouTube", text);
        Assert.DoesNotContain("neverclosed", text);
    }

    [Fact]
    public void SaysSoWhenNothingWasClosed() => Assert.Contains("No programs on no list were closed", Report(Array.Empty<SeenApp>()));
}
