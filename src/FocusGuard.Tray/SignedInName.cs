using System.Runtime.InteropServices;

namespace FocusGuard.Tray;

/// <summary>What to call the person signed in: the first word of the name on their Windows account, or the account's own name.</summary>
internal static class SignedInName
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo10
    {
        public string? Name, Comment, UserComment, FullName;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr info);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);

    public static string Get()
    {
        // A Microsoft account's own name is often cut short ("samsm"), but its full name isn't.
        if (NetUserGetInfo(null, Environment.UserName, 10, out var info) != 0) return Environment.UserName;
        try
        {
            var full = Marshal.PtrToStructure<UserInfo10>(info).FullName;
            return full?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? Environment.UserName;
        }
        finally { NetApiBufferFree(info); }
    }
}
