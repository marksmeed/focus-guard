# Part of homework.ps1: another program that tries to open a page with a sign-in folder. Says in a file how that went.
param([Parameter(Mandatory)] [string] $Build, [Parameter(Mandatory)] [string] $Folder, [Parameter(Mandatory)] [string] $Result, [switch] $Alone)

$ErrorActionPreference = 'Stop'
$said = @{ opened = $false; browser = 0; error = '' }
function Wait-For($task, [string] $what) {
    for ($until = (Get-Date).AddSeconds(45); -not $task.IsCompleted; Start-Sleep -Milliseconds 50) {
        [System.Windows.Forms.Application]::DoEvents()
        if ((Get-Date) -gt $until) { throw "$what never finished" }
    }
    $task.GetAwaiter().GetResult()
}
try {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -Path (Join-Path $Build 'Microsoft.Web.WebView2.Core.dll')
    $loader = Get-ChildItem $Build -Recurse -Filter WebView2Loader.dll | Sort-Object { $_.FullName -notmatch 'x64' } | Select-Object -First 1
    [Microsoft.Web.WebView2.Core.CoreWebView2Environment]::SetLoaderDllFolderPath($loader.DirectoryName)
    $none = [NullString]::Value
    $options = [Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions]::new($none, $none, $none, $false, $null)
    $options.AreBrowserExtensionsEnabled = $false
    $options.ExclusiveUserDataFolderAccess = [bool] $Alone
    $form = [System.Windows.Forms.Form]::new()
    $environment = Wait-For ([Microsoft.Web.WebView2.Core.CoreWebView2Environment]::CreateAsync($none, $Folder, $options)) 'The environment'
    $said.step = 'page'
    $page = Wait-For ($environment.CreateCoreWebView2ControllerAsync($form.Handle)) 'The page'
    $said.opened = $true
    $said.browser = $page.CoreWebView2.BrowserProcessId
    $page.Close()
}
catch { $said.error = "$($_.Exception.GetBaseException().Message)" }
$said | ConvertTo-Json -Compress | Set-Content $Result
