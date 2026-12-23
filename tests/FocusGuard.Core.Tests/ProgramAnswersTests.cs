using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class ProgramAnswersTests
{
    private const string Key = "sound helper|example audio ltd";
    private static readonly ECDsa Ours = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly string PublicKey = Convert.ToBase64String(Ours.ExportSubjectPublicKeyInfo());

    private static byte[] File(string answers, string kind = "program-answers", long version = 5)
    {
        var data = Encoding.UTF8.GetBytes($$"""{"kind":"{{kind}}","version":{{version}},"answers":{{answers}}}""");
        return JsonSerializer.SerializeToUtf8Bytes(new { data, signature = Ours.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) });
    }

    private static ProgramAnswer? Answer(string answer) => ProgramAnswers.Read(File($$"""{"{{Key}}":{{answer}}}"""), PublicKey)!.For(Key);

    [Fact]
    public void SignedAnswersAreRead()
    {
        Assert.Equal(new ProgramAnswer("Keeps the sound settings.", "choose"), Answer("""{"what":"Keeps the sound settings.","suggest":"choose"}"""));
        Assert.Equal("games", Answer("""{"what":"Plays games with sound.","suggest":"times","group":"games"}""")!.Group);
        Assert.Equal("unknown", Answer("""{"suggest":"unknown"}""")!.Suggest);
    }

    [Fact]
    public void OnlyTheirOwnKeyAndKindCount()
    {
        var file = File("{}");
        Assert.NotNull(ProgramAnswers.Read(file, PublicKey));
        Assert.Null(ProgramAnswers.Read(file));
        Assert.Null(ProgramAnswers.Read(file, Updates.PublicKey));
        Assert.Null(ProgramAnswers.Read(File("{}", kind: "known-programs"), PublicKey));
        Assert.Null(ProgramAnswers.Read(File("{}", version: 0), PublicKey));
        Assert.Null(ProgramAnswers.Read(Encoding.UTF8.GetBytes("<html>"), PublicKey));
        Assert.Null(ProgramAnswers.Read(Encoding.UTF8.GetBytes("{}"), PublicKey));
        Assert.NotEqual(Updates.PublicKey, ProgramAnswers.PublicKey);
    }

    [Theory]
    [InlineData("""{"what":"Keeps the sound settings.","suggest":"open"}""")]
    [InlineData("""{"what":"Keeps the sound settings."}""")]
    [InlineData("""{"what":"Keeps the sound settings.","suggest":"times"}""")]
    [InlineData("""{"what":"Keeps the sound settings.","suggest":"times","group":"utilities"}""")]
    [InlineData("""{"what":"Keeps the sound settings.","suggest":"choose","group":"games"}""")]
    [InlineData("""{"what":"Two\nlines of text here.","suggest":"choose"}""")]
    [InlineData("""{"what":"Short","suggest":"choose"}""")]
    [InlineData("""{"suggest":"block"}""")]
    [InlineData("null")]
    public void ABadAnswerIsLeftOut(string answer) => Assert.Null(Answer(answer));

    [Fact]
    public void ADownloadedCopyIsCheckedAgain()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new Store(folder);
            Assert.Null(store.LoadProgramAnswers(PublicKey));
            store.SaveProgramAnswers(File("""{"a|b":{"suggest":"unknown"}}"""));
            Assert.NotNull(store.LoadProgramAnswers(PublicKey)!.For("a|b"));
            Assert.Null(store.LoadProgramAnswers());
        }
        finally { Directory.Delete(folder, true); }
    }

    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");

    private static Explained Explain(ProgramAnswer? answer, string path = @"C:\Program Files\Example\thing.exe", string company = "Example Audio Ltd", string details = "", bool security = false) =>
        ProgramGuide.Explain(new(path, "Thing", new ProgramFacts($"CN=\"{company}\", O=\"{company}\", C=GB", details, false), null, "", false, security), AppCategories.BuiltIn, Folders, answer);

    [Fact]
    public void AnAnswerExplainsAProgramNothingElseKnows()
    {
        Assert.False(Explain(null).Known);
        Assert.Equal(new Explained("Thing", "Keeps the sound settings.", Advice.YouChoose), Explain(new("Keeps the sound settings.", "choose")));
        Assert.Equal((Advice.SetTimes, "games"), (Explain(new("Plays games with sound.", "times", "games")) is var e ? e.Advice : default, e.GroupId));
        Assert.Equal(Advice.Block, Explain(new("Shows adverts on the screen.", "block")).Advice);
        Assert.Equal(new Explained("Thing", ProgramGuide.NotFoundOutText, Advice.YouChoose), Explain(new(null, "unknown")));
    }

    [Fact]
    public void WhatFocusGuardKnowsItselfComesFirst()
    {
        var block = new ProgramAnswer("Shows adverts on the screen.", "block");
        Assert.Equal(Advice.LeaveOpen, Explain(block, security: true).Advice);
        Assert.Contains("VPN", Explain(block, details: "Example VPN").What);
        Assert.Equal("Dolby Atmos", Explain(block, @"C:\Program Files\Dolby\Dolby DAX3\DolbyDAX2API.exe", "Dolby Laboratories, Inc.", "Dolby DAX API").Name);
    }
}
