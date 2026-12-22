using System.Security.Cryptography;
using System.Text;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SetupSignatureTests
{
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly string PublicKey = Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    private static byte[] Sign(byte[] program, string purpose = "focusguard-setup:")
    {
        var text = purpose + Convert.ToHexString(SHA256.HashData(program)).ToLowerInvariant();
        var signature = Key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return program.Concat(signature).Append((byte)signature.Length).Append((byte)0).Concat(Encoding.ASCII.GetBytes("FGSETUP1")).ToArray();
    }

    private static bool Check(byte[] file) => SetupSignature.IsSetup(new MemoryStream(file), PublicKey);

    [Fact]
    public void ASignedSetupIsKnownAndAChangedOneIsNot()
    {
        var program = new byte[3_000_000];
        new Random(1).NextBytes(program);
        var signed = Sign(program);
        Assert.True(Check(signed));
        Assert.False(SetupSignature.IsSetup(new MemoryStream(signed))); // another key
        Assert.False(Check(program));
        signed[1_500_000] ^= 1;
        Assert.False(Check(signed));
        Assert.False(Check(Array.Empty<byte>()));
        Assert.False(Check(Encoding.ASCII.GetBytes("xxFGSETUP1")));
        Assert.False(Check(Encoding.ASCII.GetBytes("ab\u007f\0FGSETUP1")));
    }

    [Fact]
    public void ASignatureForSomethingElseDoesNotCount() => Assert.False(Check(Sign(new byte[100], "")));

    [Theory]
    [InlineData(@"C:\Users\kid\Downloads\FocusGuard-Setup-0.7.2 (1).exe", true)]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard-Setup.exe", true)]
    [InlineData(@"C:\FocusGuard-Setup\game.exe", false)]
    [InlineData(@"C:\Games\game.exe", false)]
    public void OnlySetupsNameIsLookedAt(string path, bool expected) => Assert.Equal(expected, SetupSignature.MayBeSetup(path));
}
