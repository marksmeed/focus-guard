using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FocusGuard.Core;

/// <summary>Reads the company out of a code-signing certificate's subject, e.g. "CN=Google LLC, O=Google LLC, C=US".</summary>
public static class Signers
{
    private const string OrganisationOid = "2.5.4.10", NameOid = "2.5.4.3";

    /// <summary>What certificates for individual open source developers give as the organisation. Each has the person's own name as the common name.</summary>
    public const string SharedByDevelopers = "Open Source Developer";

    /// <summary>
    /// Subjects and names already worked out. Every running program's signer is compared with a long list of
    /// companies each second, and taking a subject apart is slow. The answer depends on the text alone.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (string? Maker, string? Company)> Makers = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> Plains = new(StringComparer.Ordinal);
    private const int MostKept = 2000;

    /// <summary>
    /// Who made a program: the organisation in a certificate subject, or null when there isn't exactly one. For an individual
    /// developer it is the certificate's common name, as their organisation is the same for all of them.
    /// </summary>
    public static string? Organisation(string? subject) => Of(subject).Maker;

    /// <summary>
    /// The organisation as the certificate has it, for anything that is sent or shown. An individual developer's own name
    /// is left out, so never compare makers by this.
    /// </summary>
    public static string? CompanyText(string? subject) => Of(subject).Company;

    /// <summary>True when the certificate is one for an individual developer.</summary>
    public static bool IsDeveloper(string? subject) => IsShared(CompanyText(subject));

    internal static bool IsShared(string? company) => string.Equals(company?.Trim(), SharedByDevelopers, StringComparison.OrdinalIgnoreCase);

    private static (string? Maker, string? Company) Of(string? subject) =>
        string.IsNullOrWhiteSpace(subject) ? default : Remembered(Makers, subject, Read);

    private static T Remembered<T>(ConcurrentDictionary<string, T> kept, string text, Func<string, T> read)
    {
        if (kept.TryGetValue(text, out var known)) return known;
        if (kept.Count >= MostKept) kept.Clear();
        return kept[text] = read(text);
    }

    private static (string? Maker, string? Company) Read(string subject)
    {
        try
        {
            var parts = new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames().Where(r => !r.HasMultipleElements).ToList();
            string? Only(string oid) => parts.Where(r => r.GetSingleElementType().Value == oid).Select(r => r.GetSingleElementValue()).ToList() is [{ } one] ? one : null;
            var company = Only(OrganisationOid);
            // One that gives no name of its own, or only the shared one, can't be told from the others.
            var maker = !IsShared(company) ? company : Only(NameOid) is { } name && Plain(name).Length > 0 && Plain(name) != Plain(SharedByDevelopers) ? name : null;
            return (maker, company);
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidOperationException)
        {
            return default;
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
