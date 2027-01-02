using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>
/// FocusCollie's words in other languages. The code itself only knows English: the rules, the saved files and the messages between
/// the programs are all in English, so what is blocked never depends on a language. A text is put in the reader's language at the
/// last moment, where it is shown: on a window (Shown.cs in the tray and in Setup) or in an alert for a phone. To find the words
/// for "Outside Games time", the sentence it was made from is looked for, "Outside {0} time", and then the words for "Games".
/// Anything a language doesn't have shows in English. How to add words: docs/languages.md.
/// </summary>
public static class Words
{
    /// <summary>What can be chosen, each by its own name.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> Languages = new KeyValuePair<string, string>[]
    {
        new("en", "English"), new("de", "Deutsch"), new("es", "Español"), new("fr", "Français"), new("it", "Italiano"), new("pl", "Polski"), new("tr", "Türkçe"),
    };

    private static readonly Dictionary<string, WordList?> Lists = new();
    private static volatile WordList? _current;

    /// <summary>For the programs that draw every window (tools/TrayShots): told each text, or sentence, that stays in English.</summary>
    internal static Action<string>? LeftInEnglish { get; set; }

    /// <summary>The language words are shown in, such as "de".</summary>
    public static string Language => _current?.Language ?? "en";

    public static bool Known(string? language) => language is not null && Languages.Any(l => l.Key == language);

    /// <summary>The one to use: what the parent chose, or else the language of Windows, or else English.</summary>
    public static string Choose(string? chosen, CultureInfo windows) =>
        Known(chosen) ? chosen! : Known(windows.TwoLetterISOLanguageName) ? windows.TwoLetterISOLanguageName : "en";

    /// <summary>Shows words in this language from now on. True if that is a change.</summary>
    public static bool Use(string language)
    {
        var changed = Language != language;
        _current = Get(language);
        return changed;
    }

    /// <summary>
    /// Dates are written in English too until they are shown, whatever the language of Windows. Called once, when a program starts.
    /// </summary>
    public static void WriteEnglish() => CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureOf("en");

    public static CultureInfo CultureOf(string language) => CultureInfo.GetCultureInfo(language switch { "en" => "en-GB", "de" => "de-DE", "es" => "es-ES", "fr" => "fr-FR", "it" => "it-IT", "pl" => "pl-PL", "tr" => "tr-TR", _ => "en-GB" });

    public static string Tr(string? text) => text is null ? "" : _current is { } words ? words.Find(text) : WithoutNote(text);

    /// <summary>A text in a chosen language, for a phone that isn't in the language of this PC.</summary>
    public static string In(string? language, string text) => Get(language) is { } words ? words.Find(text) : WithoutNote(text);

    /// <summary>
    /// For something a person wrote or looked for, such as homework or a search, so that it is never taken for one of FocusCollie's
    /// own words. It gets a mark that isn't seen, which no words of ours have.
    /// </summary>
    public static string Theirs(string text) => text.Length == 0 || text[text.Length - 1] == Mark ? text : text + Mark;
    private const char Mark = '\u200B';

    /// <summary>A language may need to say one English word differently in two places. The note says which, and is never shown: "Done||button".</summary>
    internal static string WithoutNote(string text) => text.IndexOf("||", StringComparison.Ordinal) is var at && at < 0 ? text : text.Substring(0, at);

    internal static WordList? Get(string? language)
    {
        if (language is null or "en" || !Known(language)) return null;
        lock (Lists)
        {
            if (Lists.TryGetValue(language, out var list)) return list;
            try
            {
                using var stream = typeof(Words).Assembly.GetManifestResourceStream($"words.{language}.txt");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    list = new WordList(language, Read(reader.ReadToEnd()));
                }
            }
            catch (Exception ex) when (ex is IOException or FormatException or ArgumentException)
            {
                // A damaged file: English then.
            }
            return Lists[language] = list;
        }
    }

    /// <summary>A file of words: the English on one line, and under it the same in the other language after "= ". "\n" is a new line, and "#" starts a remark.</summary>
    internal static Dictionary<string, string> Read(string file)
    {
        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        string? english = null;
        foreach (var raw in file.Split('\n'))
        {
            var line = raw.TrimEnd('\r', ' ');
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("= ", StringComparison.Ordinal))
            {
                if (english is null) throw new FormatException("Words without their English: " + line);
                words.Add(english, line.Substring(2).Replace("\\n", "\n"));
                english = null;
            }
            else if (english is not null) throw new FormatException("No words for: " + english);
            else english = line.Replace("\\n", "\n");
        }
        return english is null ? words : throw new FormatException("No words for: " + english);
    }
}

/// <summary>One language's words.</summary>
public sealed class WordList
{
    private const int MostKept = 4000;
    private readonly Dictionary<string, string> _words;
    private readonly List<Sentence> _sentences;
    private readonly Dictionary<string, string> _found = new(StringComparer.Ordinal);

    /// <summary>A text with values in it, to recognise what was made from it.</summary>
    private sealed class Sentence
    {
        public string Key = "";
        public string Words = "";
        /// <summary>Its longest part without a value. A text that doesn't have that can't be this one, which is quick to see.</summary>
        public string Part = "";
        public int Letters;
        public int[] Order = Array.Empty<int>();
        public string[] Around = Array.Empty<string>();

        /// <summary>The values in a text made from this one, each as short as it can be, or null if it wasn't.</summary>
        public List<string>? Values(string text)
        {
            var (from, last) = (Around[0].Length, text.Length - Around[Around.Length - 1].Length);
            if (last <= from || !text.StartsWith(Around[0], StringComparison.Ordinal) || !text.EndsWith(Around[Around.Length - 1], StringComparison.Ordinal)) return null;
            var got = new List<string>();
            for (var i = 1; i < Around.Length - 1; i++)
            {
                if (from + 1 > last) return null;
                var at = text.IndexOf(Around[i], from + 1, last - from - 1, StringComparison.Ordinal);
                if (at < 0) return null;
                got.Add(text.Substring(from, at - from));
                from = at + Around[i].Length;
            }
            if (last <= from) return null;
            got.Add(text.Substring(from, last - from));
            return got;
        }
    }

    public string Language { get; }

    /// <summary>What was translated already, as some texts come here twice. Only kept for the programs that draw every window.</summary>
    private readonly HashSet<string> _ours = new();

    internal WordList(string language, Dictionary<string, string> words)
    {
        Language = language;
        _words = words;
        _sentences = words.Where(w => Value.IsMatch(w.Key)).Select(w =>
        {
            var english = FocusGuard.Core.Words.WithoutNote(w.Key);
            var parts = Value.Split(english);
            return new Sentence
            {
                Key = english, Words = w.Value, Around = parts, Part = parts.OrderByDescending(p => p.Length).First(), Letters = parts.Sum(p => p.Count(char.IsLetter)),
                Order = Value.Matches(english).Cast<Match>().Select(m => int.Parse(m.Value.Trim('{', '}'), CultureInfo.InvariantCulture)).ToArray(),
            };
        }).Where(s => s.Letters > 0).OrderByDescending(s => s.Letters).ThenByDescending(s => s.Key.Length).ToList();
    }

    private static readonly Regex Value = new(@"\{\d\}", RegexOptions.CultureInvariant);
    private static readonly Regex Choice = new(@"\{(\d)((?:\?|\|)[^{}]*)?\}", RegexOptions.CultureInvariant);

    /// <summary>The words for a text. Spaces at either end are kept and aren't in the files.</summary>
    private string? Lookup(string text)
    {
        if (_words.TryGetValue(text, out var words)) return words;
        var middle = text.Trim(' ', '\r', '\n');
        if (middle.Length == 0) return null;
        // "Outside its allowed time." and "Rules for apps:" are in the files without the mark.
        if (middle[middle.Length - 1] is '.' or ':' && _words.TryGetValue(middle.Substring(0, middle.Length - 1), out words))
            words += Language == "fr" && middle[middle.Length - 1] == ':' ? "\u00a0:" : middle.Substring(middle.Length - 1);
        else if (middle.Length == text.Length || !_words.TryGetValue(middle, out words)) return null;
        var start = text.IndexOf(middle, StringComparison.Ordinal);
        return text.Substring(0, start) + words + text.Substring(start + middle.Length);
    }

    public string Find(string text)
    {
        if (text.Length == 0) return text;
        lock (_found)
        {
            if (_found.TryGetValue(text, out var known)) return known;
            if (_found.Count > MostKept) _found.Clear();
        }
        _effort = new Effort();
        var words = Work(text, 0);
        if (_effort.Left < 0) words = null;
        _effort = null;
        if (FocusGuard.Core.Words.LeftInEnglish is not null) _ours.Add(words ?? "");
        if (words is null)
        {
            if (HasLetter(text) && text[text.Length - 1] != '\u200B' && !_ours.Contains(text)) FocusGuard.Core.Words.LeftInEnglish?.Invoke(text);
            words = FocusGuard.Core.Words.WithoutNote(text);
        }
        lock (_found) _found[text] = words;
        return words;
    }

    /// <summary>
    /// What one text may cost, in letters looked through. Ours need a small part of it. Past it, the text stays in English.
    /// </summary>
    private sealed class Effort
    {
        public int Left = MostEffort;
        public readonly Dictionary<(string, int), string?> Known = new();
    }
    [ThreadStatic] private static Effort? _effort;
    internal const int MostEffort = 40_000;
    /// <summary>A longer value is somebody's own text, unless it is a list.</summary>
    private const int LongestValue = 100;

    /// <summary>The text in this language, or null if it isn't one of FocusCollie's.</summary>
    private string? Work(string text, int depth)
    {
        var effort = _effort!;
        if (effort.Known.TryGetValue((text, depth), out var known)) return known;
        effort.Left -= text.Length + 20;
        return effort.Left < 0 ? null : effort.Known[(text, depth)] = WorkOut(text, depth);
    }

    private string? WorkOut(string text, int depth)
    {
        if (text.Length > 0 && text[text.Length - 1] == '\u200B') return null; // Words.Theirs
        if (Lookup(text) is { } words) return words;
        if (depth > 4 || text.Length > 4000 || !HasLetter(text)) return null;
        if (Dates(text) is { } date) return date;
        if (Times.IsMatch(text)) return InTimes.Replace(text, m => m.Value == "midnight" ? Lookup(m.Value) ?? m.Value : Dates(m.Value) ?? m.Value);
        if (text.Length > 2 && text[0] is '\u2713' or '\u25CB' && Lookup(text.Substring(2)) is { } step) return text.Substring(0, 2) + step; // "✓ Sort the apps"
        if (text.StartsWith("\u2022  ", StringComparison.Ordinal)) return Work(text.Substring(3), depth + 1) is { } point ? text.Substring(0, 3) + point : null; // "•  One of a few lines"
        if (HoursAndMinutes.Match(text) is { Success: true } wait && Work(wait.Groups[1].Value, depth + 1) is { } hours && Work(wait.Groups[2].Value, depth + 1) is { } minutes) return hours + " " + minutes;
        if (Pieces(text, " · ", depth, all: false) is { } pieces) return pieces;
        // One sentence first, then several, each by itself, then one with a full stop inside a value, such as a name.
        if (Made(text, depth, across: false) is { } one) return one;
        var several = Several(text, depth, Ends, all: false, out var found);
        if (several is not null && found) return several;
        // A sentence can start with a small letter, when it starts with a name such as "youtube.com".
        return Several(text, depth, AnyEnds, all: true, out _) ?? several ?? Made(text, depth, across: true) ?? Pieces(text, ", ", depth, all: depth == 0)
            ?? Labelled(text, depth) ?? (text[0] is >= 'A' and <= 'Z' && text.IndexOf(' ') > 0 ? Capital(text, depth) : null);
    }

    /// <summary>Some texts are made in small letters and then get a capital: "Homework times and holidays".</summary>
    private string? Capital(string text, int depth) =>
        Work(char.ToLowerInvariant(text[0]) + text.Substring(1), depth) is { Length: > 0 } words ? char.ToUpper(words[0], FocusGuard.Core.Words.CultureOf(Language)) + words.Substring(1) : null;

    /// <summary>Texts that are put together where they are shown: with a full stop after them, or as "Product: Steam" and "Good morning, Sam".</summary>
    private string? Labelled(string text, int depth)
    {
        if (text.Length > 1 && text[text.Length - 1] == '.' && text[text.Length - 2] != '.')
            return Work(text.Substring(0, text.Length - 1), depth + 1) is { } sentence ? sentence + "." : null;
        foreach (var between in new[] { ": ", ", " })
        {
            if (text.IndexOf(between, StringComparison.Ordinal) is var at && at <= 0) continue;
            var (label, rest) = (text.Substring(0, at), text.Substring(at + between.Length));
            var (first, last) = (Lookup(label), Work(rest, depth + 1));
            if (first is null && !(last is not null && Hour.IsMatch(label))) continue;
            return (first ?? label) + (Language == "fr" && between == ": " && first is not null ? "\u00a0" : "") + between + (last ?? rest);
        }
        return null;
    }
    private static readonly Regex HoursAndMinutes = new(@"^(\d+ hours?) (\d+ minutes?)$", RegexOptions.CultureInvariant);
    private static readonly Regex Hour = new(@"^\d\d:\d\d$", RegexOptions.CultureInvariant);

    private const string AnyDay = "(?:Sun|Mon|Tue|Wed|Thu|Fri|Sat)";
    /// <summary>Such as "Mon–Fri 16:00–19:30" or "Sat, Sun 09:00–midnight".</summary>
    private static readonly Regex Times = new($@"^(?:{AnyDay}(?:–|, |$| ))*(?:\d\d:\d\d–(?:\d\d:\d\d|midnight))?$", RegexOptions.CultureInvariant);
    private static readonly Regex InTimes = new($"{AnyDay}|midnight", RegexOptions.CultureInvariant);

    /// <summary>A row of short texts, or a list of names and days. <paramref name="all"/>: every one of them must be known.</summary>
    private string? Pieces(string text, string between, int depth, bool all)
    {
        if (text.IndexOf(between, StringComparison.Ordinal) < 0 || Ends.IsMatch(text)) return null;
        var end = between != ", " && text[text.Length - 1] == '.' ? "." : "";
        var parts = text.Substring(0, text.Length - end.Length).Split(new[] { between }, StringSplitOptions.None);
        var words = parts.Select(p => p.Length == 0 ? p : Work(p, depth + 1)).ToList();
        return words.All(w => string.IsNullOrEmpty(w)) || (all && words.Any(w => w is null)) ? null : string.Join(between, words.Select((w, i) => w ?? parts[i])) + end;
    }

    private static bool HasLetter(string text)
    {
        foreach (var c in text) if (char.IsLetter(c)) return true;
        return false;
    }

    private string? Made(string text, int depth, bool across)
    {
        _effort!.Left -= text.Length;
        foreach (var sentence in _sentences)
        {
            if (_effort.Left < 0) return null;
            if (text.IndexOf(sentence.Part, StringComparison.Ordinal) < 0) continue;
            if (sentence.Values(text) is not { } got) continue;
            if (!across && got.Any(g => Ends.IsMatch(g))) continue;
            // A name by itself, such as "Command and Conquer", isn't a list.
            if (depth == 0 && sentence.Key == "{0} and {1}" && got.Any(g => Work(g, 1) is null)) continue;
            // A list of names, not any sentence with "and" in it.
            if (sentence.Key is "{0} and {1}" or "{0}, {1} and {2}" && got.Any(g => char.IsLower(g[0]) && Work(g, depth + 1) is null && g.IndexOf('.') < 0)) continue;
            // "{0} on {1}" is for a day, and a few small words are only ours when there is something else of ours with them.
            if (sentence.Key is "{0} on {1}" or "on {0}" && Dates(got[got.Count - 1]) is null) continue;
            if (sentence.Key is "{0} for {1}" or "{0} of {1}" or "{0} from {1}" && !got.Any(g => !HasLetter(g) || Work(g, depth + 1) is not null)) continue;
            // "School websites, AI helpers, Homework websites" is a list, not "{0} websites".
            if (got[0].IndexOf(", ", StringComparison.Ordinal) > 0 && sentence.Key.StartsWith("{0} ", StringComparison.Ordinal) && sentence.Key.IndexOf(' ', 4) < 0) continue;
            // "25 Dec to 3 Jan", but not "ready for you to accept".
            if (sentence.Key == "{0} to {1}" && got.Any(g => HasLetter(g) && Dates(g) is null)) continue;
            // "Learning mode: 6 days left" is a name and then "6 days left".
            if (sentence.Key.StartsWith("{0} ", StringComparison.Ordinal) && got[0].IndexOf(": ", StringComparison.Ordinal) > 0 && Labelled(text, depth) is { } labelled) return labelled;
            // "in 58 seconds" is "in {0}" round "58 seconds".
            if (got[0].StartsWith("in ", StringComparison.Ordinal) && sentence.Key.StartsWith("{0} ", StringComparison.Ordinal)) continue;
            var (values, words) = (new List<string>(), sentence.Words);
            for (var i = 0; i < got.Count; i++)
            {
                while (values.Count <= sentence.Order[i]) values.Add("");
                values[sentence.Order[i]] = (got[i].Length > LongestValue && got[i].IndexOf(", ", StringComparison.Ordinal) < 0 ? null : Work(got[i], depth + 1)) ?? got[i];
                if (Day.IsMatch(got[i])) words = WithoutHour(words, sentence.Order[i], got[i] == "midnight");
            }
            return Fill(words, values, Language);
        }
        return null;
    }

    private static readonly Regex Day = new(@"^(midnight$|tomorrow|today|yesterday|(Sun|Mon|Tue|Wed|Thu|Fri|Sat)[a-z]*\b|\d{1,2} [A-Z][a-z]{2})", RegexOptions.CultureInvariant);

    /// <summary>The words are for an hour, "a las {0}", but the value is a day: "mañana 16:00". Then the words for an hour are left out.</summary>
    private string WithoutHour(string words, int value, bool midnight)
    {
        var at = "{" + value.ToString(CultureInfo.InvariantCulture) + "}";
        return Language switch
        {
            "es" => midnight ? words.Replace("las " + at, at) : words.Replace(" a las " + at, " " + at).Replace("las " + at, at),
            "it" => words.Replace("dalle " + at, "da " + at).Replace("fino alle " + at, "fino a " + at).Replace("alle " + at, midnight ? "a " + at : at),
            "fr" when !midnight => words.Replace(" à " + at, " " + at),
            "de" when !midnight => words.Replace(" um " + at, " " + at),
            "pl" when !midnight => words.Replace(" o " + at, " " + at),
            _ => words,
        };
    }

    /// <summary>Where a sentence ends and another starts.</summary>
    private static readonly Regex Ends = new(@"(?<=[.!?…”])(\s+)(?=[\p{Lu}“\d])|((?:\r?\n)+)", RegexOptions.CultureInvariant);

    private static readonly Regex AnyEnds = new(@"(?<=[.!?…”])(\s+)(?=\S)|((?:\r?\n)+)", RegexOptions.CultureInvariant);

    private string? Several(string text, int depth, Regex ends, bool all, out bool found)
    {
        var (made, left, any, every, from) = (new StringBuilder(), new List<string>(), false, true, 0);
        found = false;
        foreach (Match end in ends.Matches(text))
        {
            // Two or more sentences can be one entry, which is then used before its parts.
            Add(text.Substring(from, end.Index - from));
            made.Append(end.Value);
            from = end.Index + end.Length;
        }
        if (from == 0) return null;
        Add(text.Substring(from));
        found = every;
        if (!any || (!every && all)) return null;
        if (!every && depth == 0) foreach (var part in left) FocusGuard.Core.Words.LeftInEnglish?.Invoke(part);
        return made.ToString();

        void Add(string part)
        {
            var words = part.Length == 0 ? null : Work(part, depth + 1);
            any |= words is not null;
            every &= words is not null || part.Length == 0;
            if (words is null && HasLetter(part)) left.Add(part);
            made.Append(words ?? part);
        }
    }

    private static readonly string[] EnglishDays = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
    private static readonly string[] EnglishMonths = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
    private static readonly string[] EnglishShortMonths = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sept?", "Oct", "Nov", "Dec" };
    private static readonly Regex Date = new(
        @"^(?:(?<day>" + string.Join("|", EnglishDays) + @")|(?<ddd>Sun|Mon|Tue|Wed|Thu|Fri|Sat))?(?<c>,)?\s?(?:(?<d>\d{1,2}) (?:(?<month>" + string.Join("|", EnglishMonths) + @")|(?<mmm>" + string.Join("|", EnglishShortMonths) +
        @")))?(?<y> \d{4})?(?<t>(?: at|,)? ?\d\d:\d\d(?::\d\d)?)?$", RegexOptions.CultureInvariant);

    /// <summary>A day or a date that was written in English, such as "Friday 3 January" or "Fri 16:00".</summary>
    private string? Dates(string text)
    {
        if (text.Length > 40 || Date.Match(text) is not { Success: true } m || !(m.Groups["day"].Success || m.Groups["ddd"].Success || m.Groups["d"].Success)) return null;
        var names = FocusGuard.Core.Words.CultureOf(Language).DateTimeFormat;
        var day = m.Groups["day"].Success ? names.DayNames[Array.IndexOf(EnglishDays, m.Groups["day"].Value)]
            : m.Groups["ddd"].Success ? names.AbbreviatedDayNames[Array.FindIndex(EnglishDays, d => d.StartsWith(m.Groups["ddd"].Value, StringComparison.Ordinal))] : "";
        var date = "";
        if (m.Groups["d"].Success)
        {
            var month = m.Groups["month"].Success ? names.MonthGenitiveNames[Array.IndexOf(EnglishMonths, m.Groups["month"].Value)]
                : names.AbbreviatedMonthGenitiveNames[Array.FindIndex(EnglishShortMonths, s => s.StartsWith(m.Groups["mmm"].Value.Substring(0, 3), StringComparison.Ordinal))];
            date = m.Groups["d"].Value + Language switch { "de" => ". ", "es" when m.Groups["month"].Success => " de ", _ => " " } + month;
        }
        var comma = day.Length > 0 && date.Length > 0 && Language is "de" or "es" or "pl" && day.Length > 0 && date.Length > 0 ? ", " : day.Length > 0 && date.Length > 0 ? " " : "";
        date += m.Groups["y"].Value;
        var time = m.Groups["t"].Value.Replace(" at ", ", ");
        if (time.Length > 0 && !char.IsPunctuation(time[0])) time = " " + time.TrimStart();
        return (Language == "tr" ? date + comma + day : day + comma + date) + time;
    }

    /// <summary>
    /// Puts the values in. "{0?app|apps}" chooses by the number in {0}: one and more, or in Polish one, 2 to 4 and 5 or more.
    /// </summary>
    internal static string Fill(string words, IReadOnlyList<string> values, string language) => Choice.Replace(words, m =>
    {
        var at = m.Groups[1].Value[0] - '0';
        if (at >= values.Count) return "";
        if (!m.Groups[2].Success) return values[at];
        var forms = m.Groups[2].Value.Substring(1).Split('|');
        var number = Regex.Match(values[at], @"\d+") is { Success: true } n && long.TryParse(n.Value, out var count) ? count : 2;
        var form = number == 1 ? 0 : language == "pl" && !(number % 10 is >= 2 and <= 4 && number % 100 is not (>= 12 and <= 14)) ? 2 : 1;
        return forms[Math.Min(form, forms.Length - 1)];
    });
}
