using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Reads what <see cref="PcFacts"/> puts into words. Only for showing: anyone who is an administrator can change what
/// Windows answers here, so nothing is decided by it. Setup is built with this file too.
/// </summary>
#if NET
[SupportedOSPlatform("windows")]
#endif
internal static class PcFactsReader
{
    private const int MostListed = 6, LongestName = 60;

    public static string Windows()
    {
        try
        {
            // Setup may run as a 32-bit program, which would be shown a different copy.
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(PcFacts.WindowsKey);
            if (key is not null) return PcFacts.Windows(name => key.GetValue(name));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* Say what is known without it. */ }
        return $"Windows {Environment.OSVersion.Version}";
    }

    /// <summary>The antivirus in Windows Security's list. Null when Windows gives no list (Windows Server has none) or takes too long.</summary>
    public static List<(string Name, string? State)>? Antivirus()
    {
        List<(string Name, string? State)>? found = null;
        // On a thread of its own, because Windows Security may be hung on a PC that is in trouble.
        var look = new Thread(() =>
        {
            try { found = Listed(); }
            catch (Exception) { /* No list. */ }
        }) { IsBackground = true };
        look.Start();
        return look.Join(TimeSpan.FromSeconds(3)) ? found : null;
    }

    private static List<(string Name, string? State)> Listed()
    {
        var type = Type.GetTypeFromCLSID(new Guid("17072F7B-9ABE-4A74-A261-1EB76B55107A"), throwOnError: true)!;
        var list = (IWSCProductList)Activator.CreateInstance(type)!;
        list.Initialize(4); // WSC_SECURITY_PROVIDER_ANTIVIRUS
        list.GetCount(out var count);
        var found = new List<(string Name, string? State)>();
        for (var i = 0; i < Math.Min(count, MostListed); i++)
        {
            list.GetItem((uint)i, out var product);
            product.GetProductName(out var name);
            name = Regex.Replace(name ?? "", @"[\s\p{C}]+", " ").Trim();
            if (name.Length == 0) continue;
            if (name.Length > LongestName) name = name.Substring(0, LongestName);
            product.GetProductState(out var state);
            found.Add((name, state switch { 0 => "on", 1 => "off", 2 => "paused", 3 => "out of date", _ => null }));
        }
        return found;
    }

    // From Windows' iwscapi.h. The methods are in the order Windows has them in.
    [ComImport, Guid("722A338C-6E8E-4E72-AC27-1417FB0C81C2"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWSCProductList
    {
        void Initialize(int provider);
        void GetCount(out int count);
        void GetItem(uint index, [MarshalAs(UnmanagedType.Interface)] out IWscProduct product);
    }

    [ComImport, Guid("8C38232E-3A45-4A27-92B0-1A16A975F669"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWscProduct
    {
        void GetProductName([MarshalAs(UnmanagedType.BStr)] out string? name);
        void GetProductState(out int state);
    }
}
