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
    [InlineData("0.10.0", "0.9.9.0", true)] // Each part is a number, not text: 10 is above 9.
    [InlineData("0.9.9", "0.10.0.0", false)]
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

    private static byte[] Feed(string version, string? channel) => Encoding.UTF8.GetBytes(
        "{\"version\":\"" + version + "\",\"url\":\"https://focusguard.uk/updates/x.zip\",\"sha256\":\"" + new string('a', 64) + "\",\"size\":1"
        + (channel is null ? "" : ",\"channel\":\"" + channel + "\"") + "}");

    [Fact]
    public void Each_feed_refuses_the_other_kind_of_version()
    {
        Assert.False(Updates.ParseManifest(Feed("0.9.7", null)).IsBeta);
        Assert.True(Updates.ParseManifest(Feed("0.9.6.1", "beta"), beta: true).IsBeta);
        Assert.Throws<InvalidDataException>(() => Updates.ParseManifest(Feed("0.9.6.1", "beta")));
        Assert.Throws<InvalidDataException>(() => Updates.ParseManifest(Feed("0.9.7", null), beta: true));
        // The number has to fit as well.
        Assert.Throws<InvalidDataException>(() => Updates.ParseManifest(Feed("0.9.7", "beta"), beta: true));
        Assert.Throws<InvalidDataException>(() => Updates.ParseManifest(Feed("0.9.6.1", "Beta")));
    }

    [Theory]
    [InlineData("0.9.5", "0.9.6", "0.9.6.1", "", "0.9.6.1 0.9.6")] // The full version is there in case the beta doesn't work out.
    [InlineData("0.9.6", "0.9.6", "0.9.6.1", "", "0.9.6.1")]
    [InlineData("0.9.6.12", "0.9.7", "0.9.6.12", "", "0.9.7")] // The full version is out: a PC on a beta moves on to it.
    [InlineData("0.9.5", "0.9.7", "0.9.6.12", "", "0.9.7")]
    [InlineData("0.9.5", "0.9.6", null, "", "0.9.6")]
    [InlineData("0.9.6.1", "0.9.6", "0.9.6.1", "", "")]
    [InlineData("0.9.5", "0.9.6", "0.9.6.1", "0.9.6.1", "0.9.6")] // A beta that failed doesn't hold back the full version.
    [InlineData("0.9.5", "0.9.6", "0.9.6.1", "0.9.6.1\n0.9.6", "")]
    public void A_PC_that_takes_betas_tries_the_higher_version_first(string running, string full, string? beta, string failed, string expected) =>
        Assert.Equal(expected, string.Join(" ", Updates.ToTry(Updates.ParseManifest(Feed(full, null)), beta is null ? null : Updates.ParseManifest(Feed(beta, "beta"), beta: true),
            Version.Parse(running), m => Updates.HasFailed(failed, m.Version)).Select(m => m.Version)));

    [Fact]
    public void A_failed_beta_and_a_failed_full_version_are_both_remembered()
    {
        var noted = Updates.NoteFailed(Updates.NoteFailed(null, "0.9.6.1"), "0.9.6");
        Assert.True(Updates.HasFailed(noted, "0.9.6.1") && Updates.HasFailed(noted, "0.9.6"));
        noted = Updates.NoteFailed(noted, "0.9.6.2");
        Assert.False(Updates.HasFailed(noted, "0.9.6.1"));
        Assert.True(Updates.HasFailed(noted, "0.9.6.2") && Updates.HasFailed(noted, "0.9.6"));
        // An older FocusGuard reads the file as one version, so with full versions alone it only ever holds one.
        Assert.Equal("0.9.7", Updates.NoteFailed("0.9.6", "0.9.7"));
    }

    [Fact]
    public void Turning_betas_off_never_goes_back_a_version()
    {
        Assert.False(new LimiterConfig().BetaUpdates);
        Assert.False(Updates.IsNewer("0.9.6", Version.Parse("0.9.6.2")));
        Assert.True(Updates.IsNewer("0.9.7", Version.Parse("0.9.6.2")));
        Assert.Contains("keeps this beta", Updates.BetaHint(false, "0.9.6.2"));
        Assert.Contains("less testing", Updates.BetaHint(false, "0.9.7"));
        Assert.Equal("0.9.6.2 (beta)", Updates.VersionName("0.9.6.2"));
        Assert.Equal("0.9.7", Updates.VersionName("0.9.7"));
    }

    [Fact]
    public void The_same_beta_feed_is_only_acted_on_again_after_an_hour()
    {
        var watch = new BetaWatch();
        var (one, two) = (Feed("0.9.6.1", "beta"), Feed("0.9.6.2", "beta"));
        TimeSpan At(int minutes) => TimeSpan.FromMinutes(minutes);
        Assert.True(watch.IsNews(one, At(0)));
        Assert.False(watch.IsNews(one.ToArray(), At(5)));
        Assert.True(watch.IsNews(one, At(60))); // It didn't install, so it is tried again.
        Assert.True(watch.IsNews(two, At(65))); // A new one doesn't have to wait.
        watch.Settle(two); // It is what is running now.
        Assert.False(watch.IsNews(two, At(600)));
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
