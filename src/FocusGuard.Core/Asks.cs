namespace FocusGuard.Core;

/// <summary>What the child asked for in one go: one app, or several that opened together.</summary>
public sealed record Ask(DateTimeOffset At, List<TimeRequest> Items)
{
    public int Minutes => Items[0].Minutes;
    public string Names => Asks.Names(Items.Select(i => i.ItemName));

    /// <summary>"Minecraft", "3 apps", "2 websites" or "3 apps and websites".</summary>
    public string What
    {
        get
        {
            if (Items.Count == 1) return Items[0].ItemName;
            var sites = Items.Count(i => SiteNames.FromId(i.RuleId) is not null);
            return $"{Items.Count} {(sites == 0 ? "apps" : sites == Items.Count ? "websites" : "apps and websites")}";
        }
    }
}

public static class Asks
{
    /// <summary>The most items one ask or answer can name.</summary>
    public const int MaxItems = 50;

    /// <summary>
    /// Puts requests made in one go back together, keeping the order. They carry exactly the same time, which also holds
    /// after they are saved, and requests from before this existed simply stand alone.
    /// </summary>
    public static List<Ask> From(IEnumerable<TimeRequest> requests) =>
        requests.GroupBy(r => r.At).Select(g => new Ask(g.Key, g.ToList())).ToList();

    /// <summary>"Steam", "Steam and Minecraft", or "Steam, Minecraft and 2 more".</summary>
    public static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            3 => $"{list[0]}, {list[1]} and {list[2]}",
            _ => $"{list[0]}, {list[1]} and {list.Count - 2} more",
        };
    }
}
