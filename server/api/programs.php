<?php
// FocusGuard: the name of one program that FocusGuard doesn't know, sent by a PC whose parent said yes to that (see
// UnknownPrograms.cs). Kept as a list of programs with how many times each was sent, outside public_html, so it can be
// found out what they do. Nothing here says whose PC it was: the address it came from is never read or saved, only the
// day is kept, and programs are not linked to each other. A name nobody has looked up starts a look-up (see lookups.php).

require __DIR__ . '/lookups.php';

header('Content-Type: application/json');
header('Cache-Control: no-store');

const MOST_AN_HOUR = 600;       // From everyone together, as nobody is told apart.
const MOST_PROGRAMS = 20000;
const MOST_OF_EACH = 5;         // Versions and fingerprints kept for one program.
const SENT = ['company', 'folder', 'name', 'sha256', 'version'];
const MORE = ['folders', 'opener', 'original', 'product'];  // Sent as well by newer versions. Any of them can be empty.
const FOLDERS = ['Microsoft Store', 'Program Files', 'Windows', 'ProgramData', 'AppData', 'Another folder'];

function reply(int $status, string $error = ''): void {
    http_response_code($status);
    echo json_encode($status === 200 ? ['ok' => true] : ['ok' => false, 'error' => $error]);
    exit;
}

if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, 'POST only');
$body = (string)file_get_contents('php://input', false, null, 0, 8001);
if (strlen($body) > 8000) reply(400, 'Too long');
$sent = json_decode($body, true, 2);
if (!is_array($sent)) reply(400, 'Not a program');
$given = array_keys($sent);
sort($given);
$all = array_merge(SENT, MORE);
sort($all);
if (($given !== SENT && $given !== $all) || array_filter($sent, fn($v) => !is_string($v))) reply(400, 'Not a program');

// The PC leaves these out already. Anyone can write to this address, so it is checked again.
$text = fn(string $s, int $most = 120): bool => mb_strlen($s) >= 2 && mb_strlen($s) <= $most && $s === trim($s) && !preg_match('/[\p{C}@\\\\]/u', $s);
if (!mb_check_encoding($body, 'UTF-8') || !$text($sent['name']) || str_contains($sent['name'], '/') || // A company can be an "A/S".
     !$text($sent['company'])) reply(400, 'Not a program name');
if (!preg_match('/^(\d{1,9}(\.\d{1,9}){0,3})?\z/', $sent['version']) || !in_array($sent['folder'], FOLDERS, true) ||
    !preg_match('/^[0-9a-f]{64}\z/', $sent['sha256'])) reply(400, 'Not a program');
$more = array_filter(array_intersect_key($sent, array_flip(MORE)), fn($v) => $v !== '');
foreach ($more as $what => $value)
    if (!$text($value, $what === 'folders' ? 200 : 120) || ($what === 'folders' ? substr_count($value, '/') > 3 : str_contains($value, '/'))) reply(400, 'Not a program');

$folder = programsFolder();
if (!is_dir($folder)) @mkdir($folder, 0700, true);
$lock = @fopen($folder . '/lock', 'c+');
if (!$lock || !flock($lock, LOCK_EX)) reply(500, 'Could not save it');

// How many came in this hour, and nothing about where from.
$hour = gmdate('Y-m-d H');
[$counted, $n] = array_pad(explode('|', (string)stream_get_contents($lock)), 2, '0');
$n = $counted === $hour ? (int)$n : 0;
if ($n >= MOST_AN_HOUR) reply(429, 'Try again later');
ftruncate($lock, 0);
rewind($lock);
fwrite($lock, $hour . '|' . ($n + 1));

$list = readList('programs.json');
if ($list === null) reply(500, 'Could not read the list');
$key = mb_strtolower($sent['name'] . '|' . $sent['company']);
if (!isset($list[$key]) && count($list) >= MOST_PROGRAMS) reply(429, 'The list is full');
$program = $list[$key] ?? ['name' => $sent['name'], 'company' => $sent['company'], 'first' => gmdate('Y-m-d'), 'count' => 0, 'versions' => [], 'folders' => [], 'sha256' => []];
$program['count']++;
// Kept under "more", which also tells that a program nothing was found out about is worth another look (see lookups.php).
foreach (['products' => 'product', 'originals' => 'original', 'folderNames' => 'folders', 'openers' => 'opener'] as $what => $sentAs)
    if (isset($more[$sentAs]) && !in_array($more[$sentAs], $program['more'][$what] ?? [], true) && count($program['more'][$what] ?? []) < MOST_OF_EACH) $program['more'][$what][] = $more[$sentAs];
foreach (['versions' => $sent['version'], 'folders' => $sent['folder'], 'sha256' => $sent['sha256']] as $what => $value)
    if ($value !== '' && !in_array($value, $program[$what], true) && count($program[$what]) < MOST_OF_EACH) $program[$what][] = $value;
$list[$key] = $program;
// In order of name, so the order they came in can't be seen.
ksort($list, SORT_STRING);
if (!writeWhole($folder . '/programs.json', json_encode($list, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_PRETTY_PRINT))) reply(500, 'Could not save it');
flock($lock, LOCK_UN);
echo json_encode(['ok' => true]);
finishReply();
startLookupIfDue();
