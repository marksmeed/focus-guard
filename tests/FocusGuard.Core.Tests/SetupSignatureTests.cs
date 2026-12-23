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

    /// <summary>The start of a Windows program, with the checksum and signature place empty.</summary>
    private static byte[] Program(int length, bool is64)
    {
        var program = new byte[length];
        new Random(2).NextBytes(program);
        Array.Clear(program, 0, 1024);
        program[0] = (byte)'M';
        program[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(program, 0x3C);
        BitConverter.GetBytes(0x4550).CopyTo(program, 0x80);
        BitConverter.GetBytes((ushort)(is64 ? 0x20B : 0x10B)).CopyTo(program, 0x98);
        BitConverter.GetBytes(16).CopyTo(program, 0x98 + (is64 ? 108 : 92));
        return program;
    }

    /// <summary>What Windows' signing does to a file: zeros up to a multiple of 8, the signature, and two header fields.</summary>
    private static byte[] WindowsSign(byte[] file, bool is64)
    {
        var start = (file.Length + 7) / 8 * 8;
        var certificate = Enumerable.Repeat((byte)0xC5, 5000).ToArray();
        var signed = file.Concat(new byte[start - file.Length]).Concat(certificate).ToArray();
        BitConverter.GetBytes(0x12345678).CopyTo(signed, 0x98 + 64);
        var directory = 0x98 + (is64 ? 112 : 96) + 32;
        BitConverter.GetBytes(start).CopyTo(signed, directory);
        BitConverter.GetBytes(certificate.Length).CopyTo(signed, directory + 4);
        return signed;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetupIsStillKnownOnceWindowsHasSignedItToo(bool is64)
    {
        for (var length = 200_000; length < 200_008; length++) // every number of zeros in between
        {
            var ours = Sign(Program(length, is64));
            Assert.True(Check(ours));
            var both = WindowsSign(ours, is64);
            Assert.True(Check(both));
            Assert.False(Check(WindowsSign(Program(length, is64), is64))); // signed for Windows, but not by us
            both[150_000] ^= 1;
            Assert.False(Check(both));
            both[150_000] ^= 1;
            both[0x98 + 16] ^= 1; // where the program starts
            Assert.False(Check(both));
            both[0x98 + 16] ^= 1;
            Assert.False(Check(both.Append((byte)0).ToArray())); // something after the signature
        }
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
