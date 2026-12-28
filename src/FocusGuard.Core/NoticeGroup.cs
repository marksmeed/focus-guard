namespace FocusGuard.Core;

public enum NoticeKind
{
    /// <summary>Allowed for now, but its time ends soon.</summary>
    EndingSoon,
    /// <summary>Not allowed: closes when the countdown ends.</summary>
    Countdown,
    /// <summary>Already closed, or for a website, blocked.</summary>
    Closed,
}

/// <summary>One app or website the child is being told about.</summary>
public sealed record NoticeItem(string RuleId, string Name, NoticeKind Kind, string? Reason = null)
{
    /// <summary>When it closes, unless it is already closed.</summary>
    public DateTimeOffset? ClosesAt { get; init; }
    public DateTimeOffset? NextAllowedAt { get; init; }
    public bool Site { get; init; }
    /// <summary>The child has asked for more time for it.</summary>
    public bool Asked { get; init; }

    public static NoticeItem From(BlockEvent e) =>
        new(e.RuleId!, e.ItemName, NoticeKind.Closed, e.Reason) { NextAllowedAt = e.NextAllowedAt, Site = e.Site };

    public static NoticeItem From(ClosingSoon c) =>
        new(c.RuleId, c.ItemName, c.Grace ? NoticeKind.Countdown : NoticeKind.EndingSoon, c.Reason) { ClosesAt = c.At, Site = SiteNames.FromId(c.RuleId) is not null };
}

/// <summary>
/// What the child's pop-up is about. Apps that open or close at about the same time (Steam starts several) share one
/// pop-up, so the child is told once and can ask once.
/// </summary>
public sealed class NoticeGroup
{
    /// <summary>Something new joins a pop-up that is still showing if it comes this soon after the last one.</summary>
    public static readonly TimeSpan JoinWindow = TimeSpan.FromMinutes(1);

    private readonly List<NoticeItem> _items = new();
    private DateTimeOffset _lastAdded = DateTimeOffset.MinValue;

    public IReadOnlyList<NoticeItem> Items => _items;

    /// <summary>True when everything here is still allowed and only ends soon.</summary>
    public bool OnlyEndingSoon => _items.Count > 0 && _items.All(i => i.Kind == NoticeKind.EndingSoon);

    /// <summary>When the next one closes, or null when none is going to.</summary>
    public DateTimeOffset? NextClose => _items.Where(i => i.Kind != NoticeKind.Closed).Min(i => i.ClosesAt);

    /// <summary>
    /// Adds an item, or updates it if it is already here. Returns false for an "ends soon" warning that has to wait,
    /// because the pop-up is about something that is being closed right now.
    /// </summary>
    public bool Add(NoticeItem item, DateTimeOffset now)
    {
        var recent = now - _lastAdded <= JoinWindow;
        if (item.Kind == NoticeKind.EndingSoon)
        {
            if (_items.Any(i => i.Kind == NoticeKind.Countdown || i.Kind == NoticeKind.Closed && recent)) return false;
            _items.RemoveAll(i => i.Kind == NoticeKind.Closed);
        }
        else
        {
            _items.RemoveAll(i => i.Kind == NoticeKind.EndingSoon && !Same(i.RuleId, item.RuleId));
        }

        var at = _items.FindIndex(i => Same(i.RuleId, item.RuleId));
        if (at >= 0)
        {
            var old = _items[at];
            // The enforcer calls an app on no list by its file name once it is closed; keep the name the child has seen.
            _items[at] = item with { Name = old.Name, Asked = old.Asked && old.Kind != NoticeKind.EndingSoon };
        }
        else
        {
            if (!recent) _items.RemoveAll(i => i.Kind == NoticeKind.Closed || i.ClosesAt <= now);
            _items.Add(item);
        }
        _lastAdded = now;
        return true;
    }

    /// <summary>
    /// Takes in what is still closing: new closing times (longer once a parent has been asked), and items that have
    /// gone because a parent allowed them or the child closed them. Returns true if the list changed.
    /// </summary>
    /// <param name="allowed">What a parent has allowed for longer than its own times.</param>
    public bool Update(IReadOnlyCollection<ClosingSoon> closing, DateTimeOffset now, IReadOnlyCollection<string>? allowed = null)
    {
        var changed = false;
        for (var n = _items.Count - 1; n >= 0; n--)
        {
            var item = _items[n];
            if (item.Kind == NoticeKind.Closed) continue;
            if (closing.FirstOrDefault(c => c.Grace == (item.Kind == NoticeKind.Countdown) && Same(c.RuleId, item.RuleId)) is { } c) _items[n] = item with { ClosesAt = c.At };
            else if (item.Kind == NoticeKind.Countdown || allowed?.Contains(item.RuleId) == true || !MayComeBack(item)) { _items.RemoveAt(n); changed = true; }
        }
        return changed;

        // A website may only be in a tab the child has left for a moment, and something whose time ends about now is on its way
        // to its countdown.
        bool MayComeBack(NoticeItem item) => item.Site || item.ClosesAt <= now + TimeSpan.FromSeconds(5);
    }

    /// <summary>Takes items out, e.g. because a parent has just decided about them.</summary>
    public void Remove(IReadOnlyCollection<string> ruleIds) => _items.RemoveAll(i => ruleIds.Any(id => Same(id, i.RuleId)));

    public void MarkAsked(IEnumerable<string> ruleIds)
    {
        var asked = ruleIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 0; n < _items.Count; n++) if (asked.Contains(_items[n].RuleId)) _items[n] = _items[n] with { Asked = true };
    }

    /// <summary>The heading when there are several, e.g. "Steam and 2 more close in 25 seconds".</summary>
    public string Title(DateTimeOffset now)
    {
        var who = _items.Count == 2 ? $"{_items[0].Name} and {_items[1].Name}" : $"{_items[0].Name} and {_items.Count - 1} more";
        if (_items.All(i => i.Kind != NoticeKind.Closed)) return $"{who} close in {Left(NextClose!.Value, now)}";
        return _items.All(i => i.Kind == NoticeKind.Closed && !i.Site) ? $"{who} were closed" : $"{who} aren't allowed right now";
    }

    /// <summary>The reason, when it is the same for all of them.</summary>
    public string? SharedReason => _items.Select(i => i.Reason).Distinct().Count() == 1 ? _items[0].Reason : null;

    /// <summary>What is happening to one of them, for its line in the list.</summary>
    public static string State(NoticeItem item, DateTimeOffset now) =>
        item.Kind != NoticeKind.Closed && item.ClosesAt is { } at ? $"closes in {Left(at, now)}" : item.Site ? "blocked" : "closed";

    public static string Left(DateTimeOffset at, DateTimeOffset now)
    {
        var secs = Math.Max(0, (int)Math.Ceiling((at - now).TotalSeconds));
        return secs >= 90 ? $"{(secs + 59) / 60} minutes" : secs == 1 ? "1 second" : $"{secs} seconds";
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
