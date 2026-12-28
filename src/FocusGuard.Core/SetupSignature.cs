using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// Recognises FocusGuard's own Setup, so blocking doesn't close it. tools/make-release.sh adds this to the end of the
/// file: the signature, its length (2 bytes, low byte first) and <see cref="Mark"/>. What is signed is
/// "focusguard-setup:" and the SHA-256 of everything before it, with the same key as updates.
/// Setup asks for the parent PIN itself.
/// A Windows (Authenticode) signature is added afterwards and goes after all this. It also fills in two fields of the
/// file's header, which are read here as the zeros they were when FocusGuard's own signature was made.
/// </summary>
public static class SetupSignature
{
    public const long MaxBytes = 400L * 1024 * 1024;
    private const string Purpose = "focusguard-setup:";
    private static readonly byte[] Mark = Encoding.ASCII.GetBytes("FGSETUP1");

    /// <summary>
    /// True for a name Setup can have, such as "FocusGuard-Setup-0.7.2 (1).exe" or "FocusCollie-Setup.exe". Only these files
    /// are read. Older versions only know the first name, so the download keeps it until every PC knows both.
    /// </summary>
    public static bool MayBeSetup(string path) =>
        path.Replace('/', '\\').Split('\\').Last() is var file &&
        (file.StartsWith("FocusGuard-Setup", StringComparison.OrdinalIgnoreCase) || file.StartsWith("FocusCollie-Setup", StringComparison.OrdinalIgnoreCase)) &&
        file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The Setups made before they were signed, by the SHA-256 of the whole file. They are only kept off the apps list: they
    /// are still closed like any other program.
    /// </summary>
    private static readonly HashSet<string> Unsigned = new(StringComparer.OrdinalIgnoreCase)
    {
        "0bf68d9bcb6468c6f52b8240df1334c0c169e0054659c1388f31b071001900d9", // 0.3.0
        "e02eff5e6881a9c1825bab24cd067368d9e0c68b09ea35806cbf40356a3ec24d", // 0.4.0
        "5997ea17d36f403cda5c874333f8e6aef0069d56b3a6130a83a7589f1891048f", // 0.4.1
        "7db246c9705f185b6334fb701c47524b600c83a7bd4f44fc4f9a69428fc982aa", // 0.4.1b
        "9ffd935b7942b48a56cc4e40097162458d3128b6220ef0350b039196ff7a0a29", // 0.4.2
        "41281d0e9923b5a5b86bd5c8f3877f3d629d21cda59ac872d28f5f3118339f6b", // 0.4.3
        "ef3c014003c7d1937ebdefd07ba9162348ff71bcebc177fd5e4b6a564e6cc0fe", // 0.4.4
        "7f78ba49bc658a76f4b428fdfb0f76f012d2b1c983832066eb8f4363952b5146", // 0.4.5
        "9c29628aee5596915168afef0e9204b45756b95e4a4978faf9341aa2d28a84d8", // 0.4.6
        "65122a426086a4f39c24a04d5154665d11dee4169cd5c273052f44dd7d540776", // 0.4.7
        "f07ccceb97d5f268021e3c76c827f00b07bb3119e47bf892ea2e29ccdd79d525", // 0.4.8
        "80a574c83ba2bc67f4050e9529e5a3f1b21d58491876d905bfa020fa83bb0e53", // 0.5.0
        "86a19f6fcab5419c476bde119b1ac200f5e3f81e86ae40f2a881767c1645a675", // 0.5.1
        "94fdcf3cdb052184a478fd324f7ce207049bdeaf5ec497aa2335f462658a99dd", // 0.5.2
        "b07909e3a460b0d8b226c014794670793e048b81bfd0183363b7560f5327c157", // 0.5.3
        "ead567aa06145b436c8509e4a31609e1f2b983f26ea1e282199997ca08249b9b", // 0.5.4
        "9a44d40cd38b5c6174ffaba6fa76d97c57f7c8e51f734d798d6ca722aa174723", // 0.5.5
        "a4f9f0b3f1de7e00c75063b9e4ef8a244790091ed2e5b379661dd9a5990ee957", // 0.5.6
        "fb35b31facc14bbc5f01095ca46e4964cbab2ddd3f73414d07a209eaa89ada63", // 0.5.7
        "6adf8b02cc7a325b7ed9442d3d4d52c33da7e7425bfd5b1b6eb760e2902e2f47", // 0.6.0
        "860a3e61917b5788e9ca3c65c0ca1909b51da99ef8a9d938bcc6fe446608593f", // 0.6.1
        "c8d91f2ea8809f3ab25a47db2df2db267f9e62201a594b850519192ad367d092", // 0.6.2
        "cafacf39c00d0b095f47cf669caeff129f0cc53e9b3c1fb44ffcfefcc413a4ab", // 0.7.0
        "4e1cd42e2e3444ee25514ec23843f1989d1690e951ec238cd542b4068419b614", // 0.7.1
    };

    public static bool IsUnsignedSetup(string? sha256) => sha256 is not null && Unsigned.Contains(sha256);

    public static bool IsSetup(Stream file, string publicKey = Updates.PublicKey)
    {
        var tail = Mark.Length + 2;
        if (file.Length <= tail || file.Length > MaxBytes) return false;
        var windows = WindowsSignature(file);
        var fileEnd = windows?.Start ?? file.Length;
        // Windows' signature starts at a multiple of 8 bytes, so up to 7 zeros can come before it.
        var last = new byte[Math.Min(tail + (windows is null ? 0 : 7), fileEnd)];
        file.Position = fileEnd - last.Length;
        file.ReadExactly(last);
        var used = last.Length;
        if (windows is not null) while (used > tail && last[used - 1] == 0) used--;
        if (used < tail) return false;
        var end = last.AsSpan(used - tail, tail);
        if (!end[2..].SequenceEqual(Mark)) return false;
        var size = end[0] | end[1] << 8;
        var program = fileEnd - (last.Length - used) - tail - size;
        if (size is < 8 or > 200 || program <= 0) return false;
        var signature = new byte[size];
        file.Position = program;
        file.ReadExactly(signature);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        file.Position = 0;
        for (var left = program; left > 0;)
        {
            var read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0) return false;
            if (windows is not null)
            {
                Blank(buffer, read, program - left, windows.Value.Checksum, 4);
                Blank(buffer, read, program - left, windows.Value.Directory, 8);
            }
            hash.AppendData(buffer, 0, read);
            left -= read;
        }
        var signed = Encoding.ASCII.GetBytes(Purpose + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        return Updates.VerifySignature(signed, signature, publicKey);
    }

    /// <summary>
    /// Where Windows' signature starts, and the two header fields that signing fills in: the checksum, and where the
    /// signature is. Null when there isn't one that runs exactly to the end of the file.
    /// </summary>
    private static (long Start, long Checksum, long Directory)? WindowsSignature(Stream file)
    {
        var head = new byte[4096];
        file.Position = 0;
        var read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read < 0x40 || head[0] != 'M' || head[1] != 'Z') return null;
        var pe = BitConverter.ToInt32(head, 0x3C);
        if (pe < 0x40 || pe > read - 24 - 240 || BitConverter.ToUInt32(head, pe) != 0x4550) return null;
        var optional = pe + 24;
        var directories = BitConverter.ToUInt16(head, optional) switch { 0x10B => optional + 96, 0x20B => optional + 112, _ => 0 };
        if (directories == 0 || BitConverter.ToUInt32(head, directories - 4) <= 4) return null;
        var directory = directories + 4 * 8;
        long start = BitConverter.ToUInt32(head, directory), length = BitConverter.ToUInt32(head, directory + 4);
        return start > directory && length > 0 && start + length == file.Length ? (start, optional + 64, directory) : null;
    }

    private static void Blank(byte[] buffer, int read, long offset, long field, int length)
    {
        for (var i = Math.Max(field, offset); i < Math.Min(field + length, offset + read); i++) buffer[i - offset] = 0;
    }
}
