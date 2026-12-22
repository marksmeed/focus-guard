# Shows what Windows says about which file a running program came from, after its file or folder has been renamed.
# For information: nothing here fails the build.
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class RunningProgram
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "K32GetMappedFileNameW")] static extern int GetMappedFileName(IntPtr process, IntPtr address, StringBuilder name, int size);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int kind, ref IntPtr value, int size, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    public static string FullName(int id, int flags)
    {
        var process = OpenProcess(0x1000, false, id);
        try
        {
            var size = 32768; var name = new StringBuilder(size);
            return QueryFullProcessImageName(process, flags, name, ref size) ? name.ToString() : "error " + Marshal.GetLastWin32Error();
        }
        finally { CloseHandle(process); }
    }

    public static string MappedName(int id, IntPtr address, uint access)
    {
        var process = OpenProcess(access, false, id);
        try
        {
            var name = new StringBuilder(32768);
            return GetMappedFileName(process, address, name, name.Capacity) > 0 ? name.ToString() : "error " + Marshal.GetLastWin32Error();
        }
        finally { CloseHandle(process); }
    }

    // ProcessImageFileMapping: asks Windows whether an open file is the one the process was started from.
    public static string IsFrom(int id, string path, uint fileAccess, uint access)
    {
        var process = OpenProcess(access, false, id);
        var file = CreateFile(path, fileAccess, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (file == new IntPtr(-1)) return "file error " + Marshal.GetLastWin32Error();
        try { return "0x" + NtQueryInformationProcess(process, 44, ref file, IntPtr.Size, IntPtr.Zero).ToString("X8"); }
        finally { CloseHandle(file); CloseHandle(process); }
    }
}
'@

function Show([string] $when, $process, [IntPtr] $base, [string[]] $files) {
    $id = $process.Id
    Write-Host "RUN   $when (running: $(-not $process.HasExited))"
    Write-Host "RUN     full name: $([RunningProgram]::FullName($id, 0)) | native: $([RunningProgram]::FullName($id, 1))"
    Write-Host "RUN     mapped: $([RunningProgram]::MappedName($id, $base, 0x1000)) | with more access: $([RunningProgram]::MappedName($id, $base, 0x410))"
    foreach ($file in $files) {
        foreach ($access in 0x400, 0x1400, 0x410) {
            Write-Host "RUN     from $file with access $($access.ToString('X'))`: execute $([RunningProgram]::IsFrom($id, $file, 0x100020, $access)) | read $([RunningProgram]::IsFrom($id, $file, 0x120089, $access)) | both $([RunningProgram]::IsFrom($id, $file, 0x1200A9, $access))"
        }
    }
}

$genuine = (Get-Command dotnet).Source
foreach ($what in 'file', 'folder') {
    $work = Join-Path $env:SystemDrive "fgrun-$what"
    New-Item -ItemType Directory -Force "$work\a" | Out-Null
    Copy-Item "$env:WINDIR\System32\ping.exe" "$work\a\one.exe"
    $process = Start-Process "$work\a\one.exe" -ArgumentList '-n 120 127.0.0.1' -WorkingDirectory $env:WINDIR -WindowStyle Hidden -PassThru
    try {
        Start-Sleep -Seconds 2
        $base = $process.MainModule.BaseAddress
        Show "$what`: before" $process $base @("$work\a\one.exe", $genuine)
        if ($what -eq 'file') { Rename-Item "$work\a\one.exe" 'two.exe'; $moved = "$work\a\two.exe" }
        else { Rename-Item "$work\a" 'b'; New-Item -ItemType Directory "$work\a" | Out-Null; $moved = "$work\b\one.exe" }
        Show "$what`: renamed" $process $base @($moved)
        Copy-Item $genuine "$work\a\one.exe"
        Show "$what`: another file in its place" $process $base @("$work\a\one.exe", $moved)
    }
    catch { Write-Host "RUN   $what`: $_" }
    finally {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
        Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
