using System.Security.Cryptography;
using System.Text;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class UpdatesTests
{
    private static (string PublicKey, ECDsa Key) NewKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), key);
    }

    private static byte[] Sign(ECDsa key, byte[] data) =>
        key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    [Fact]
    public void Embedded_public_key_matches_the_release_signing_key()
    {
        // Signed with the real private key: printf 'focusguard-key-check' | openssl dgst -sha256 -sign key.pem
        var signature = Convert.FromBase64String("MEUCIQDvaIVcYkWi+J8Trk/Y6d0Rlrn2g4J6akWxk5etPZnX4gIgRDr5BHGLTNDKhtht/s8NKF7LykFpAMHbuWAOlFqeTqk=");
        Assert.True(Updates.VerifySignature(Encoding.ASCII.GetBytes("focusguard-key-check"), signature));
    }

    [Fact]
    public void Valid_signature_passes_and_tampered_feed_fails()
    {
        var (pub, key) = NewKey();
        var feed = Encoding.UTF8.GetBytes("{\"version\":\"0.3.0\"}");
        var sig = Sign(key, feed);
        Assert.True(Updates.VerifySignature(feed, sig, pub));

        var tampered = Encoding.UTF8.GetBytes("{\"version\":\"9.9.9\"}");
        Assert.False(Updates.VerifySignature(tampered, sig, pub));
        Assert.False(Updates.VerifySignature(feed, new byte[] { 1, 2, 3 }, pub));
    }

    [Fact]
    public void Feed_signed_with_another_key_fails_against_the_real_key()
    {
        var (_, key) = NewKey();
        var feed = Encoding.UTF8.GetBytes("{}");
        Assert.False(Updates.VerifySignature(feed, Sign(key, feed)));
    }

    [Theory]
    [InlineData("0.3.0", "0.2.0.0", true)]
    [InlineData("0.2.0", "0.2.0.0", false)]
    [InlineData("0.2.0.1", "0.2.0.0", true)]
    [InlineData("0.1.9", "0.2.0.0", false)]
    [InlineData("1.0", "0.9.9.9", true)]
    [InlineData("rubbish", "0.2.0.0", false)]
    public void IsNewer_compares_versions(string candidate, string current, bool expected) =>
        Assert.Equal(expected, Updates.IsNewer(candidate, Version.Parse(current)));

    [Fact]
    public void ParseManifest_reads_a_good_feed()
    {
        var json = "{\"version\":\"0.3.0\",\"url\":\"https://focusguard.uk/updates/FocusGuard-0.3.0.zip\",\"sha256\":\""
            + new string('a', 64) + "\",\"size\":123,\"notes\":\"Fixes\"}";
        var m = Updates.ParseManifest(Encoding.UTF8.GetBytes(json));
        Assert.Equal("0.3.0", m.Version);
        Assert.Equal(123, m.Size);
    }

    [Theory]
    [InlineData("http://focusguard.uk/x.zip", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://focusguard.uk/x.zip", "nothex")]
    public void ParseManifest_rejects_unsafe_feeds(string url, string sha)
    {
        var json = "{\"version\":\"0.3.0\",\"url\":\"" + url + "\",\"sha256\":\"" + sha + "\",\"size\":1}";
        Assert.Throws<InvalidDataException>(() => Updates.ParseManifest(Encoding.UTF8.GetBytes(json)));
    }
}
