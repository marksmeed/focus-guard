using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// The parent's way back in when they have lost their phone and email too: a word or phrase that sets a new PIN by itself.
/// Only a hash is kept. Because a child may guess at it, very short or obvious ones aren't taken, and after three wrong
/// tries it can't be used for an hour, then two, up to a day.
/// </summary>
public static class MemorableWord
{
    public const int MinLength = 8;
    public const int MaxLength = 64;

    public static PinAttemptLimiter Limiter(PinAttempts? saved) => new(maxFailures: 3, lockout: TimeSpan.FromHours(1), saved: saved, maxLockout: TimeSpan.FromHours(24));

    /// <summary>What's wrong with it, or null. Names are ones the child would try first, such as their own.</summary>
    public static string? Problem(string? word, IEnumerable<string?> names)
    {
        var plain = Tidy(word);
        if (plain.Length < MinLength) return $"Use at least {MinLength} characters. A few words together are fine.";
        if (plain.Length > MaxLength) return $"Use at most {MaxLength} characters.";
        if (plain.All(c => char.IsDigit(c) || char.IsPunctuation(c) || c == ' ')) return "Use letters as well as numbers, so it isn't a date or a phone number.";
        if (plain.Distinct().Count() < 4 || plain is "password" or "password1" or "focusguard" or "focuscollie" or "memorable word") return "That's too easy to guess.";
        foreach (var name in names.Select(Tidy).Where(n => n.Length >= 3))
            if (plain.Contains(name) && plain.Length - name.Length < MinLength) return "That's too easy to guess, because it's mostly a name that shows on this PC.";
        return null;
    }

    public static PinHash Create(string word) => PinHasher.Hash(Tidy(word));

    public static bool IsRight(string? word, PinHash? stored) => PinHasher.Verify(Tidy(word), stored);

    /// <summary>Capitals and extra spaces don't matter, because nobody remembers them a year later.</summary>
    private static string Tidy(string? word) =>
        string.Join(' ', (word ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
