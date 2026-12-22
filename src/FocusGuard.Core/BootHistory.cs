using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// The Windows starts FocusGuard saw, kept so that the next start can tell the parent about any start FocusGuard
/// didn't see (its services were removed or turned off, say) and about a Safe Mode start whose alert may not have
/// reached the phones, because Safe Mode usually has no internet.
/// </summary>
public sealed record BootHistory(List<BootHistory.Boot> Boots)
{
    public sealed record Boot(DateTimeOffset At, bool SafeMode, bool Told);

    /// <summary>Starts this close together are the same start: the time is worked out from the uptime, and is rough.</summary>
    public static readonly TimeSpan SameBoot = TimeSpan.FromMinutes(3);
    private const int Keep = 60;

    public static BootHistory Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<BootHistory>(File.ReadAllText(path)) is { Boots: not null } history)
                return history;
        }
        catch (Exception) { }
        return new BootHistory(new List<Boot>());
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }

    public sealed record Findings(IReadOnlyList<DateTimeOffset> Missed, IReadOnlyList<DateTimeOffset> SafeModeToTell);

    /// <summary>
    /// Notes this start, then compares the starts Windows logged with the ones FocusGuard saw. Only starts after the
    /// first one FocusGuard saw count, so installing FocusGuard isn't reported. A Safe Mode start not yet told about is
    /// told about once a normal start comes, as well as at the time.
    /// </summary>
    public Findings Note(DateTimeOffset thisBoot, bool safeMode, IEnumerable<DateTimeOffset> windowsBoots)
    {
        var first = Boots.Count == 0 ? (DateTimeOffset?)null : Boots.Min(b => b.At);
        if (!Boots.Any(b => Near(b.At, thisBoot)))
            Boots.Add(new Boot(thisBoot, safeMode, Told: false));

        var missed = first is null
            ? new List<DateTimeOffset>()
            : windowsBoots
                .Where(w => w > first.Value + SameBoot && !Boots.Any(b => Near(b.At, w)))
                .Distinct()
                .OrderBy(w => w)
                .ToList();
        // Remember the missed ones too, so each is told about once.
        foreach (var w in missed) Boots.Add(new Boot(w, SafeMode: false, Told: true));

        var tell = new List<DateTimeOffset>();
        for (var i = 0; i < Boots.Count; i++)
        {
            var boot = Boots[i];
            if (!boot.SafeMode || boot.Told) continue;
            if (Near(boot.At, thisBoot)) continue; // told about now, by the Safe Mode alert itself
            tell.Add(boot.At);
            Boots[i] = boot with { Told = true };
        }
        Boots.Sort((a, b) => a.At.CompareTo(b.At));
        if (Boots.Count > Keep) Boots.RemoveRange(0, Boots.Count - Keep);
        return new Findings(missed, tell);
    }

    private static bool Near(DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() <= SameBoot;
}
