using System.Globalization;
using System.Text.RegularExpressions;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class WordsTests
{
    public static IEnumerable<object[]> Others => Words.Languages.Where(l => l.Key != "en").Select(l => new object[] { l.Key });

    private static Dictionary<string, string> File(string language)
    {
        using var reader = new StreamReader(typeof(Words).Assembly.GetManifestResourceStream($"words.{language}.txt")!);
        return Words.Read(reader.ReadToEnd());
    }

    private static List<string> Values(string text) => Regex.Matches(text, @"\{(\d)").Select(m => m.Groups[1].Value).Distinct().Order().ToList();

    [Theory, MemberData(nameof(Others))]
    public void EveryLanguageHasTheSameTextsWithTheSameValues(string language)
    {
        var (words, german) = (File(language), File("de"));
        Assert.Equal(german.Keys.Order(StringComparer.Ordinal), words.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(words.Where(w => w.Value.Trim().Length == 0 || !Values(w.Key).SequenceEqual(Values(w.Value))).Select(w => w.Key + " = " + w.Value));
    }

    /// <summary>Each text is made as the app would, with values in it, and must come out in the language.</summary>
    [Theory, MemberData(nameof(Others))]
    public void EveryTextIsFoundAgain(string language)
    {
        var wrong = new List<string>();
        foreach (var (key, words) in File(language))
        {
            if (key.Contains("||") || Joins.Contains(key)) continue; // Two names by themselves can be one name.
            var values = Enumerable.Range(0, 6).Select(i => $"Zq{i}").ToList();
            var (english, want) = (WordList.Fill(key, values, "en"), WordList.Fill(words, values, language));
            var got = Words.In(language, english);
            if (got != want) wrong.Add($"{english}\n   got  {got}\n   want {want}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong\n" + string.Join("\n", wrong.Take(60)));
    }

    [Theory]
    [InlineData("de", "Friday 3 January", "Freitag, 3. Januar")]
    [InlineData("es", "Friday 3 January", "viernes, 3 de enero")]
    [InlineData("fr", "Fri 16:00", "ven. 16:00")]
    [InlineData("pl", "3 January", "3 stycznia")]
    [InlineData("tr", "Friday 3 January", "3 Ocak Cuma")]
    [InlineData("de", "Mon–Fri 16:00–midnight", "Mo–Fr 16:00–Mitternacht")]
    [InlineData("it", "Sat, Sun 09:00–12:00", "sab, dom 09:00–12:00")]
    [InlineData("es", "Homework times and holidays", "Horario de deberes y vacaciones")]
    [InlineData("de", "Friday and Monday", "Freitag und Montag")]
    [InlineData("de", "Command and Conquer", "Command and Conquer")]
    [InlineData("de", "Not on the allowed list. Save your work.", "Nicht auf der Liste der erlaubten. Save your work.")]
    [InlineData("fr", "Rules for apps:", "Règles des applications\u00a0:")]
    [InlineData("de", "✓ Sort the apps", "✓ Apps einsortieren")]
    [InlineData("de", "•  Sort the apps", "•  Apps einsortieren")]
    [InlineData("de", "We’ve checked the apps on this PC. 14 suggestions are ready for you to accept, and 2 apps are still unknown.", "Wir haben die Apps auf diesem PC geprüft. 14 Vorschläge warten darauf, dass du sie annimmst, und 2 Apps sind noch unbekannt.")]
    [InlineData("de", "Learning mode: 6 days left", "Kennenlernmodus: noch 6 Tage")]
    [InlineData("de", "Couldn't check: School websites, AI helpers, Homework websites.", "Nicht geprüft: Schul-Websites, KI-Helfer, Hausaufgaben-Websites.")]
    [InlineData("de", "Updated just now: Known programs, App groups. Couldn't check: School websites, AI helpers, Homework websites.", "Gerade aktualisiert: Bekannte Programme, App-Gruppen. Nicht geprüft: Schul-Websites, KI-Helfer, Hausaufgaben-Websites.")]
    [InlineData("es", "For 7 days, only what you’ve blocked or timed is closed.", "Durante 7 días solo se cierra lo que has bloqueado o tiene horario.")]
    [InlineData("de", "Otherwise it can be used at 09:00 today.", "Sonst kann es heute um 09:00 benutzt werden.")]
    [InlineData("it", "Otherwise it stays locked until 09:00 on Wednesday 30 December.", "Altrimenti resta bloccato fino a mercoledì 30 dicembre alle 09:00.")]
    [InlineData("fr", "Saturday 2 January at 09:53", "samedi 2 janvier, 09:53")]
    [InlineData("tr", "Minecraft and Steam close in 58 seconds", "Minecraft ve Steam 58 saniye sonra kapanıyor")]
    [InlineData("es", "ESET Security (on), Microsoft Defender Antivirus (off)", "ESET Security (activado), Microsoft Defender Antivirus (desactivado)")]
    [InlineData("fr", "Good morning, Sam", "Bonjour, Sam")]
    [InlineData("de", "Outside Games time.", "Außerhalb der Zeit für Spiele.")]
    [InlineData("de", "2 hours 5 minutes to go", "Noch 2 Stunden 5 Minuten")]
    [InlineData("de", "Daily limit reached: Social", "Tageslimit erreicht: Soziales")]
    [InlineData("de", "Gone with the Wind on DVD", "Gone with the Wind on DVD")]
    [InlineData("tr", "İstanbul Oyunu", "İstanbul Oyunu")] // Its first letter has no small form that stays small.
    public void DatesAreWrittenInTheLanguage(string language, string english, string want) => Assert.Equal(want, Words.In(language, english));

    private static readonly string[] Joins = { "{0} and {1}", "{0} on {1}", "on {0}", "{0} for {1}", "{0} of {1}", "{0} from {1}", "{0} to {1}" };

    [Fact]
    public void WhatAPersonWroteIsLeftAlone()
    {
        Assert.NotEqual("Games", Words.In("de", "Games"));
        Assert.Equal("Games", Words.In("de", Words.Theirs("Games")).TrimEnd('\u200B'));
        Assert.Equal("Something nobody wrote words for", Words.In("de", "Something nobody wrote words for"));
    }

    [Fact]
    public void EnglishIsNeverChanged()
    {
        Assert.Equal("Settings", Words.In("en", "Settings"));
        Assert.Equal("Settings", Words.In(null, "Settings"));
        Assert.Equal("Settings", Words.In("xx", "Settings"));
    }

    [Theory]
    [InlineData(1, "1 aplikacja")]
    [InlineData(3, "3 aplikacje")]
    [InlineData(5, "5 aplikacji")]
    [InlineData(12, "12 aplikacji")]
    [InlineData(22, "22 aplikacje")]
    public void PolishCountsInThreeWays(int count, string want) => Assert.Equal(want, WordList.Fill("{0} {0?aplikacja|aplikacje|aplikacji}", new[] { count.ToString(CultureInfo.InvariantCulture) }, "pl"));

    [Fact]
    public void FollowsWindowsUntilAParentChooses()
    {
        Assert.Equal("de", Words.Choose(null, CultureInfo.GetCultureInfo("de-AT")));
        Assert.Equal("en", Words.Choose(null, CultureInfo.GetCultureInfo("nl-NL")));
        Assert.Equal("tr", Words.Choose("tr", CultureInfo.GetCultureInfo("de-DE")));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(1000)]
    [InlineData(3900)]
    [InlineData(200_000)]
    public void LongTextsAreQuick(int length)
    {
        var words = new[] { " at ", " of ", " (", ") ", " and ", ", ", " to ", ": ", " for ", " on ", ". ", " · ", "X", "a", "3", " " };
        var random = new Random(7);
        foreach (var language in new[] { "de", "es", "fr", "it", "pl", "tr" })
        {
            Words.In(language, "Games");
            var name = new System.Text.StringBuilder();
            while (name.Length < length) name.Append(words[random.Next(words.Length)]);
            var time = System.Diagnostics.Stopwatch.StartNew();
            Words.In(language, name.ToString());
            Words.In(language, name + " was closed");
            Assert.True(time.ElapsedMilliseconds < 1000, $"{language}: {time.ElapsedMilliseconds} ms");
        }
    }

    [Fact]
    public void ALongNameStaysAsItIs()
    {
        var name = string.Join(" and ", Enumerable.Repeat("Games", 30));
        Assert.Equal($"{name} wurde geschlossen", Words.In("de", $"{name} was closed"));
    }
}
