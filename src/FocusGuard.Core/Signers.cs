using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FocusGuard.Core;

/// <summary>Reads the company out of a code-signing certificate's subject, e.g. "CN=Google LLC, O=Google LLC, C=US".</summary>
public static class Signers
{
    private const string OrganisationOid = "2.5.4.10";

    /// <summary>
    /// Subjects and names already worked out. Every running program's signer is compared with a long list of
    /// companies each second, and taking a subject apart is slow. The answer depends on the text alone.
    /// </summary>
    private static readonly ConcurrentDictionary<string, string?> Organisations = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> Plains = new(StringComparer.Ordinal);
    private const int MostKept = 2000;

    /// <summary>The organisation in a certificate subject, or null when there isn't exactly one.</summary>
    public static string? Organisation(string? subject) =>
        string.IsNullOrWhiteSpace(subject) ? null : Remembered(Organisations, subject, Read);

    private static T Remembered<T>(ConcurrentDictionary<string, T> kept, string text, Func<string, T> read)
    {
        if (kept.TryGetValue(text, out var known)) return known;
        if (kept.Count >= MostKept) kept.Clear();
        return kept[text] = read(text);
    }

    private static string? Read(string subject)
    {
        try
        {
            var names = new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames()
                .Where(r => !r.HasMultipleElements && r.GetSingleElementType().Value == OrganisationOid)
                .Select(r => r.GetSingleElementValue()).ToList();
            return names.Count == 1 ? names[0] : null;
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>True when the whole company name is this one. Capitals, spaces and punctuation don't matter.</summary>
    public static bool IsBy(string? subject, string organisation) =>
        Organisation(subject) is { } name && Plain(name) is { Length: > 0 } plain && plain == Plain(organisation);

    /// <summary>True when two company names are the same. Capitals, spaces and punctuation don't matter.</summary>
    internal static bool SameCompany(string a, string b) => Plain(a) == Plain(b);

    private static string Plain(string s) => Remembered(Plains, s, t =>
        new(t.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray()));
}
