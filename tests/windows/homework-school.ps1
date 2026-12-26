# Part of homework.ps1: a pretend GO 4 Schools and Microsoft sign-in, on this machine only. Everything on it is made up.
$ErrorActionPreference = 'Stop'
$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add('https://+:443/')
$listener.Start()
$sessions = [System.Collections.Generic.HashSet[string]]::new()
$known = $true # Whether Microsoft still knows the child it remembered.
$state = @{ page = ''; signIns = 0; reads = 0; twice = 0 }
$school = 'https://www.go4schools.com'
$microsoft = 'https://login.microsoftonline.com'
$whole = 'style="position:fixed;inset:0;width:100%;height:100%;font-size:40px"'

$choose = @"
<form method="post" action="/sso/external"><input type="hidden" name="token" value="x"><button type="submit" name="provider" value="Microsoft" id="microsoft-sign-in-button" $whole>Sign in with Microsoft</button></form>
<form method="post" action="/sso/account/login"><input name="email"><input type="password" name="password"><button type="submit">Sign in with GO</button></form>
"@
$rows = @(@(1, 'English', 'Read chapter two'), @(2, 'Science', 'Finish the worksheet')) | ForEach-Object {
    $due = (Get-Date).AddDays($_[0]).ToString('d MMM yyyy', [Globalization.CultureInfo]::InvariantCulture)
    "<tr><td></td><td>$due</td><td><span>$($_[1])</span></td><td><a href='#'>$($_[2])</a></td><td></td><td></td><td></td><td><input type='checkbox' data-homework-id='$($_[0])'></td></tr>"
}
# This week has nothing left, so the next one has to be looked at too, up to its end.
$weeks = 0, 7, 14 | ForEach-Object {
    $monday = (Get-Date).Date.AddDays(-(([int] (Get-Date).DayOfWeek + 6) % 7) + $_)
    $english = [Globalization.CultureInfo]::InvariantCulture
    $shown = "$($monday.ToString('ddd, d MMM yyyy', $english)) - $($monday.AddDays(4).ToString('ddd, d MMM yyyy', $english))"
    $closed = $_ -eq 0
    $days = 'Mo', 'Tu', 'We', 'Th', 'Fr' | ForEach-Object {
        $cells = if ($closed) { '<div class="border timetable-cell closed">Closed</div>' } else {
            '<div id="periods" style="display:contents"><div class="timetable-cell"><div><span class="text-muted">08:50</span><div class="text-muted timetable-cell-to">09:50</div><div class="timetable-subjectGroup-detail">Drama</div><div class="timetable-subjectGroup-detail">9X/Dr1</div><div class="timetable-content-detail"><span>A Teacher</span></div><div class="timetable-room">D1</div></div></div><div class="timetable-cell-gap"></div></div>' }
        "<div class='d-flex'><div class='timetable-cell text-center'>$_</div>$cells</div>"
    }
    "<h3>$shown</h3><button type='button' title='Next week'>Next</button><div class='card'><div class='card-body'>$($days -join '')</div></div>"
}
$students = @"
<a id="homework-tab" role="tab" href="#homework">Homework</a><div id="homework"></div>
<a id="timetable-tab" role="tab" href="#timetable">Timetable</a><form><div id="timetableContainer"></div></form>
<script>
const weeks = $(ConvertTo-Json @($weeks) -Compress); let week = 0;
function showWeek() { setTimeout(() => {
  const at = document.getElementById('timetableContainer'); at.innerHTML = weeks[week];
  at.querySelector('button').addEventListener('click', () => { week++; showWeek(); }); }, 1300); }
document.getElementById('timetable-tab').addEventListener('click', showWeek);
</script>
<script>document.getElementById('homework-tab').addEventListener('click', () => setTimeout(() => {
  document.getElementById('homework').innerHTML = ``<div id="homework-pane-1"><table class="homework-details"><tbody>$($rows -join '')</tbody></table></div>``; }, 700));</script>
"@

while ($listener.IsListening) {
    $context = $listener.GetContext()
    $request, $response = $context.Request, $context.Response
    try {
        $cookies = "$($request.Headers['Cookie'])" -split ';\s*'
        $session = @($cookies | Where-Object { $_ -like 'go=*' })
        $remembered = $known -and $cookies -contains 'remembered=yes'
        $html = $null; $to = $null; $page = $null
        switch -Wildcard ("$($request.Url.Host)$($request.Url.AbsolutePath)") {
            'www.go4schools.com/test/forget*' {
                $sessions.Clear()
                if ($request.Url.AbsolutePath -like '*all') { $known = $false }
                $html = 'ok'; break
            }
            'www.go4schools.com/test/state' { $response.ContentType = 'application/json'; $html = $state | ConvertTo-Json -Compress; break }
            'www.go4schools.com/students/*' {
                if ($session.Count -gt 1) { $state.twice++ }
                if ($session.Count -and $sessions.Contains($session[0].Substring(3))) { $state.reads++; $page = 'students'; $html = $students }
                else { $to = "$school/sso/account/login?site=Student" }
                break
            }
            'www.go4schools.com/sso/account/login' { $page = 'choose'; $html = $choose; break }
            'www.go4schools.com/sso/external' { $to = "$microsoft/common/authorize"; break }
            'www.go4schools.com/sso/back' {
                $id = [Guid]::NewGuid().ToString('N')
                $sessions.Add($id) | Out-Null
                $state.signIns++
                $response.AppendHeader('Set-Cookie', "go=$id; path=/; secure; HttpOnly; SameSite=Lax") # No date: it ends with the browser.
                $to = "$school/students/default.aspx"; break
            }
            'login.microsoftonline.com/common/authorize' {
                if ($remembered) { $to = "$school/sso/back" }
                else { $page = 'microsoft'; $html = "<a href='https://mysignins.microsoft.com/register' $whole>Sign in</a>" }
                break
            }
            'mysignins.microsoft.com/register' { $page = 'second step'; $html = "<a href='$microsoft/common/skip' $whole>Skip setup</a>"; break }
            'login.microsoftonline.com/common/skip' {
                $response.AppendHeader('Set-Cookie', 'remembered=yes; path=/; secure; HttpOnly; SameSite=None; Max-Age=7776000')
                $to = "$school/sso/back"; break
            }
            default { $response.StatusCode = 404; $html = '' }
        }
        if ($page) { $state.page = $page }
        if ($to) { $response.StatusCode = 302; $response.RedirectLocation = $to }
        else {
            if (-not $response.ContentType) { $response.ContentType = 'text/html; charset=utf-8' }
            $bytes = [Text.Encoding]::UTF8.GetBytes($html)
            $response.OutputStream.Write($bytes, 0, $bytes.Length)
        }
    } catch { [Console]::Error.WriteLine("$_") }
    finally { try { $response.Close() } catch { } }
}
