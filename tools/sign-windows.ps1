<#
Signs FocusCollie's files for Windows, so it shows who made them. Run it on the PC with SimplySign Desktop signed in.
See tools/make-release.sh for when.

  .\sign-windows.ps1 C:\path\FocusGuard                     every program file in the folder that nobody has signed
  .\sign-windows.ps1 C:\path\FocusGuard-Setup-0.9.0.exe     one file

Files that are already signed, such as Microsoft's, are left alone. Needs signtool.exe from the Windows SDK.
#>
param(
    [Parameter(Mandatory)] [string] $Path,
    # Part of the name on the certificate.
    [string] $Publisher = 'Open Source Developer',
    [string] $TimestampUrl = 'http://time.certum.pl'
)
$ErrorActionPreference = 'Stop'

$signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $signtool) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $signtool) { throw 'signtool.exe was not found. Install the Windows SDK Signing Tools.' }

$certificates = @(Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -like "*$Publisher*" -and $_.NotAfter -gt (Get-Date) })
if ($certificates.Count -ne 1) {
    throw "Found $($certificates.Count) certificates for '$Publisher', and one is needed. Is SimplySign Desktop signed in?"
}
$thumbprint = $certificates[0].Thumbprint

$files = @(Get-ChildItem -LiteralPath $Path -Recurse -File | Where-Object { $_.Extension -in '.exe', '.dll', '.ps1' } |
    Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -eq 'NotSigned' } | ForEach-Object FullName)
if ($files.Count -eq 0) { throw 'There is nothing to sign: every file already has a signature.' }

# The timestamp keeps the signature good after the certificate runs out.
& $signtool sign /sha1 $thumbprint /fd sha256 /tr $TimestampUrl /td sha256 /d FocusCollie /du https://focuscollie.uk $files
if ($LASTEXITCODE -ne 0) { throw "signtool stopped with code $LASTEXITCODE. Don't release these files." }

foreach ($file in $files) {
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid') { throw "$file isn't signed properly: $($signature.StatusMessage)" }
    if ($signature.SignerCertificate.Thumbprint -ne $thumbprint) { throw "$file was signed with another certificate." }
    if (-not $signature.TimeStamperCertificate) { throw "$file has no timestamp." }
}
# Also the files that already had one: a damaged signature counts as signed above, but Windows won't accept it.
$bad = @(Get-ChildItem -LiteralPath $Path -Recurse -File | Where-Object { $_.Extension -in '.exe', '.dll', '.ps1' } |
    Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -ne 'Valid' } | ForEach-Object FullName)
if ($bad.Count -gt 0) { throw "Don't release these. Windows doesn't accept the signature on: $($bad -join ', ')" }
Write-Host "Signed $($files.Count) files as $($certificates[0].Subject)"
