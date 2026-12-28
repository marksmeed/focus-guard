using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PcFactsTests
{
    private static string Windows(string product, string? edition, string? version, string? build, int? update, string? releaseId = null) =>
        PcFacts.Windows(name => name switch
        {
            "ProductName" => product, "EditionID" => edition, "DisplayVersion" => version, "ReleaseId" => releaseId,
            "CurrentBuildNumber" => build, "UBR" => update, _ => null,
        });

    [Theory]
    [InlineData("Windows 10 Home", "Core", "25H2", "26200", 7462, "Windows 11 Home 25H2 (build 26200.7462)")] // Windows 11 says 10 here.
    [InlineData("Windows 10 Pro", "Professional", "21H2", "22000", 1, "Windows 11 Pro 21H2 (build 22000.1)")]
    [InlineData("Windows 10 Pro", "Professional", "22H2", "19045", 6456, "Windows 10 Pro 22H2 (build 19045.6456)")]
    [InlineData("Windows 10 Pro Education", "ProfessionalEducation", "22H2", "19045", 1, "Windows 10 Pro Education 22H2 (build 19045.1)")]
    [InlineData("Windows 10 Something", "SomethingNew", "26H2", "28000", 1, "Windows 11 SomethingNew 26H2 (build 28000.1)")]
    [InlineData("Windows Server 2025 Datacenter", "ServerDatacenter", "24H2", "26100", 32230, "Windows Server 2025 Datacenter 24H2 (build 26100.32230)")]
    public void NamesTheEditionAndVersion(string product, string edition, string version, string build, int update, string expected) =>
        Assert.Equal(expected, Windows(product, edition, version, build, update));

    [Fact]
    public void ManagesWithoutWhatIsMissing()
    {
        Assert.Equal("Windows 10 Home 1909 (build 18363.1)", Windows("Windows 10 Home", "Core", null, "18363", 1, "1909"));
        Assert.Equal("Windows 11 (build 26100)", Windows("Windows 10 Pro", null, " ", "26100", null));
        Assert.Equal("Windows 10 Pro 22H2", Windows("Windows 10 Pro", "Professional", "22H2", null, null));
        Assert.Equal("Windows", PcFacts.Windows(_ => null));
    }

    [Fact]
    public void NamesTheAntivirus()
    {
        Assert.Equal("ESET Security (on), Microsoft Defender Antivirus (off)", PcFacts.Antivirus(new (string, string?)[] { ("ESET Security", "on"), ("Microsoft Defender Antivirus", "off") }));
        Assert.Equal("Odd", PcFacts.Antivirus(new (string, string?)[] { ("Odd", null) }));
        Assert.Equal("ESET", PcFacts.Antivirus(null, new[] { "ESET" }));
        Assert.Equal("ESET", PcFacts.Antivirus(Array.Empty<(string, string?)>(), new[] { "ESET" }));
        Assert.Equal("none listed by Windows", PcFacts.Antivirus(Array.Empty<(string, string?)>()));
        Assert.Equal("not known (Windows gave no list)", PcFacts.Antivirus(null));
    }

    [Fact]
    public void CopiesEverythingThatHelps() =>
        Assert.Equal("FocusCollie 0.9.6\r\nWindows 11 Home 25H2 (build 26200.7462)\r\nAntivirus: ESET Security (on)", PcFacts.Copy("0.9.6", "Windows 11 Home 25H2 (build 26200.7462)", "ESET Security (on)"));
}
