using System.Globalization;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>What a parent chose about the list of homework on the child's page. Off until a parent turns it on.</summary>
public sealed record HomeworkListSettings
{
    public bool On { get; init; }
    public List<HomeworkSource> Sources { get; init; } = new();
    /// <summary>The children who share this account. Empty while there is only one, who needs no name.</summary>
    public List<HomeworkChild> Children { get; init; } = new();
}

/// <summary>One of the children who share the account. The blocking rules are the same for all of them.</summary>
public sealed record HomeworkChild
{
    /// <summary>Empty for the first one, whose homework was there before there were names.</summary>
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>A homework website a parent added.</summary>
public sealed record HomeworkSource
{
    public string Id { get; init; } = "";
    /// <summary>Whose it is: a <see cref="HomeworkChild.Id"/>.</summary>
    public string Child { get => _child; init => _child = value ?? ""; }
    private readonly string _child = "";
    /// <summary>What its homework is kept under: each child has their own from the same website.</summary>
    [JsonIgnore] public string Key => Child.Length == 0 ? Id : $"{Child}.{Id}";
    /// <summary>
    /// New each time the website is added, and the name of the folder its sign-in is kept in. The tray deletes every folder
    /// that isn't in use, so a sign-in never outlives the parent's choice.
    /// </summary>
    public string Stamp { get; init; } = "";
    /// <summary>"read", "reminder" or "link", as it was when the parent agreed to it.</summary>
    public string Kind { get; init; } = "";
    /// <summary>For a reminder: the day the homework is due.</summary>
    public DayOfWeek? Day { get; init; }
    /// <summary>The addresses the parent agreed to. When a newer list needs others, nothing opens until they agree again.</summary>
    public List<string> Addresses { get; init; } = new();

    /// <summary>The website is used as the parent agreed to, or for less.</summary>
    public bool Agrees(HomeworkProvider provider) => Kind == provider.Kind && !provider.AllAddresses().Except(Addresses).Any();
}

public sealed record HomeworkTask
{
    /// <summary>Within its source.</summary>
    public string Key { get; init; } = "";
    /// <summary>The <see cref="HomeworkSource.Key"/> it came from. Null when it was typed in.</summary>
    public string? Source { get; init; }
    /// <summary>Who typed it in.</summary>
    public string Child { get => _child; init => _child = value ?? ""; }
    private readonly string _child = ""; // Any program can send one without it.
    public string Subject { get; init; } = "";
    public string Title { get; init; } = "";
    public DateOnly? Due { get; init; }
}

/// <summary>The homework itself. It is in a file of its own, never leaves the PC, and goes when the list is turned off.</summary>
public sealed record HomeworkBook
{
    public List<HomeworkTask> Tasks { get; init; } = new();
    /// <summary>What the child ticked, and when, by <see cref="HomeworkRow.Id"/>.</summary>
    public Dictionary<string, DateTimeOffset> Done { get; init; } = new();
    /// <summary>When each website was last read.</summary>
    public Dictionary<string, DateTimeOffset> CheckedAt { get; init; } = new();
    /// <summary>Why the last try didn't work, for websites where it didn't.</summary>
    public Dictionary<string, HomeworkProblem> Problems { get; init; } = new();
    /// <summary>The lessons from each website that has them.</summary>
    public Dictionary<string, LessonBook> Lessons { get; init; } = new();
}

public enum HomeworkProblem { SignIn, NotRead }

/// <summary>What the tray found on a homework website.</summary>
public sealed record HomeworkFound
{
    public string Source { get; init; } = "";
    public string Stamp { get; init; } = "";
    /// <summary>Set instead of <see cref="Tasks"/> when the website couldn't be read.</summary>
    public HomeworkProblem? Problem { get; init; }
    /// <summary>With a problem: the website it stopped at. Only for the service's log.</summary>
    public string? StoppedAt { get; init; }
    public List<HomeworkTask> Tasks { get; init; } = new();
    /// <summary>Null when they weren't read this time. The ones from before stay.</summary>
    public List<SchoolDay>? Lessons { get; init; }
}

/// <summary>What the tray is doing about a website that the child just did something about.</summary>
public enum HomeworkStep
{
    None,
    /// <summary>They signed in, and the homework is being read.</summary>
    SignedIn,
    /// <summary>They pressed Try again.</summary>
    Checking,
    /// <summary>They signed in, and the website asked again when the homework was to be read.</summary>
    AskedAgain,
}

/// <summary>One line of the list, in the words the child sees.</summary>
public sealed record HomeworkRow
{
    public string Id { get; init; } = "";
    public string Child { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>"Due tomorrow". Null when it has no date.</summary>
    public string? Due { get; init; }
    /// <summary>Today or tomorrow.</summary>
    public bool Soon { get; init; }
    /// <summary>Its day has gone by.</summary>
    public bool Late { get; init; }
    public string From { get; init; } = "";
    /// <summary>The website to open it on.</summary>
    public string? Source { get; init; }
    /// <summary>The child ticks it here. Homework read from a website is ticked on that website.</summary>
    public bool CanTick { get; init; }
    public bool Done { get; init; }
    /// <summary>Not homework, but a website to look on as well.</summary>
    public bool Link { get; init; }
}

/// <summary>A website in use, for the tray to read or open.</summary>
public sealed record HomeworkSourceInfo
{
    public HomeworkProvider Provider { get; init; } = new();
    public string Child { get; init; } = "";
    public string Stamp { get; init; } = "";
    public DayOfWeek? Day { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
    /// <summary>When its lessons were last read.</summary>
    public DateTimeOffset? LessonsAt { get; init; }
    public HomeworkProblem? Problem { get; init; }
    /// <summary>It has an address or a use that a parent hasn't agreed to, so nothing of it opens.</summary>
    public bool ParentNeeded { get; init; }
}

/// <summary>The "Homework to do" card on the child's page. There is none while the list is off.</summary>
public sealed record HomeworkCard
{
    public List<HomeworkRow> Rows { get; init; } = new();
    public List<HomeworkSourceInfo> Sources { get; init; } = new();
    /// <summary>One for each website that has them.</summary>
    public List<LessonsCard> Lessons { get; init; } = new();
    /// <summary>Empty while there is only one child.</summary>
    public List<HomeworkChild> Children { get; init; } = new();

    /// <summary>The one child left after others were removed, who isn't always the first there was. Null when they never had a name.</summary>
    public HomeworkChild? OnlyChild { get; init; }

    /// <summary>Only what is this child's.</summary>
    public HomeworkCard For(string child) => this with { Rows = Rows.Where(r => r.Child == child).ToList(), Sources = Sources.Where(s => s.Child == child).ToList(), Lessons = Lessons.Where(l => l.Child == child).ToList() };

    [JsonIgnore] public IEnumerable<HomeworkSourceInfo> Read => Sources.Where(s => s.Provider.IsRead);
}

/// <summary>The list of homework on the child's page.</summary>
public static class ChildHomework
{
    public const int MaxSubject = 40, MaxTitle = 160, MostTyped = 60, MostRead = 100, MostChildren = 6, MaxChildName = 20;
    /// <summary>Ticked homework that is remembered. Older than these goes first.</summary>
    private const int MostDone = 100;
    /// <summary>What the child ticked stays on the list, with a way back, until the day is over, and is remembered this long.</summary>
    private static readonly TimeSpan KeepDone = TimeSpan.FromDays(21);
    /// <summary>How many days late homework stays on the list, so that old homework doesn't pile up.</summary>
    public const int ShowLate = 7;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    // ---------- What a parent chooses ----------

    public const string TurnOffQuestion = "Turn off the homework list? Everything on it is deleted from this PC, including homework your child typed in, and FocusCollie signs out of the school’s websites. The homework on those websites stays.";

    public static LimiterConfig SetOn(LimiterConfig config, bool on) =>
        config with { HomeworkList = on ? (config.HomeworkList ?? new()) with { On = true } : null };

    /// <summary>Adds a website, changes its day, or agrees to its new address.</summary>
    public static LimiterConfig AddSource(LimiterConfig config, HomeworkProviders providers, string? id, DayOfWeek? day, string child = "")
    {
        if (config.HomeworkList is not { On: true } list) throw new ArgumentException("Turn the homework list on first.");
        if (!HasChild(list, child)) throw new ArgumentException(NoChild);
        var provider = providers.Find(id) ?? throw new ArgumentException("FocusCollie doesn’t know that website.");
        if (provider.IsReminder && (day is not { } chosen || !Enum.IsDefined(chosen))) throw new ArgumentException("Choose the day it is due.");
        var before = list.Sources.FirstOrDefault(s => s.Id == id && s.Child == child);
        var source = new HomeworkSource
        {
            Id = provider.Id, Child = child, Kind = provider.Kind, Stamp = before?.Stamp ?? Guid.NewGuid().ToString("N"), Day = provider.IsReminder ? day : null, Addresses = provider.AllAddresses(),
        };
        return config with { HomeworkList = list with { Sources = list.Sources.Where(s => s != before).Append(source).ToList() } };
    }

    public static LimiterConfig RemoveSource(LimiterConfig config, string? id, string child = "")
    {
        if (config.HomeworkList is not { } list || list.Sources.FirstOrDefault(s => s.Id == id && s.Child == child) is not { } source) throw new ArgumentException("That is no longer on the list.");
        return config with { HomeworkList = list with { Sources = list.Sources.Where(s => s != source).ToList() } };
    }

    private const string NoChild = "That child is no longer on the list.";
    private static bool HasChild(HomeworkListSettings list, string child) => list.Children.Count == 0 ? child.Length == 0 : list.Children.Any(c => c.Id == child);

    /// <summary>Adds another child, or changes a name.</summary>
    /// <param name="id">Null for another child.</param>
    /// <param name="first">With the second child: the name of the one whose homework is there already.</param>
    public static LimiterConfig SetChild(LimiterConfig config, string? id, string? name, string? first)
    {
        if (config.HomeworkList is not { On: true } list) throw new ArgumentException("Turn the homework list on first.");
        var children = list.Children.ToList();
        if (id is not null)
        {
            var at = children.FindIndex(c => c.Id == id);
            if (at < 0) throw new ArgumentException(NoChild);
            children[at] = children[at] with { Name = Clean(name, int.MaxValue) };
        }
        else
        {
            if (children.Count >= MostChildren) throw new ArgumentException($"The list is for up to {MostChildren} children.");
            if (children.Count == 0) children.Add(new HomeworkChild { Name = Clean(first, int.MaxValue) });
            children.Add(new HomeworkChild { Id = Guid.NewGuid().ToString("N")[..8], Name = Clean(name, int.MaxValue) });
        }
        if (children.Any(c => c.Name.Length == 0)) throw new ArgumentException("Type a name for each child.");
        if (children.Any(c => c.Name.Length > MaxChildName)) throw new ArgumentException($"Use up to {MaxChildName} letters for a name.");
        if (children.DistinctBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Count() != children.Count) throw new ArgumentException("Two children can’t have the same name here.");
        return config with { HomeworkList = list with { Children = children } };
    }

    public static string RemoveChildQuestion(HomeworkChild child) =>
        $"Remove {child.Name} from the homework list? Their homework is deleted from this PC, including what they typed in, and FocusCollie signs out of their school’s websites. The homework on those websites stays.";

    public static LimiterConfig RemoveChild(LimiterConfig config, string? id)
    {
        if (config.HomeworkList is not { } list || list.Children.All(c => c.Id != id)) throw new ArgumentException(NoChild);
        if (list.Children.Count == 1) throw new ArgumentException("This is the only child left. Turn the homework list off instead.");
        return config with { HomeworkList = list with { Children = list.Children.Where(c => c.Id != id).ToList(), Sources = list.Sources.Where(s => s.Child != id).ToList() } };
    }

    /// <summary>The stamps of the websites whose homework is read, for which the tray may show web pages.</summary>
    public static List<string> ReadStamps(LimiterConfig config, HomeworkProviders providers) =>
        config.HomeworkList is { On: true } list ? list.Sources.Where(s => providers.Find(s.Id) is { IsRead: true } p && s.Agrees(p)).Select(s => s.Stamp).ToList() : new();

    /// <summary>
    /// Whether a WebView2 was started the way the tray starts one: with a sign-in folder that is in use, and without
    /// switches that would let it show something else.
    /// </summary>
    /// <param name="words">The parts of its command line, as Windows splits them. The first is the program.</param>
    public static bool IsOwnBrowser(IReadOnlyList<string>? words, IReadOnlyCollection<string> stamps) =>
        OwnFolder(words) is { } path && stamps.Any(s => s.Length > 0 && path.EndsWith($@"\AppData\Local\FocusGuard\Homework\{s}\EBWebView", StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder a WebView2 keeps its files in, or null when it was given a switch that FocusGuard's own never have.</summary>
    /// <param name="alsoFine">Lets through a switch, by its name and value, that would otherwise not be one of FocusGuard's.</param>
    internal static string? OwnFolder(IReadOnlyList<string>? words, Func<string, string, bool>? alsoFine = null)
    {
        string? path = null;
        foreach (var word in (words ?? Array.Empty<string>()).Skip(1).Select(w => w.Trim()))
        {
            // A switch can start in three ways, and they mean the same.
            var start = new[] { "--", "-", "/" }.FirstOrDefault(p => word.StartsWith(p, StringComparison.Ordinal));
            if (start is null || word.Length == start.Length) return null; // An address or a file, or the end of the switches.
            var (name, value) = word[start.Length..].Split('=', 2) is [var n, var v] ? (n, v) : (word[start.Length..], "");
            if (NotOurs.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) && alsoFine?.Invoke(name, value) != true) return null;
            if (!name.Equals("user-data-dir", StringComparison.OrdinalIgnoreCase)) continue;
            if (path is not null) return null;
            path = value.Replace('/', '\\').TrimEnd('\\');
        }
        return path?.Contains("..") == false ? path : null;
    }

    private static readonly string[] NotOurs =
    {
        "remote-debugging", "load-extension", "disable-extensions-except", "proxy", "host-resolver-rules", "host-rules", "disable-web-security",
        "browser-subprocess-path", "renderer-cmd-prefix", "utility-cmd-prefix", "gpu-launcher", "single-argument",
    };

    /// <summary>Forgets what came from websites that aren't in use any more, and from children who aren't on the list.</summary>
    public static HomeworkBook Keep(HomeworkBook book, LimiterConfig config)
    {
        var ids = (config.HomeworkList?.Sources ?? new()).Select(s => s.Key).ToHashSet();
        var gone = book.Tasks.Where(t => t.Source is null && config.HomeworkList is { } list && !HasChild(list, t.Child)).Select(t => t.Key).ToHashSet();
        return book with
        {
            Tasks = book.Tasks.Where(t => t.Source is null ? !gone.Contains(t.Key) : ids.Contains(t.Source)).ToList(),
            Done = book.Done.Where(d => !gone.Contains(d.Key)).Where(d => SourceOf(d.Key) is not { } source || ids.Contains(source)).ToDictionary(),
            CheckedAt = book.CheckedAt.Where(c => ids.Contains(c.Key)).ToDictionary(),
            Problems = book.Problems.Where(p => ids.Contains(p.Key)).ToDictionary(),
            Lessons = book.Lessons.Where(l => ids.Contains(l.Key)).ToDictionary(),
        };
    }

    // ---------- What the child and the tray do ----------

    /// <summary>Homework the child typed in.</summary>
    public static HomeworkBook Add(HomeworkBook book, LimiterConfig config, HomeworkTask typed, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (config.HomeworkList is not { On: true } list || !HasChild(list, typed.Child)) throw new ArgumentException(NoChild);
        var today = Today(now, zone);
        book = Prune(book, now, today);
        var (subject, title) = (Clean(typed.Subject, int.MaxValue), Clean(typed.Title, int.MaxValue));
        if (subject.Length == 0) throw new ArgumentException("Type the subject.");
        if (subject.Length > MaxSubject) throw new ArgumentException($"Use up to {MaxSubject} letters for the subject.");
        if (title.Length > MaxTitle) throw new ArgumentException($"Use up to {MaxTitle} letters for what to do.");
        if (typed.Due is { } due && (due < today || due > today.AddYears(1))) throw new ArgumentException("Choose a day from today to a year from now.");
        if (book.Tasks.Count(t => t.Source is null && t.Child == typed.Child && !book.Done.ContainsKey(t.Key)) >= MostTyped) throw new ArgumentException("The list is full. Tick what is done first.");
        return book with { Tasks = book.Tasks.Append(new HomeworkTask { Key = Guid.NewGuid().ToString("N")[..12], Child = typed.Child, Subject = subject, Title = title, Due = typed.Due }).ToList() };
    }

    /// <summary>The child ticks a line, or takes the tick back.</summary>
    public static HomeworkBook Tick(HomeworkBook book, LimiterConfig config, HomeworkProviders providers, string? id, bool done, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (Card(config, book, providers, now, zone)?.Rows.FirstOrDefault(r => r.Id == id) is not { CanTick: true } row) throw new ArgumentException("That is no longer on the list.");
        var ticks = new Dictionary<string, DateTimeOffset>(book.Done);
        if (done) ticks[row.Id] = now;
        else ticks.Remove(row.Id);
        return Prune(book with { Done = ticks }, now, Today(now, zone));
    }

    /// <summary>
    /// Takes in what the tray read. Any program the child runs can send this, so it is only ever text for this list, cut to
    /// length. A try that failed leaves the older homework on the list.
    /// </summary>
    public static HomeworkBook Take(HomeworkBook book, LimiterConfig config, HomeworkProviders providers, HomeworkFound found, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (config.HomeworkList is not { On: true } list || list.Sources.FirstOrDefault(s => s.Id == found.Source && s.Stamp == found.Stamp) is not { } source
            || providers.Find(source.Id) is not { IsRead: true } provider) throw new ArgumentException("That website isn’t in use.");
        var problems = new Dictionary<string, HomeworkProblem>(book.Problems);
        if (found.Problem is { } problem)
        {
            problems[source.Key] = problem;
            return book with { Problems = problems };
        }
        problems.Remove(source.Key);
        if (found.Tasks is not { Count: <= MostRead })
        {
            problems[source.Key] = HomeworkProblem.NotRead; // Part of a list would look like all of it.
            return book with { Problems = problems };
        }
        var tasks = found.Tasks.Where(t => t is not null)
            .Select(t => new HomeworkTask { Key = Clean(t.Key, 40), Source = source.Key, Subject = Clean(t.Subject, MaxSubject), Title = Clean(t.Title, MaxTitle), Due = t.Due })
            .Where(t => t.Key.Length > 0 && t.Subject.Length + t.Title.Length > 0).DistinctBy(t => t.Key).ToList();
        var lessons = new Dictionary<string, LessonBook>(book.Lessons);
        if (found.Lessons is { } days && provider.Reading?.Lessons is not null && SchoolLessons.Take(book.Lessons.GetValueOrDefault(source.Key), days, now, Today(now, zone)) is { } taken) lessons[source.Key] = taken;
        return book with
        {
            Lessons = lessons,
            Tasks = book.Tasks.Where(t => t.Source != source.Key).Concat(tasks).ToList(), Problems = problems,
            CheckedAt = new Dictionary<string, DateTimeOffset>(book.CheckedAt) { [source.Key] = now },
        };
    }

    // ---------- What the child sees ----------

    /// <summary>Null while the list is off.</summary>
    public static HomeworkCard? Card(LimiterConfig config, HomeworkBook book, HomeworkProviders providers, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (config.HomeworkList is not { On: true } list) return null;
        var today = Today(now, zone);
        var sources = list.Sources.Select(s => (Source: s, Provider: providers.Find(s.Id))).Where(s => s.Provider is not null).Select(s => new HomeworkSourceInfo
        {
            Provider = s.Provider!, Child = s.Source.Child, Stamp = s.Source.Stamp, Day = s.Source.Day,
            CheckedAt = book.CheckedAt.TryGetValue(s.Source.Key, out var at) ? at : null,
            LessonsAt = book.Lessons.GetValueOrDefault(s.Source.Key)?.ReadAt,
            Problem = !s.Provider!.IsRead ? null : book.Problems.TryGetValue(s.Source.Key, out var problem) ? problem : book.CheckedAt.ContainsKey(s.Source.Key) ? null : HomeworkProblem.SignIn,
            ParentNeeded = !s.Source.Agrees(s.Provider),
        }).ToList();

        var rows = new List<(DateOnly? Due, HomeworkRow Row)>();
        void AddRow(string id, string child, string subject, string title, DateOnly? due, string from, string? source, bool canTick)
        {
            var ticked = canTick && book.Done.TryGetValue(id, out var when) ? when : (DateTimeOffset?)null;
            if (ticked is { } day && Today(day, zone) != today) return; // Ticked on an earlier day.
            if (TooOld(due, today)) return;
            rows.Add((due, new HomeworkRow
            {
                Id = id, Child = child, Subject = subject, Title = title, Due = due is { } d ? DueText(d, today) : null, Soon = due is { } s && s >= today && s <= today.AddDays(1), Late = due < today, From = from, Source = source, CanTick = canTick, Done = ticked is not null,
            }));
        }

        foreach (var task in book.Tasks)
        {
            if (task.Source is null) AddRow(task.Key, task.Child, task.Subject, task.Title, task.Due, "Added by you", null, true);
            else if (sources.FirstOrDefault(s => KeyOf(s) == task.Source) is { } from)
                // Late there can also mean handed in but never ticked, so it says which it is known to be.
                AddRow($"{task.Source}|{task.Key}", from.Child, task.Subject, task.Title, task.Due, task.Due < today ? $"Not ticked on {from.Provider.Name}" : from.Provider.Name, from.ParentNeeded ? null : from.Provider.Id, false);
        }
        foreach (var source in sources)
        {
            if (!source.Provider.IsReminder || source.Day is not { } day || source.ParentNeeded) continue;
            // The next one that isn't in the holidays, as far as the longest holiday.
            var due = today.AddDays(((int)day - (int)today.DayOfWeek + 7) % 7);
            for (var week = 0; week < 11 && SpecialDays.On(config, due) is not null; week++) due = due.AddDays(7);
            if (due > today.AddDays(6)) continue; // School is out, so there is nothing to remind of yet.
            AddRow($"{KeyOf(source)}|{due:yyyy-MM-dd}", source.Child, source.Provider.Subject ?? source.Provider.Name, source.Provider.Name, due, $"Every {English.DateTimeFormat.GetDayName(day)}", source.ParentNeeded ? null : source.Provider.Id, true);
        }
        // Homework there can't be seen from here, so the line stays: the rest of the list isn't all of it.
        var links = sources.Where(s => s.Provider.IsLink && !s.ParentNeeded).Select(s => new HomeworkRow { Id = $"{KeyOf(s)}|open", Child = s.Child, Subject = s.Provider.Name, Title = LinkText, Due = "Look here too", Link = true, Source = s.Provider.Id });
        return new HomeworkCard
        {
            // Before the first good look at the website, the card above says what to do.
            Lessons = sources.Where(s => !s.ParentNeeded && s.CheckedAt is not null && s.Provider.Reading?.Lessons is not null)
                .Select(s => SchoolLessons.Card(s.Child, s.Provider.Name, book.Lessons.GetValueOrDefault(KeyOf(s)), Local(now, zone), t => Local(t, zone))).ToList(),
            Sources = sources, Children = list.Children.Count > 1 ? list.Children : new(), OnlyChild = list.Children.Count == 1 ? list.Children[0] : null,
            // What can still be in on time comes before what is late.
            Rows = rows.OrderBy(r => r.Row.Done).ThenBy(r => r.Row.Soon ? 0 : r.Row.Late ? 1 : 2).ThenBy(r => r.Due ?? DateOnly.MaxValue).ThenBy(r => r.Row.Subject, StringComparer.CurrentCultureIgnoreCase).Select(r => r.Row).Concat(links).ToList(),
        };
    }

    public const string LinkText = "Open it to see what’s due";

    /// <summary>"Due today", "Due Wednesday", "Due 4 January", or "Late: due Monday".</summary>
    public static string DueText(DateOnly due, DateOnly today)
    {
        var days = due.DayNumber - today.DayNumber;
        var date = due.ToString(due.Year == today.Year || Math.Abs(days) < 180 ? "d MMMM" : "d MMMM yyyy", English);
        return days switch
        {
            0 => "Due today",
            1 => "Due tomorrow",
            > 1 and < 7 => $"Due {due.ToString("dddd", English)}",
            > 0 => $"Due {date}",
            -1 => "Late: due yesterday",
            > -7 => $"Late: due {due.ToString("dddd", English)}",
            _ => $"Late: due {due.ToString("d MMM", English)}",
        };
    }

    /// <summary>"Checked today at 17:05", for the website checked longest ago. Null when none has been.</summary>
    public static string? CheckedText(HomeworkCard card, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (card.Read.Select(s => s.CheckedAt).OfType<DateTimeOffset>().Order().Cast<DateTimeOffset?>().FirstOrDefault() is not { } at) return null;
        var local = TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);
        var day = Today(now, zone).DayNumber - DateOnly.FromDateTime(local.DateTime).DayNumber;
        return $"Checked {(day <= 0 ? "today" : day == 1 ? "yesterday" : local.ToString("d MMMM", English))} at {local.ToString("HH:mm", English)}";
    }

    /// <summary>How reading a website is going, for the parent.</summary>
    public static string StateText(HomeworkSourceInfo source, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var at = CheckedText(new HomeworkCard { Sources = { source } }, now, zone);
        return source.Problem switch
        {
            HomeworkProblem.SignIn => at is null ? "Not signed in yet." : $"Needs signing in to again. {at}.",
            HomeworkProblem.NotRead => $"It couldn’t be read just now. FocusCollie tries again by itself.{(at is null ? "" : $" {at}.")}",
            _ => at is null ? "Not checked yet." : $"Working. {at}.",
        };
    }

    /// <summary>What still has to happen before a child's homework shows, for the parent. Null when there is nothing.</summary>
    /// <param name="name">Null when the child has no name here, because there is only one.</param>
    /// <returns>The words, and whether it is done on the child's own page.</returns>
    public static (string Text, bool OnTheirPage)? NextStep(HomeworkCard card, string child, string? name)
    {
        var mine = card.Sources.Where(s => s.Child == child).ToList();
        if (mine.Count == 0) return name is null ? null : ($"{name} has no websites yet. Next, add the ones their school uses.", false);
        if (mine.FirstOrDefault(s => s.Provider.IsRead && !s.ParentNeeded && (s.Problem == HomeworkProblem.SignIn || s is { CheckedAt: null, Problem: null })) is not { } source) return null;
        return source.CheckedAt is null
            ? ($"Next, {name ?? "your child"} signs in to {source.Provider.Name} on their own page.", true)
            : ($"{source.Provider.Name} needs {name ?? "your child"} to sign in again, on their own page.", true);
    }

    /// <summary>What the bar on the card says about a website that couldn't be read. It never suggests there is no homework.</summary>
    /// <param name="step">What is happening after something the child did. It goes before how the last try went.</param>
    public static string? ProblemText(HomeworkSourceInfo source, HomeworkStep step = HomeworkStep.None)
    {
        var name = source.Provider.Name;
        if (source.ParentNeeded) return $"{name} has changed. A parent can allow it again under Homework in the Parent panel.";
        if (step == HomeworkStep.SignedIn) return $"You’re signed in. Getting your homework from {name} now, which can take a minute.";
        if (step == HomeworkStep.Checking) return $"Checking {name} for your homework, which can take a minute.";
        return source switch
        {
            { Problem: HomeworkProblem.SignIn } when step == HomeworkStep.AskedAgain => $"You signed in, but {name} asked again when FocusCollie went to get your homework. Try once more, and tell a parent if it keeps happening.",
            { Problem: HomeworkProblem.NotRead, CheckedAt: null } => $"FocusCollie couldn’t get your homework from {name} yet. It tries again by itself, or you can press Try again.",
            { Problem: HomeworkProblem.SignIn, CheckedAt: null } => $"Sign in to {name} to see your homework {(source.Provider.Reading?.Lessons is null ? "" : "and lessons ")}from there.",
            { Problem: HomeworkProblem.SignIn } => $"{name} needs you to sign in again. There may be newer homework that isn’t on this list yet.",
            { Problem: HomeworkProblem.NotRead } => $"{name} couldn’t be checked. There may be newer homework that isn’t on this list yet.",
            _ => null,
        };
    }

    /// <summary>
    /// Reads the rows the tray took from the page. Null when any of them isn't as expected, because half a list would look
    /// like all of it. What is too long past is left out: a website can keep that for the whole school year.
    /// </summary>
    public static List<HomeworkTask>? FromPage(HomeworkProvider provider, IEnumerable<HomeworkPageRow> rows, DateOnly today)
    {
        var found = new List<HomeworkTask>();
        foreach (var row in rows)
        {
            if (row.Done) continue;
            // Both, because "Sep" is "Sept" in British English.
            var (text, format) = (Clean(row.Due, 60), provider.Reading!.DueFormat);
            if (!DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) && !DateOnly.TryParseExact(text, format, English, DateTimeStyles.None, out due)) return null;
            if (TooOld(due, today)) continue;
            if (Clean(row.Key, 40).Length == 0 || Clean(row.Title, MaxTitle).Length == 0) return null;
            found.Add(new HomeworkTask { Key = Clean(row.Key, 40), Subject = Clean(row.Subject, MaxSubject), Title = Clean(row.Title, MaxTitle), Due = due });
        }
        return found;
    }

    private static bool TooOld(DateOnly? due, DateOnly today) => due < today.AddDays(-ShowLate);

    private static HomeworkBook Prune(HomeworkBook book, DateTimeOffset now, DateOnly today)
    {
        // Counted for each child, so one who ticks a lot doesn't bring back what another has done.
        var typed = book.Tasks.Where(t => t.Source is null).ToDictionary(t => t.Key, t => t.Child);
        string Whose(string id) => SourceOf(id) is { } source ? source.Split('.') is [var child, _] ? child : "" : typed.GetValueOrDefault(id, "");
        var old = book.Done.GroupBy(d => Whose(d.Key)).SelectMany(g => g.OrderByDescending(d => d.Value).Where((d, i) => i >= MostDone || d.Value < now - KeepDone)).Select(d => d.Key).ToHashSet();
        return book with { Done = book.Done.Where(d => !old.Contains(d.Key)).ToDictionary(), Tasks = book.Tasks.Where(t => t.Source is not null || (!old.Contains(t.Key) && !TooOld(t.Due, today))).ToList() };
    }

    private static string KeyOf(HomeworkSourceInfo source) => new HomeworkSource { Id = source.Provider.Id, Child = source.Child }.Key;

    private static string? SourceOf(string id) => id.IndexOf('|') is > 0 and var bar ? id[..bar] : null;

    /// <summary>One line of plain text, without hidden characters, cut to length.</summary>
    internal static string Clean(string? text, int most)
    {
        var plain = new string((text ?? "").Select(c => char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
        plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (plain.Length <= most) return plain;
        var cut = char.IsHighSurrogate(plain[most - 2]) ? most - 2 : most - 1;
        return plain[..cut].TrimEnd() + "…";
    }

    private static DateTime Local(DateTimeOffset at, TimeZoneInfo? zone) => TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).DateTime;
    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo? zone) => DateOnly.FromDateTime(Local(now, zone));
}

/// <summary>One row as the page has it.</summary>
public sealed record HomeworkPageRow
{
    public string? Key { get; init; }
    public string? Subject { get; init; }
    public string? Title { get; init; }
    public string? Due { get; init; }
    public bool Done { get; init; }
}
