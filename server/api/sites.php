<?php
// FocusGuard: the name of one website that is on none of FocusGuard's lists, sent by a PC whose parent said yes to that (see
// UnknownSites.cs and site-lookups.php). Nothing here says whose PC it was: the address it came from is never read or
// saved, only the day is kept, and websites are not linked to each other.

require __DIR__ . '/site-lookups.php';

header('Content-Type: application/json');
header('Cache-Control: no-store');

const SITES_AN_HOUR = 1200;     // From everyone together, as nobody is told apart.

function reply(int $status, string $error = ''): void {
    http_response_code($status);
    echo json_encode($status === 200 ? ['ok' => true] : ['ok' => false, 'error' => $error]);
    exit;
}

if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, 'POST only');
$sent = json_decode((string)file_get_contents('php://input', false, null, 0, 300), true, 2);
$again = ($sent['again'] ?? null) === true; // A parent said that the answer is wrong.
if (!is_array($sent) || !is_string($sent['site'] ?? null) || !isSiteName($sent['site']) || count($sent) !== ($again ? 2 : 1)) reply(400, 'Not a website');
$site = $sent['site'];
if (!is_dir(programsFolder())) @mkdir(programsFolder(), 0700, true);

// How many came in this hour, and nothing about where from.
$hour = @fopen(programsFolder() . '/sites-hour', 'c+');
if (!$hour || !flock($hour, LOCK_EX)) reply(500, 'Could not save it');
[$counted, $n] = array_pad(explode('|', (string)stream_get_contents($hour)), 2, '0');
$n = $counted === gmdate('Y-m-d H') ? (int)$n : 0;
if ($n >= SITES_AN_HOUR) reply(429, 'Try again later');
ftruncate($hour, 0);
rewind($hour);
fwrite($hour, gmdate('Y-m-d H') . '|' . ($n + 1));
fclose($hour);

$new = false;
$saved = changeSites(function ($names, $kinds) use ($site, $again, &$new) {
    $known = $kinds[siteCode($site)] ?? null;
    $old = gmdate('Y-m-d', time() - UNCLEAR_AGAIN_AFTER * 86400);
    // A second look settles it, so nobody can have the same website looked up over and over.
    $wanted = $known === null || ($known['kind'] === 'unclear' && $known['day'] < $old) || ($again && $known['by'] !== 'second look');
    if (!$wanted) return [$names, $kinds];
    // Only for one with an answer, or anybody could keep a website from the filter by asking for a second look first.
    $again = $again && $known !== null;
    $new = !isset($names[$site]) && !$again;
    if (!isset($names[$site]) && count($names) >= MOST_SITES_WAITING) {
        // One that was sent only once makes room, so nobody can fill the list and keep everyone else out.
        $once = array_keys(array_filter($names, fn($w) => $w['count'] < 2 && empty($w['again'])));
        if ($once === []) return [$names, $kinds];
        unset($names[$once[array_rand($once)]]);
    }
    $names[$site] = ['first' => $names[$site]['first'] ?? gmdate('Y-m-d'), 'count' => ($names[$site]['count'] ?? 0) + 1] + ($again || !empty($names[$site]['again']) ? ['again' => true] : []);
    return [$names, $kinds];
});
if (!$saved) reply(500, 'Could not save it');
echo json_encode(['ok' => true]);
finishReply();

// Also when the list was full. It was asked already about one whose answer is said to be wrong.
if ($new && filterSaysAdult($site) === true)
    changeSites(function ($names, $kinds) use ($site) {
        unset($names[$site]);
        if (($kinds[siteCode($site)]['kind'] ?? 'unclear') === 'unclear') unset($kinds[siteCode($site)]);
        $kinds[siteCode($site)] ??= ['kind' => 'porn', 'day' => gmdate('Y-m-d'), 'by' => 'filter'];
        return [$names, $kinds];
    });
startSiteLookupIfDue();
