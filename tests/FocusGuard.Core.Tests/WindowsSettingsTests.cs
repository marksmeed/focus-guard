namespace FocusGuard.Core.Tests;

public class WindowsSettingsTests
{
    [Theory]
    [InlineData("DOTNET_gcServer", true)]
    [InlineData("dotnet_tieredcompilation", true)]
    [InlineData("COMPlus_gcServer", true)]
    [InlineData("CORECLR_ENABLE_PROFILING", true)]
    [InlineData("DOTNET_CLI_TELEMETRY_OPTOUT", false)]
    [InlineData("DOTNET_ROOT(x86)", false)]
    [InlineData("DOTNET_NOLOGO", false)]
    [InlineData("Path", false)]
    [InlineData("MY_DOTNET_THING", false)]
    public void OnlySettingsThatChangeDotNetItself(string name, bool changes) => Assert.Equal(changes, WindowsSettings.ChangesDotNet(name));

    [Fact]
    public void OnlyThisFoldersFilesLeaveTheList()
    {
        const string folder = @"C:\Program Files\FocusGuard Recovery";
        var other = new[] { @"\??\C:\Temp\a.tmp", "", @"\??\C:\Program Files\FocusGuard Recovery 2\b.dll", @"!\??\C:\new.dll" };
        var list = new[] { other[0], other[1], @"\??\C:\program files\FocusGuard Recovery\x.dll", "", other[2], other[3], @"\??\" + folder, "" };
        Assert.Equal(other, WindowsSettings.WithoutFolder(list, folder));
        Assert.Null(WindowsSettings.WithoutFolder(other, folder));
        Assert.Null(WindowsSettings.WithoutFolder(new[] { @"\??\" + folder }, folder));
    }
}
