# Lists the certificate authorities that Microsoft's public list trusts for signing programs, one per line: the SHA-256
# fingerprint, a space and the name. Run on Windows with internet. To update FocusGuard's copy:
#   ./tools/code-signing-roots.ps1 | Set-Content src/FocusGuard.Core/code-signing-roots.txt
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class FgCert {
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CertGetEnhancedKeyUsage(IntPtr cert, uint flags, IntPtr usage, ref uint size);
    // The purposes Windows gives the certificate, or null when it has no limits.
    public static string[] Purposes(IntPtr cert) {
        uint size = 0;
        if (!CertGetEnhancedKeyUsage(cert, 4, IntPtr.Zero, ref size)) return null; // 4 = Windows' own setting, not the certificate's
        var buffer = Marshal.AllocHGlobal((int)size);
        try {
            if (!CertGetEnhancedKeyUsage(cert, 4, buffer, ref size)) return null;
            var names = new string[Marshal.ReadInt32(buffer)];
            var list = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            for (var i = 0; i < names.Length; i++) names[i] = Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(list, i * IntPtr.Size));
            return names;
        } finally { Marshal.FreeHGlobal(buffer); }
    }
}
'@
$file = Join-Path ([IO.Path]::GetTempPath()) "roots-$PID.sst"
certutil.exe -f -generateSSTFromWU $file | Out-Null
if ($LASTEXITCODE -ne 0) { throw "certutil could not fetch Microsoft's list ($LASTEXITCODE)" }
try {
    $all = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
    $all.Import($file)
    $lines = foreach ($cert in $all) {
        $purposes = [FgCert]::Purposes($cert.Handle)
        if ($null -ne $purposes -and $purposes -notcontains '1.3.6.1.5.5.7.3.3') { continue } # code signing
        $sha = [Security.Cryptography.SHA256]::Create()
        $print = ($sha.ComputeHash($cert.RawData) | ForEach-Object { $_.ToString('X2') }) -join ''
        $name = $cert.GetNameInfo('SimpleName', $false) -replace '[^\x20-\x7E]', '?'
        "$print $name"
    }
    '# Certificate authorities Microsoft trusts for signing programs. Written by tools/code-signing-roots.ps1.'
    $lines | Sort-Object -Unique
} finally { Remove-Item $file -ErrorAction SilentlyContinue }
