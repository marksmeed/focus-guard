using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class RulesOnFilesTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\Thing");
    private static readonly ProgramFile[] Files =
    {
        new(@"C:\Program Files\Thing\Thing.Service.exe", "AB12CD"),
        new(@"C:\Program Files\Thing\Thing.Tray.exe", "EF3456"),
        new(@"C:\Program Files\Thing Spare\Thing.Service.exe"),
    };

    private static string PathRule(string path, string action = "Deny", string sid = "S-1-1-0", string exceptions = "") =>
        $"<FilePathRule Id=\"a\" Name=\"n\" Description=\"\" UserOrGroupSid=\"{sid}\" Action=\"{action}\"><Conditions><FilePathCondition Path=\"{path}\" /></Conditions>{exceptions}</FilePathRule>";

    private static string HashRule(string data, string name = "anything.exe", string action = "Deny") =>
        $"<FileHashRule Id=\"a\" Name=\"n\" Description=\"\" UserOrGroupSid=\"S-1-1-0\" Action=\"{action}\"><Conditions><FileHashCondition><FileHash Type=\"SHA256\" Data=\"0x00\" SourceFileName=\"other.exe\" SourceFileLength=\"5\" /><FileHash Type=\"SHA256\" Data=\"{data}\" SourceFileName=\"{name}\" SourceFileLength=\"7\" /></FileHashCondition></Conditions></FileHashRule>";

    [Fact]
    public void RulesThatAllowOnlyOtherThingsLeaveTheFilesOut()
    {
        var windowsOnly = new[] { PathRule(@"%WINDIR%\*", action: "Allow") };
        var both = new[] { PathRule(@"%WINDIR%\*", action: "Allow"), PathRule(@"%PROGRAMFILES%\*", action: "Allow") };
        var oneFolder = new[] { PathRule(@"%PROGRAMFILES%\Thing\*", action: "Allow") };
        Assert.True(RulesOnFiles.LeavesOut(windowsOnly, Files, Folders));
        Assert.False(RulesOnFiles.LeavesOut(both, Files, Folders));
        Assert.True(RulesOnFiles.LeavesOut(oneFolder, Files, Folders)); // The spare copy is in another folder.
        Assert.False(RulesOnFiles.LeavesOut(Array.Empty<string>(), Files, Folders));
        // What only administrators may start doesn't help a program started the ordinary way.
        Assert.True(RulesOnFiles.LeavesOut(new[] { windowsOnly[0], PathRule("*", action: "Allow", sid: "S-1-5-32-544") }, Files, Folders));
        // A rule by maker might allow them: not judged, so nothing is said.
        Assert.False(RulesOnFiles.LeavesOut(new[] { windowsOnly[0], "<FilePublisherRule Action=\"Allow\" />" }, Files, Folders));
    }

    [Theory]
    [InlineData(@"%PROGRAMFILES%\Thing\Thing.Service.exe")]
    [InlineData(@"%PROGRAMFILES%\Thing Spare\*")]
    [InlineData(@"%programfiles%\Thing\*")]
    [InlineData(@"C:\Program Files\Thing\*")]
    [InlineData(@"c:\program files\thing\thing.tray.exe")]
    [InlineData(@"C:\Program Files\Thing")]
    [InlineData(@"C:\Program Files\Thing\")]
    [InlineData(@"%OSDRIVE%\Program Files\*")]
    [InlineData(@"%OSDRIVE%\*")]
    [InlineData(@"*")]
    [InlineData(@"*\Thing.Service.exe")]
    [InlineData(@"C:\Program Files\Th*\*.exe")]
    [InlineData(@"C:\Program Files\Thin?\Thing.Tray.exe")]
    public void ARuleThatRefusesWhereAFileIsCoversIt(string path) => Assert.True(RulesOnFiles.Refuses(PathRule(path), Files, Folders));

    [Theory]
    [InlineData(@"%PROGRAMFILES%\Other\*")]
    [InlineData(@"C:\Program Files\Thing\Other.exe")]
    [InlineData(@"C:\Program Files\Thin")]
    [InlineData(@"%WINDIR%\*")]
    [InlineData(@"%SYSTEM32%\*")]
    [InlineData(@"%REMOVABLE%\*")]
    [InlineData(@"%HOT%\*")]
    [InlineData(@"D:\*")]
    [InlineData("")]
    public void ARuleForSomewhereElseDoesNot(string path) => Assert.False(RulesOnFiles.Refuses(PathRule(path), Files, Folders));

    [Fact]
    public void OnlyARuleThatRefusesCounts() => Assert.False(RulesOnFiles.Refuses(PathRule("*", action: "Allow"), Files, Folders));

    [Fact]
    public void ARuleForOneAccountOrGroupCountsToo() =>
        Assert.True(RulesOnFiles.Refuses(PathRule(@"C:\Program Files\Thing\*", sid: "S-1-5-21-1-2-3-1001"), Files, Folders));

    [Fact]
    public void AFileTheRuleMakesAnExceptionForIsNotCovered()
    {
        var all = "<Exceptions><FilePathCondition Path=\"%PROGRAMFILES%\\Thing*\" /></Exceptions>";
        Assert.False(RulesOnFiles.Refuses(PathRule("*", exceptions: all), Files, Folders));
        var one = "<Exceptions><FilePathCondition Path=\"%PROGRAMFILES%\\Thing\\Thing.Tray.exe\" /></Exceptions>";
        Assert.True(RulesOnFiles.Refuses(PathRule(@"%PROGRAMFILES%\Thing\*", exceptions: one), Files, Folders));
    }

    [Fact]
    public void OnlyTheFingerprintItselfCounts()
    {
        Assert.True(RulesOnFiles.Refuses(HashRule("0xab12cd"), Files, Folders));
        Assert.True(RulesOnFiles.Refuses(HashRule("EF3456"), Files, Folders));
        Assert.False(RulesOnFiles.Refuses(HashRule("0x999999", name: "Thing.Service.exe"), Files, Folders)); // The name beside it proves nothing.
        Assert.False(RulesOnFiles.Refuses(HashRule("0xAB12CD", action: "Allow"), Files, Folders));
        Assert.False(RulesOnFiles.Refuses(HashRule("0x"), Files, Folders));
    }

    [Fact]
    public void ARuleThatAllowsIsJudgedTheSameWay()
    {
        Assert.True(RulesOnFiles.Allows(PathRule(@"%PROGRAMFILES%\*", action: "Allow"), Files, Folders));
        Assert.True(RulesOnFiles.Allows(HashRule("0xAB12CD", action: "Allow"), Files, Folders));
        Assert.False(RulesOnFiles.Allows(PathRule(@"%WINDIR%\*", action: "Allow"), Files, Folders));
        Assert.False(RulesOnFiles.Allows(PathRule(@"%PROGRAMFILES%\*"), Files, Folders));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a rule")]
    [InlineData("<FilePathRule Action=\"Deny\" />")]
    [InlineData("<FilePublisherRule Action=\"Deny\"><Conditions><FilePublisherCondition PublisherName=\"*\" ProductName=\"*\" BinaryName=\"*\" /></Conditions></FilePublisherRule>")]
    public void WhatCannotBeReadOrJudgedCoversNothing(string? rule) => Assert.False(RulesOnFiles.Refuses(rule, Files, Folders));

    [Fact]
    public void NoFilesNothingCovered() => Assert.False(RulesOnFiles.Refuses(PathRule("*"), System.Array.Empty<ProgramFile>(), Folders));

    [Fact]
    public void APathFullOfStarsIsJudgedQuicklyAndRightly()
    {
        var stars = string.Concat(Enumerable.Repeat("*a", 40));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(RulesOnFiles.Refuses(PathRule($@"%PROGRAMFILES%\{stars}*zzz"), Files, Folders));
        Assert.True(RulesOnFiles.Refuses(PathRule(@"*\*h*n*\*.S*r*.e?e"), Files, Folders));
        Assert.True(RulesOnFiles.Refuses(PathRule(@"%PROGRAMFILES%\***\*****"), Files, Folders));
        Assert.True(clock.ElapsedMilliseconds < 1000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void WhatCannotBeReadIsKnownAsSuch()
    {
        Assert.True(RulesOnFiles.CanBeRead(PathRule(@"C:\x")));
        Assert.False(RulesOnFiles.CanBeRead("<FilePathRule"));
        Assert.False(RulesOnFiles.CanBeRead(""));
        Assert.False(RulesOnFiles.CanBeRead("<a>" + new string('x', 200_001) + "</a>"));
    }
}
