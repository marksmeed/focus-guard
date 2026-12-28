namespace FocusGuard.Core;

/// <summary>One thing FocusGuard tried on itself.</summary>
/// <param name="Id">One of the ids in <see cref="SelfCheck"/>.</param>
/// <param name="Ok">Null when it couldn't be tried, or didn't need to be. Those aren't shown.</param>
/// <param name="Note">Said in place of "No".</param>
public sealed record SelfCheckItem(string Id, bool? Ok, string? Note = null);

public sealed record SelfCheckResult(DateTimeOffset At, List<SelfCheckItem> Items);

/// <summary>The last result, for the Parent panel and parents' phones. Never in the status, which needs no PIN.</summary>
public sealed record SelfCheckInfo(SelfCheckResult? Last, bool Running);

/// <summary>What FocusGuard checks about itself every 10 minutes, and the words for it.</summary>
public static class SelfCheck
{
    public const string Start = "start", Close = "close", Files = "files", Guard = "guard", Icon = "icon", Rules = "rules", Website = "website", Updates = "updates";

    /// <summary>In the order they are shown.</summary>
    private static readonly (string Id, string Name)[] Names =
    {
        (Close, "Can close programs"), (Start, "Can start programs"), (Files, "Can change its own files"), (Guard, "Backup service is running"),
        (Icon, "Icon by the clock is running"), (Rules, "Website rules are in place"), (Website, "Can reach focusguard.uk"), (Updates, "Can look for updates"),
    };

    /// <summary>A line for each thing that was tried, with what is wrong first.</summary>
    public static List<(string Name, bool Ok, string Said)> Lines(SelfCheckResult result) =>
        Names.Select(n => (n.Name, Item: result.Items.FirstOrDefault(i => i.Id == n.Id))).Where(l => l.Item?.Ok is not null)
            .Select(l => (l.Name, l.Item!.Ok!.Value, l.Item.Ok.Value ? "Yes" : l.Item.Note ?? "No")).OrderBy(l => l.Item2).ToList();

    public static string Summary(SelfCheckResult? result)
    {
        if (result is null) return "FocusCollie checks itself a few minutes after the PC starts, then every 10 minutes.";
        var wrong = Lines(result).Count(l => !l.Ok);
        return wrong == 0 ? "Everything works." : wrong == 1 ? "One thing isn’t working." : $"{wrong} things aren’t working.";
    }

    /// <summary>The alert about one that keeps failing, without why. Null for those that have an alert of their own elsewhere.</summary>
    public static string? Alert(string id) => id switch
    {
        Close => "FocusCollie can't close programs, so blocked apps may stay open.",
        Files => "FocusCollie can't change its own files, so it can't update itself. Blocking still works.",
        _ => null,
    };
}

/// <summary>Which things keep failing. Once can be a PC that is busy, so a parent hears about it after two in a row.</summary>
public sealed class SelfCheckTrouble
{
    private readonly Dictionary<string, int> _failed = new();

    /// <returns>Those that have now failed at least twice in a row, and those that did and work again.</returns>
    public (List<string> Failing, List<string> Fixed) Look(SelfCheckResult result)
    {
        var works = new List<string>();
        foreach (var item in result.Items)
        {
            if (item.Ok is false) _failed[item.Id] = _failed.GetValueOrDefault(item.Id) + 1;
            else if (item.Ok is true && _failed.Remove(item.Id, out var times) && times > 1) works.Add(item.Id);
        }
        return (result.Items.Where(i => i.Ok is false && _failed[i.Id] > 1).Select(i => i.Id).ToList(), works);
    }
}
