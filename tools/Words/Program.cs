using System.Text.Json;
using System.Text.RegularExpressions;
using FocusGuard.WordsTool;

// dotnet run --project tools/Words [folder of the repository]
// Fails when the code shows a text that a language has no words for. Each text must be in Words/*.txt, or in not-shown.txt
// when nobody sees it.
var root = args.FirstOrDefault() ?? ".";
string Path_(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
static IEnumerable<string> Lines(string file) => File.ReadAllLines(file).Where(l => l.Length > 0 && l[0] != '#');
static HashSet<string> English(string file) => Lines(file).Where(l => !l.StartsWith("= ", StringComparison.Ordinal)).Select(l => l.Split("||")[0].Trim()).ToHashSet();

// Names of files, settings and keys aren't words. A single word in small letters is nearly always one of those, so that one isn't checked.
var IsLog = new Regex("^_?log", RegexOptions.IgnoreCase);
static bool MayBeWords(string text)
{
    var words = Regex.Replace(text, @"\{\d\}", "").Trim();
    return Regex.IsMatch(words, "[A-Za-z]{2}") && (words.Contains(' ') || Regex.IsMatch(words, @"^[A-Z][a-z]+[.…!?:]?$")) && !Regex.IsMatch(words, @"[\\<>=^$*|]|/[a-z]");
}

// A part of a row, "a · b · c", is looked for by itself, so its values start at {0} too.
static string FromZero(string part)
{
    var at = 0;
    return Regex.Replace(part, @"\{\d\}", _ => $"{{{at++}}}");
}

var notShown = Lines(Path_("tools", "Words", "not-shown.txt")).Select(l => l.Trim()).ToHashSet();
var missing = 0;
foreach (var (words, folders) in new[] { ("FocusGuard.Core", new[] { "FocusGuard.Core", "FocusGuard.Service", "FocusGuard.Tray" }), ("FocusGuard.Setup", new[] { "FocusGuard.Setup" }) })
{
    var files = Directory.GetFiles(Path_("src", words, "Words"), "*.txt").ToDictionary(f => Path.GetFileNameWithoutExtension(f), English);
    foreach (var text in Texts.In(folders.Select(f => Path_("src", f)).ToList()).Where(t => t.Where is not ("attribute" or "pattern" or "compared") && !IsLog.IsMatch(t.Where) && MayBeWords(t.Key)).Where(t => t.File != "Words.cs").SelectMany(t => (" " + t.Key + " ").Split(" · ") is { Length: > 1 } parts ? parts.Select(p => t with { Key = FromZero(p.Trim().TrimEnd('.')) }).Where(p => MayBeWords(p.Key)) : new[] { t })
                 .GroupBy(t => t.Key.Trim().Replace("\n", "\\n").Replace("\0", "\\0")))
    {
        if (notShown.Contains(text.Key)) continue;
        var without = files.Where(f => !f.Value.Contains(text.Key)).Select(f => f.Key).Order().ToList();
        if (without.Count == 0) continue;
        missing++;
        Console.WriteLine($"{text.First().File}:{text.First().Line}: no words in {string.Join(", ", without)} for: {text.Key}");
    }
}

// What the app says about programs it knows is in the list of programs, sentence by sentence.
var about = Directory.GetFiles(Path_("src", "FocusGuard.Core", "Words"), "*.txt").ToDictionary(f => Path.GetFileNameWithoutExtension(f), English);
using var known = JsonDocument.Parse(File.ReadAllText(Path_("src", "FocusGuard.Core", "known-programs.json")));
foreach (var sentence in known.RootElement.GetProperty("guide").EnumerateArray().SelectMany(p => new[] { "what", "why", "after" }.Where(n => p.TryGetProperty(n, out _)).Select(n => p.GetProperty(n).GetString()!))
             .SelectMany(t => Regex.Split(t, @"(?<=[.!?])\s+(?=[A-Z])")).Distinct())
{
    var without = about.Where(f => !f.Value.Contains(sentence) && !f.Value.Contains(sentence.TrimEnd('.'))).Select(f => f.Key).Order().ToList();
    if (without.Count == 0) continue;
    missing++;
    Console.WriteLine($"known-programs.json: no words in {string.Join(", ", without)} for: {sentence}");
}
Console.WriteLine(missing == 0 ? "Every text has its words in every language." : $"{missing} texts have no words. Add them to Words/*.txt, or to tools/Words/not-shown.txt if nobody sees them (docs/languages.md).");
return missing == 0 ? 0 : 1;
