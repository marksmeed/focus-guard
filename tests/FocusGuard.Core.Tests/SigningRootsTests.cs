using System.Security.Cryptography;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SigningRootsTests
{
    [Fact]
    public void ReadsFingerprintsAndSkipsNotes()
    {
        var print = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 }));
        var list = SigningRoots.Parse($"# a note\r\n{print.ToLowerInvariant()} Example Root CA\r\n\r\nshort Example\r\n");
        Assert.Equal(new[] { print }, list);
    }

    [Fact]
    public void AnUnlistedCertificateIsNotKnown() => Assert.False(SigningRoots.IsKnown(new byte[] { 1, 2, 3 }));

    [Fact]
    public void TheListIsThere() => Assert.InRange(SigningRoots.Count, 50, 1000);
}
