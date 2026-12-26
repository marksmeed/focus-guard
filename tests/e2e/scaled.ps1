<#
.SYNOPSIS
  Draws the tray's pages and windows (tools/TrayShots) and Setup's pages (tools/SetupShots) on a screen where Windows makes
  everything bigger, and fails when something is cut off or covers something else. Only for a throwaway test machine.
.PARAMETER Tools
  Folder with both programs in it, published.
.PARAMETER Out
  Folder for the pictures. They are also printed in the log as text (lines starting SHOT).
.PARAMETER Percent
  Windows' display scaling: 100, 125, 150 or 175, if Windows offers that on a screen of this size.
#>
param([Parameter(Mandatory)] [string] $Tools, [Parameter(Mandatory)] [string] $Out, [int] $Percent = 150, [int] $Width = 1920, [int] $Height = 1080)

$ErrorActionPreference = 'Stop'
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Display {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Mode {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; public short Spec, Driver, Size, Extra; public int Fields, X, Y, Turned, Output;
    public short Colour, Duplex, YRes, TT, Collate; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
    public short LogPixels; public int Bits, Width, Height, Flags, Hertz, A, B, C, D, E, F, G, H; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string d, int n, ref Mode m);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref Mode m, int f);
  // 0 when it worked.
  public static int Resolution(int w, int h) {
    var m = new Mode(); m.Size = (short)Marshal.SizeOf(typeof(Mode)); EnumDisplaySettings(null, -1, ref m);
    m.Width = w; m.Height = h; m.Fields = 0x80000 | 0x100000; return ChangeDisplaySettings(ref m, 0); }
  [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint a, int n, IntPtr p, uint f);
  // Steps above the size Windows suggests, which is 100% here: 1 is 125% and 2 is 150%.
  public static void Scaling(int steps) { SystemParametersInfo(0x9F, steps, IntPtr.Zero, 1); }
}
'@
$answer = [Display]::Resolution($Width, $Height)
if ($answer -ne 0) { throw "The screen can't be $Width x $Height ($answer)" }
[Display]::Scaling(($Percent - 100) / 25)
Start-Sleep 4

# A program keeps the size Windows had at sign-in, so Windows is told to give these the size of now.
$layers = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers'
New-Item -Force $layers | Out-Null
$failed = @()
foreach ($name in 'SetupShots', 'TrayShots') {
    $exe = (Resolve-Path (Join-Path $Tools "$name.exe")).Path
    Set-ItemProperty $layers $exe '~ PERPROCESSSYSTEMDPIFORCEON'
    & $exe $Out $Percent
    if ($LASTEXITCODE -ne 0) { $failed += $name }
}
if ($failed) { throw "At $Percent% on $Width x ${Height}: $($failed -join ' and ') found something that doesn't fit (lines starting FAULT)" }
