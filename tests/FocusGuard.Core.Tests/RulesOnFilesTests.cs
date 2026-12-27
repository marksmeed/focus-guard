using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class RulesOnFilesTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\Thing");
    private static readonly ProgramFile[] Files =
    {
        new(@"C:\Program Files\Thing\Thing.Service.exe", 150_000),
        new(@"C:\Program Files\Thing\Thing.Tray.exe", 90_000),
        new(@"C:\Program Files\Thing Spare\Thing.Service.exe", 150_000),
    };

    private static string PathRule(string path, string action = "Deny", string sid = "S-1-1-0", string exceptions = "") =>
        $"<FilePathRule Id=\"a\" Name=\"n\" Description=\"\" UserOrGroupSid=\"{sid}\" Action=\"{action}\"><Conditions><FilePathCondition Path=\"{path}\" /></Conditions>{exceptions}</FilePathRule>";

    private static string HashRule(string name, long length, string action = "Deny") =>
        $"<FileHashRule Id=\"a\" Name=\"n\" Description=\"\" UserOrGroupSid=\"S-1-1-0\" Action=\"{action}\"><Conditions><FileHashCondition><FileHash Type=\"SHA256\" Data=\"0x00\" SourceFileName=\"other.exe\" SourceFileLength=\"5\" /><FileHash Type=\"SHA256\" Data=\"0x01\" SourceFileName=\"{name}\" SourceFileLength=\"{length}\" /></FileHashCondition></Conditions></FileHashRule>";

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
    public void AFingerprintCountsForAFileOfThatNameAndLength()
    {
        Assert.True(RulesOnFiles.Refuses(HashRule("thing.service.exe", 150_000), Files, Folders));
        Assert.False(RulesOnFiles.Refuses(HashRule("Thing.Service.exe", 150_001), Files, Folders)); // An older version's.
        Assert.False(RulesOnFiles.Refuses(HashRule("Else.exe", 150_000), Files, Folders));
        Assert.False(RulesOnFiles.Refuses(HashRule("Thing.Service.exe", 150_000, action: "Allow"), Files, Folders));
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
}
