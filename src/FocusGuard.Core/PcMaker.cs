namespace FocusGuard.Core;

/// <summary>
/// Tells a parent when a program is by the company that made the PC, as nobody remembers installing those. It only adds a
/// line to read: it never leaves a program open and never suggests anything the rest of FocusGuard wouldn't.
/// </summary>
public static class PcMaker
{
    private sealed record Maker(string Name, string[] Starts, string[] Companies);

    /// <summary>What Windows calls the maker starts with one of Starts. The signer's whole name is one of Companies.</summary>
    private static readonly Maker[] Makers =
    {
        new("HP", new[] { "HP", "Hewlett-Packard" }, new[] { "HP Inc.", "Hewlett-Packard Company", "Bromium, Inc.", "Bromium UK Limited" }),
        new("Dell", new[] { "Dell", "Alienware" }, new[] { "Dell Inc", "Dell Technologies Inc.", "Dell USA L.P." }),
        new("Lenovo", new[] { "Lenovo" }, new[] { "Lenovo", "Lenovo (Beijing) Limited", "Lenovo (United States) Inc." }),
        new("ASUS", new[] { "ASUS", "ASUSTeK" }, new[] { "ASUSTeK COMPUTER INC." }),
        new("Acer", new[] { "Acer" }, new[] { "Acer Incorporated" }),
    };

    /// <summary>The maker's short name, such as "HP", when it made this PC and signed the program. Null otherwise.</summary>
    /// <param name="manufacturer">What the PC itself says, e.g. "HP" or "ASUSTeK COMPUTER INC.".</param>
    /// <param name="publisher">The signer's certificate subject, only when the signature is valid.</param>
    public static string? Of(string? manufacturer, string? publisher)
    {
        if (string.IsNullOrWhiteSpace(manufacturer) || publisher is null) return null;
        var words = manufacturer.Trim();
        return Makers.FirstOrDefault(m =>
            m.Starts.Any(s => words.StartsWith(s, StringComparison.OrdinalIgnoreCase) && (words.Length == s.Length || !char.IsLetterOrDigit(words[s.Length]))) &&
            m.Companies.Any(c => Signers.IsBy(publisher, c)))?.Name;
    }

    /// <summary>The short form, for the small line under a name nobody has explained. Null when the PC's maker didn't sign it.</summary>
    public static string? Short(FoundItem item) => item.PcMaker is { } maker && Unexplained(item) ? $"From {maker}, the maker of this PC" : null;

    /// <summary>What the tip says. Only a program that already stays open while unsorted gets the advice to leave it.</summary>
    /// <param name="closed">Blocking is on and closes it now, so there is nothing to leave open.</param>
    public static string? Line(FoundItem item, bool closed) => item.PcMaker is not { } maker ? null :
        $"From {maker}, the maker of this PC." +
        (!Unexplained(item) ? "" : " It may have come with the PC." + (!closed && item is { StaysOpen: true, Decided: false } ? " If you’re not sure, leave it open." : ""));

    private static bool Unexplained(FoundItem item) => !item.Known || item.What == ProgramGuide.NotFoundOutText;
}
