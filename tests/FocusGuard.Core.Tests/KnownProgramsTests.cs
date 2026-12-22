using System.Security.Cryptography;
using System.Text;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class KnownProgramsTests
{
    private static byte[] List(string makers = "", string packages = "", string security = "", int version = 2, string kind = "known-programs") =>
        Encoding.UTF8.GetBytes($$"""{"kind":"{{kind}}","version":{{version}},"makers":[{{makers}}],"packages":[{{packages}}],"security":[{{security}}]}""");

    [Fact]
    public void TheBuiltInListIsSound()
    {
        var list = KnownPrograms.BuiltIn;
        Assert.Contains(list.Makers, m => m.Folder == @"NVIDIA Corporation\");
        Assert.Contains("ESET, spol. s r.o.", list.Security);
        Assert.Contains(list.Packages, p => p.Name == "Microsoft.SecHealthUI");
    }

    [Theory]
    [InlineData("app-categories")]
    [InlineData("")]
    public void AFileForSomethingElseIsRefused(string kind) =>
        Assert.Throws<InvalidDataException>(() => KnownPrograms.Parse(List(kind: kind)));

    [Fact]
    public void AnAppListForSomethingElseIsRefused() =>
        Assert.Throws<InvalidDataException>(() => AppCategories.Parse(List()));

    [Theory]
    [InlineData("""{"folder":"Example\\","companies":["Example Ltd"]}""", true)]
    [InlineData("""{"folder":"Common Files\\Example\\","companies":["Example Ltd"]}""", true)]
    [InlineData("""{"folder":"","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"Example","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"\\Example\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"..\\Users\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"Example\\..\\..\\Users\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"C:\\Games\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"Common Files\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"WindowsApps\\Example\\","companies":["Example Ltd"]}""", false)]
    [InlineData("""{"folder":"Microsoft\\","companies":["Microsoft Corporation"],"details":["Update"]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":[]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":["Ex"]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":["Example Ltd"],"details":[]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":["Example Ltd"],"details":[" e "]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":["microsoft corporation"]}""", false)]
    [InlineData("""{"folder":"Example\\","companies":["Google LLC"]}""", false)]
    [InlineData("null", false)]
    public void MakersMustBeNarrow(string maker, bool ok) => Expect(ok, List(makers: maker));

    [Theory]
    [InlineData("Microsoft.WindowsAppRuntime.", "8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.", "8wekyb3d8bbwe", false)]
    [InlineData("Example", "8wekyb3d8bbwe", false)]
    [InlineData("Example.DriverPanel", "short", false)]
    [InlineData("Example_DriverPanel", "8wekyb3d8bbwe", false)]
    public void PackagesMustBeNarrow(string name, string publisher, bool ok) =>
        Expect(ok, List(packages: $$"""{"name":"{{name}}","publisherId":"{{publisher}}"}"""));

    [Theory]
    [InlineData("Example Security Ltd", true)]
    [InlineData("Microsoft Corporation", false)]
    [InlineData("GOOGLE LLC", false)]
    [InlineData("", false)]
    [InlineData("a, b", false)]
    public void SecurityCompaniesMustBeWholeNames(string company, bool ok) => Expect(ok, List(security: $"\"{company}\""));

    private static void Expect(bool ok, byte[] list)
    {
        if (ok) KnownPrograms.Parse(list);
        else Assert.Throws<InvalidDataException>(() => KnownPrograms.Parse(list));
    }

    [Fact]
    public void AListThatIsTooBigIsRefused() =>
        Assert.Throws<InvalidDataException>(() => KnownPrograms.Parse(new byte[KnownPrograms.MaxBytes + 1]));

    [Fact]
    public void OnlyANewerListIsUsedAndAnOlderOneCannotComeBack()
    {
        var built = KnownPrograms.BuiltIn;
        KnownPrograms Get(int ahead) => KnownPrograms.Parse(List(version: built.Version + ahead));
        Assert.Same(built, KnownPrograms.Choose(null, 0));
        Assert.Same(built, KnownPrograms.Choose(Get(0), 0));
        Assert.Equal(built.Version + 2, KnownPrograms.Choose(Get(2), 0).Version);
        Assert.Equal(built.Version + 2, KnownPrograms.Choose(Get(2), built.Version + 2).Version);
        Assert.Same(built, KnownPrograms.Choose(Get(1), built.Version + 2));
    }

    [Fact]
    public void ADownloadedListAddsAntivirusButNeverTakesItAway()
    {
        var used = KnownPrograms.Choose(KnownPrograms.Parse(List(security: "\"Example Security Ltd\"", version: 1000)), 0);
        Assert.Contains("Example Security Ltd", used.Security);
        Assert.Contains("ESET, spol. s r.o.", used.Security);
    }

    [Fact]
    public void TheSavedListIsCheckedEachTimeItIsLoaded()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var folder = Directory.CreateTempSubdirectory("fg-known").FullName;
        try
        {
            var store = new Store(folder);
            Assert.Null(store.LoadDownloadedKnownPrograms(publicKey));
            var data = List(version: 7);
            store.SaveDownloadedKnownPrograms(data, key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            Assert.Equal(7, store.LoadDownloadedKnownPrograms(publicKey)?.Version);
            File.WriteAllBytes(store.KnownProgramsPath, List(version: 8));
            Assert.Null(store.LoadDownloadedKnownPrograms(publicKey));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
