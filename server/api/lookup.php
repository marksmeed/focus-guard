<?php
// FocusGuard: for the look-up that finds out what unknown programs do (see lookups.php). It needs a password.
//   GET              Names nobody has looked up yet, up to 20, and how many there are in all.
//   POST             Answers. They are checked, saved in fg-programs/answers.json and signed for the PCs.
//   GET, POST ?sites   The same for websites: their names, and one word for the kind of each (see site-lookups.php).
//   POST ?list=...   A newer version of a list that was already signed with FocusGuard's own key, to put on the website.
//
// The names were written by whoever sent them, so neither they nor the answers are trusted: an answer is a description and
// a suggestion for a parent. It is signed with a key that PCs accept for descriptions only, and nothing here can make a PC
// leave a program open. An answer of "open" or "block" is published as "choose", and is kept as it is for a person to decide
// on. Only names nobody has looked up get an answer, so a misleading name can't change the others. To correct one, a person
// takes it out of answers.json.

require __DIR__ . '/lookups.php';
require __DIR__ . '/site-lookups.php';

const AT_ONCE = 20;
const MOST_PUBLISHED = 3000;    // The newest ones. PCs refuse a file over 2 MB.
const GROUPS = ['games', 'videos', 'social'];
const LISTS = ['known-programs', 'app-categories'];
// The same as Updates.PublicKey in the app.
const LIST_KEY = "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAECl5C8ndJsacbG0TXyyLCmXb4TZIj\nIQiUq+xPhdzKjfgWvtoAJMPodEphblk3J72XnmBf6NK42yKYdPZ59m9kzQ==\n-----END PUBLIC KEY-----\n";

header('Content-Type: application/json');
header('Cache-Control: no-store');

function reply(int $status, array $more = []): void {
    http_response_code($status);
    echo json_encode(['ok' => $status === 200] + $more, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    exit;
}

$settings = lookupSettings();
// Some hosting takes "Authorization" away before PHP sees it.
$given = $_SERVER['HTTP_X_LOOKUP_PASSWORD'] ?? preg_replace('/^Bearer /', '', $_SERVER['HTTP_AUTHORIZATION'] ?? '');
if (empty($settings['password_sha256']) || !hash_equals(strtolower($settings['password_sha256']), hash('sha256', $given))) reply(403, ['error' => 'Wrong password']);
if (isset($_GET['sites'])) answerSiteLookup();

if ($_SERVER['REQUEST_METHOD'] === 'GET') {
    $left = unanswered();
    $most = max(0, min(AT_ONCE, NAMES_A_DAY - handedOut()));
    // Half are the ones sent most often and half the newest, so one name sent over and over can't hold up the others.
    // Mixed first, so that names from the same day don't always go in order of the alphabet.
    $keys = array_map('strval', array_keys($left));
    shuffle($keys);
    $newest = $keys;
    usort($keys, fn($a, $b) => $left[$b]['count'] <=> $left[$a]['count']);
    usort($newest, fn($a, $b) => $left[$b]['first'] <=> $left[$a]['first']);
    $some = array_slice($keys, 0, intdiv($most + 1, 2));
    $some = array_slice(array_values(array_unique(array_merge($some, $newest))), 0, $most);
    handedOut(count($some));
    noteFetched();
    $names = [];
    foreach (array_map(fn($key) => [$key, $left[$key]], $some) as [$key, $p])
        $names[] = ['key' => $key, 'name' => $p['name'], 'company' => $p['company'], 'folders' => $p['folders'], 'versions' => $p['versions'], 'sha256' => $p['sha256']] + ($p['more'] ?? []);
    reply(200, ['names' => $names, 'waiting' => count($left)]);
}
if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, ['error' => 'GET or POST']);

$body = (string)file_get_contents('php://input', false, null, 0, 1048577);
$sent = strlen($body) <= 1048576 && mb_check_encoding($body, 'UTF-8') ? json_decode($body, true, 5) : null;
if (!is_array($sent)) reply(400, ['error' => 'Not JSON']);

if (isset($_GET['list'])) {
    $name = $_GET['list'];
    if (!in_array($name, LISTS, true)) reply(400, ['error' => 'No such list']);
    $data = base64_decode(is_string($sent['data'] ?? null) ? $sent['data'] : '', true);
    $signature = base64_decode(is_string($sent['signature'] ?? null) ? $sent['signature'] : '', true);
    if (!$data || !$signature || openssl_verify($data, $signature, LIST_KEY, OPENSSL_ALGO_SHA256) !== 1) reply(400, ['error' => 'Not signed with the right key']);
    $file = dirname(__DIR__) . "/updates/$name.json";
    $lock = fopen(programsFolder() . '/list-lock', 'c');
    flock($lock, LOCK_EX);
    [$new, $live] = [json_decode($data, true), json_decode((string)@file_get_contents($file), true)];
    // The lists don't all say which they are, so a list must look like the one it replaces.
    if (!is_array($new) || !is_array($live) || !is_int($new['version'] ?? null) || !is_int($live['version'] ?? null) ||
        ($new['kind'] ?? '') !== ($live['kind'] ?? '') || array_diff_key($live, $new)) reply(400, ['error' => 'Not that list']);
    if ($new['version'] <= $live['version']) reply(409, ['error' => "Version {$live['version']} is already there"]);
    // A PC that asks between the two finds a signature that doesn't fit, and tries again.
    if (!writeWhole("$file.sig", $signature) || !writeWhole($file, $data)) reply(500, ['error' => 'Could not save it']);
    reply(200, ['version' => $new['version']]);
}

$given = $sent['answers'] ?? null;
if (!is_array($given) || !array_is_list($given) || count($given) < 1 || count($given) > AT_ONCE * 2) reply(400, ['error' => 'Send 1 to ' . AT_ONCE * 2 . ' answers']);
$lock = fopen(programsFolder() . '/answers-lock', 'c');
flock($lock, LOCK_EX);
[$programs, $answers] = [readList('programs.json'), readList('answers.json')];
if ($programs === null || $answers === null) reply(500, ['error' => 'Could not read the lists']);

/** What is wrong with an answer, or null. */
function wrong($a, array $programs): ?string {
    if (!is_array($a) || array_filter($a, fn($v) => !is_string($v)) || array_diff(array_keys($a), ['key', 'what', 'suggest', 'group', 'source'])) return 'only key, what, suggest, group and source, as text';
    if (!isset($a['key']) || !isset($programs[$a['key']])) return 'no program with that key';
    $suggest = $a['suggest'] ?? '';
    if (!in_array($suggest, ['open', 'times', 'block', 'choose', 'unknown'], true)) return 'suggest open, times, block, choose or unknown';
    if ($suggest === 'times' ? !in_array($a['group'] ?? '', GROUPS, true) : isset($a['group'])) return 'a group goes with times, and only then: ' . implode(', ', GROUPS);
    if ($suggest === 'unknown') return isset($a['what']) ? 'unknown has no description' : null;
    $what = $a['what'] ?? '';
    if (mb_strlen($what) < 10 || mb_strlen($what) > 200 || $what !== trim($what) || preg_match('/[\p{C}<>@\\\\]/u', $what)) return 'the description must be 10 to 200 characters on one line';
    // Parents read this as FocusGuard's own words, so it can't send them anywhere.
    if (preg_match('#://|www\.|\b[\w-]+\.(com|net|org|io|co|uk|info|app|dev|me|ly|gg|ru|xyz|top)\b|(\d[\s().+-]*){7,}#iu', $what)) return 'no addresses or phone numbers in the description';
    if (!preg_match('#^https://[^\s<>"]{4,500}\z#', $a['source'] ?? '')) return 'say where it was found, as an https address';
    return null;
}

$errors = [];
foreach ($given as $i => $a) if ($e = wrong($a, $programs)) $errors[] = "Answer $i: $e";
if ($errors) reply(400, ['error' => 'Nothing was saved', 'errors' => $errors]);
$left = unanswered();
$saved = 0;
foreach ($given as $a) {
    if (!isset($left[$a['key']])) continue; // Perhaps another look-up was just before this one.
    unset($left[$a['key']]);
    $saved++;
    $answers[$a['key']] = ['what' => $a['what'] ?? '', 'suggest' => $a['suggest'], 'group' => $a['group'] ?? '', 'source' => $a['source'] ?? '', 'day' => gmdate('Y-m-d')] +
        (empty($programs[$a['key']]['more']) ? [] : ['more' => true]); // Looked up with all that was sent, so once is enough.
}
if ($saved === 0) reply(200, ['saved' => 0, 'waiting' => count($left)]);

$public = $answers;
uasort($public, fn($a, $b) => $b['day'] <=> $a['day']);
$public = array_map(fn($a) => array_filter(['what' => $a['what'], 'suggest' => in_array($a['suggest'], ['open', 'block'], true) ? 'choose' : $a['suggest'], 'group' => $a['group']], fn($v) => $v !== ''),
    array_slice($public, 0, MOST_PUBLISHED, true));
ksort($public, SORT_STRING);
$old = json_decode((string)@file_get_contents(programsFolder() . '/answers-signed.json'), true);
$last = json_decode((string)base64_decode($old['data'] ?? ''), true)['version'] ?? 0;
$data = json_encode(['kind' => 'program-answers', 'version' => max(time(), $last + 1), 'answers' => $public], JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
$key = openssl_pkey_get_private((string)@file_get_contents($settings['answers_key'] ?? ''));
if (!$key || !openssl_sign($data, $signature, $key, OPENSSL_ALGO_SHA256)) reply(500, ['error' => 'Could not sign the answers']);

if (!writeWhole(programsFolder() . '/answers.json', json_encode($answers, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_PRETTY_PRINT)) ||
    !writeWhole(programsFolder() . '/answers-signed.json', json_encode(['data' => base64_encode($data), 'signature' => base64_encode($signature)]))) reply(500, ['error' => 'Could not save them']);
reply(200, ['saved' => $saved, 'waiting' => count($left)]);
