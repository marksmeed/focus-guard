using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>A website whose name was sent to be looked up, and what came of it.</summary>
/// <param name="Kind">See <see cref="SiteKinds"/>. Null while there is no answer.</param>
/// <param name="Decided">A parent said "Not now" to allowing it, so they aren't asked again.</param>
/// <param name="Again">A parent said the answer was wrong, so it has to be sent once more.</param>
public sealed record SentSite(string Site, DateTimeOffset At, string? Kind = null, bool Decided = false, bool Again = false);

public sealed record SentSitesData { public List<SentSite> Sent { get; init; } = new(); }

/// <summary>"Allow it?" for a website that looks fine but is blocked, as it is on no list.</summary>
/// <param name="GroupId">For one that belongs with a group that has times: that group, which is offered instead.</param>
public sealed record SiteQuestion(string Site, string About, string? GroupId = null, string? GroupName = null);

/// <summary>
/// The websites on none of FocusGuard's lists whose names were sent, when a parent has said yes to that. Only the name of the
/// website goes, one at a time, and what comes back can close a website or ask a parent, never open one.
/// </summary>
public sealed class UnknownSites
{
    public const int MostADay = 30;
    private const int MostWaiting = 60, MostKept = 1000;
    private static readonly TimeSpan Kept = TimeSpan.FromDays(60);

    private readonly Dictionary<string, SentSite> _sent;
    private readonly List<string> _next = new();
    /// <summary>Names that may say something about the family. Not kept or sent, only so they aren't looked at over and over.</summary>
    private readonly HashSet<string> _private = new();

    public UnknownSites(SentSitesData? saved = null) => _sent = (saved?.Sent ?? new()).DistinctBy(s => s.Site).ToDictionary(s => s.Site);

    public SentSitesData Snapshot() => new() { Sent = List() };

    /// <summary>For the parent, newest first.</summary>
    public List<SentSite> List() => _sent.Values.OrderByDescending(s => s.At).ToList();

    public string? KindOf(string site) => _sent.GetValueOrDefault(site)?.Kind;

    /// <summary>There may be a name to send.</summary>
    public bool HasNext => _next.Count > 0 || _sent.Values.Any(s => s.Again);

    public bool Waiting => _sent.Values.Any(s => s.Kind is null);

    /// <summary>Notes a page the child opened or tried to open. It is only queued when no list and no parent has said what it is.</summary>
    public void Saw(string page, RuleEngine engine)
    {
        if (_next.Count >= MostWaiting || SiteNames.IsOnThisPc(page) || engine.RuleForSite(page) is not null || engine.ListGroupOf(page) is not null) return;
        var site = SiteNames.MainSite(SiteNames.HostOf(page));
        if (_sent.ContainsKey(site) || _private.Contains(site) || _next.Contains(site) || !CanSend(site)) return;
        if (engine.RuleForSite(site) is null && engine.ListGroupOf(site) is null) _next.Add(site);
    }

    /// <summary>
    /// Never one of a school or the government, a name that only means something at home, or somebody's own page on a website
    /// that many people have one on, as its name is often theirs.
    /// </summary>
    public static bool CanSend(string site) => site.Length <= 100 && site.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && FoundSites.CanBeFound(site) && !SiteNames.IsPersonalPage(site);

    /// <summary>The next name to send, or null. Those a parent said are wrong go first.</summary>
    /// <param name="people">The names of the Windows accounts, their folders and the PC. A website with one in its name isn't sent.</param>
    public (string Site, bool Again)? Next(IReadOnlyCollection<string> people, DateTimeOffset now)
    {
        foreach (var old in _sent.Values.Where(s => now - s.At > Kept).ToList()) _sent.Remove(old.Site);
        // A time still to come is from a clock that was wrong, and mustn't count for ever.
        if (_sent.Values.Count(s => s.At <= now && now - s.At < TimeSpan.FromDays(1)) >= MostADay) return null;
        if (_sent.Values.FirstOrDefault(s => s.Again) is { } wrong) return (wrong.Site, true);
        while (_next.Count > 0)
        {
            var site = _next[0];
            if (!UnknownPrograms.HasNameIn(site, people)) return (site, false);
            _next.RemoveAt(0);
            _private.Add(site);
        }
        return null;
    }

    public void NoteSent(string site, DateTimeOffset now)
    {
        _next.Remove(site);
        _sent[site] = _sent.TryGetValue(site, out var before) ? before with { At = now, Again = false } : new SentSite(site, now);
        foreach (var old in _sent.Values.OrderBy(s => s.At).Take(_sent.Count - MostKept).ToList()) _sent.Remove(old.Site);
    }

    /// <summary>The server won't take this name, so it isn't tried or shown.</summary>
    public void NoteRefused(string site)
    {
        _next.Remove(site);
        _private.Add(site);
        if (_sent.TryGetValue(site, out var s)) _sent[site] = s with { Again = false };
    }

    /// <summary>Forgets what is still to be sent, for a parent who turns this off.</summary>
    public void Stop() => _next.Clear();

    /// <summary>Takes in the answers. Gives back each website with an answer that is new or has changed.</summary>
    public List<SentSite> Take(SiteAnswers answers)
    {
        var news = _sent.Values.Where(s => answers.For(s.Site) is { } kind && kind != s.Kind).Select(s => s with { Kind = answers.For(s.Site) }).ToList();
        foreach (var s in news) _sent[s.Site] = s;
        return news;
    }

    /// <summary>A parent said that the answer is wrong. It is sent once more, if names may be sent.</summary>
    public void SayWrong(string site, bool sending)
    {
        if (_sent.TryGetValue(site, out var s)) _sent[site] = s with { Decided = true, Again = sending };
    }

    public bool Decide(string? site)
    {
        if (site is null || !_sent.TryGetValue(site, out var s)) return false;
        _sent[site] = s with { Decided = true };
        return true;
    }

    public const int MostQuestions = 20;

    /// <summary>
    /// The websites to ask a parent about, newest first: they look fine, no parent has chosen, and they are blocked without a
    /// choice. Also one that an earlier answer put in a group: a later, better answer doesn't open it, but a parent can.
    /// </summary>
    /// <param name="putIn">The group an earlier answer put a website in, or null.</param>
    public List<SiteQuestion> Questions(LimiterConfig config, RuleEngine engine, Func<string, string?>? putIn = null)
    {
        if (!config.Enabled || !config.WebsitesOn) return new();
        var questions = new List<SiteQuestion>();
        foreach (var s in List().Where(s => !s.Decided && SiteKinds.CanAsk(s.Kind)))
        {
            if (questions.Count == MostQuestions) break;
            if (engine.RuleForSite(s.Site) is not null) continue;
            var before = putIn?.Invoke(s.Site) is { } group && group != s.Kind && SiteListGroups.Find(group) is { } g && SiteListGroups.ChoiceFor(config, g).Group != Group.Always ? g : null;
            if (config.SiteDefaultGroup == Group.Always && before is null) continue; // It's open already.
            AppGroup? times = null;
            if (SiteKinds.GroupOf(s.Kind) is { } listed)
            {
                var choice = SiteListGroups.ChoiceFor(config, listed);
                if (choice.Group == Group.Blocked) continue; // It is where the parent wants it.
                times = choice.Group == Group.Scheduled ? config.Groups.FirstOrDefault(g => g.Id == choice.GroupId) : null;
            }
            // Another list may have said since then that it is worse than it looked.
            else if (engine.ListGroupOf(s.Site) is { } now && now != before) continue;
            questions.Add(new SiteQuestion(s.Site, SiteKinds.About(s.Kind)!, times?.Id, times?.Name));
        }
        return questions;
    }
}
