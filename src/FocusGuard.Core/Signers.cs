using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FocusGuard.Core;

/// <summary>Reads the company out of a code-signing certificate's subject, e.g. "CN=Google LLC, O=Google LLC, C=US".</summary>
public static class Signers
{
    private const string OrganisationOid = "2.5.4.10";

    /// <summary>The organisation in a certificate subject, or null when there isn't exactly one.</summary>
    public static string? Organisation(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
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

    private static string Plain(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
