namespace FocusGuard.Core;

/// <summary>Whether the file at a running program's path is the one it was started from.</summary>
public enum OwnFile
{
    Yes,
    No,
    /// <summary>Windows couldn't say, for example because the file is missing or in use.</summary>
    NotConfirmed,
}

/// <summary>
/// Remembers what each running program was when its own file was last at its path. A program can keep running while its
/// file is moved and another is put in its place (some updates do this), and then the file there says nothing about it.
/// </summary>
public sealed class RunningFiles
{
    /// <param name="LeftOpen">It was one that is left open whatever the rules say, or without a rule.</param>
    public sealed record Known(string Path, DateTime? Started, AppInfo App, bool LeftOpen);

    /// <param name="App">What to judge it by.</param>
    /// <param name="LeftOpen">Leave it open without looking at the rules.</param>
    /// <param name="Unknown">Its own file was never seen, so nothing that depends on the file at its path counts.</param>
    public sealed record Judgement(AppInfo App, bool LeftOpen, bool Unknown);

    /// <summary>How many looks in a row a program may go unconfirmed before it is judged, so an update in progress isn't hit.</summary>
    public const int MaxWaits = 3;

    private readonly Dictionary<int, Known> _known = new();
    private readonly Dictionary<int, int> _waits = new();

    /// <summary>True when Windows couldn't say whether the file is its own, and it is worth looking again before judging.</summary>
    public bool Wait(int processId) => (_waits[processId] = _waits.GetValueOrDefault(processId) + 1) <= MaxWaits;

    /// <summary>Notes a program whose own file is at its path.</summary>
    public void Note(int processId, AppInfo app, bool leftOpen, Func<int, DateTime?> startedAt)
    {
        _waits.Remove(processId);
        if (_known.TryGetValue(processId, out var known) && string.Equals(known.Path, app.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            if (known.App != app || known.LeftOpen != leftOpen) _known[processId] = known with { App = app, LeftOpen = leftOpen };
        }
        else _known[processId] = new Known(app.FullPath, startedAt(processId), app, leftOpen);
    }

    /// <summary>How to judge a program when the file at its path isn't its own.</summary>
    public Judgement Judge(int processId, string path, DateTime? started) =>
        _known.TryGetValue(processId, out var known) && started is not null && known.Started == started &&
        string.Equals(known.Path, path, StringComparison.OrdinalIgnoreCase)
            ? new Judgement(known.App, known.LeftOpen, false)
            : new Judgement(new AppInfo(path), false, true);

    /// <summary>The rule for it. A rule that always allows the file at that path doesn't cover a program it isn't known to be.</summary>
    public static Rule? RuleFor(Judgement judged, RuleEngine engine) =>
        engine.MatchApp(judged.App) is { } rule && !(judged.Unknown && rule.Group == Group.Always) ? rule : null;

    public void KeepOnly(IReadOnlySet<int> running)
    {
        foreach (var id in _known.Keys.Where(k => !running.Contains(k)).ToList()) _known.Remove(id);
        foreach (var id in _waits.Keys.Where(k => !running.Contains(k)).ToList()) _waits.Remove(id);
    }
}
