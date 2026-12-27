using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FocusGuard.Service;

/// <summary>
/// The fingerprint Windows' app rules know a program file by: the one Windows itself works out, which leaves the
/// signature out. Kept for each file until its size or time changes.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class FileFingerprints
{
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, string? Fingerprint)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hex digits, or null when it couldn't be worked out.</summary>
    public static string? Of(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            if (Known.TryGetValue(path, out var known) && known.Length == file.Length && known.Written == file.LastWriteTimeUtc) return known.Fingerprint;
            var fingerprint = Calculate(path);
            if (Known.Count > 5000) Known.Clear();
            Known[path] = (file.Length, file.LastWriteTimeUtc, fingerprint);
            return fingerprint;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    private static string? Calculate(string path)
    {
        if (!CryptCATAdminAcquireContext2(out var context, IntPtr.Zero, "SHA256", IntPtr.Zero, 0)) return null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            uint size = 0;
            CryptCATAdminCalcHashFromFileHandle2(context, file.SafeFileHandle, ref size, null, 0);
            if (size is 0 or > 128) return null;
            var hash = new byte[size];
            return CryptCATAdminCalcHashFromFileHandle2(context, file.SafeFileHandle, ref size, hash, 0) ? Convert.ToHexString(hash, 0, (int)size) : null;
        }
        finally { CryptCATAdminReleaseContext(context, 0); }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr context, IntPtr subsystem, string algorithm, IntPtr policy, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr context, SafeFileHandle file, ref uint size, byte[]? hash, uint flags);

    [DllImport("wintrust.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr context, uint flags);
}
