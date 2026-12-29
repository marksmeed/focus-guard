<?php
// How many people use FocusGuard: a private page for whoever runs the server, and the daily job that keeps its totals.
//
// It counts from the hosting's own access logs (the monthly .gz copies cPanel keeps in ~/logs) and the relay's database.
// Only a total for each day is saved. No internet address, id or anything else about a family is.
//
// Keep this file outside public_html, with config.php beside it (made by "setup"). The page itself is one line of PHP at
// an address of your own: <?php require '/home/<user>/fg-stats/stats.php';
//   php stats.php setup     makes config.php; reads the page's password from standard input
//   php stats.php count     brings the totals up to date; run it once a day, because cPanel removes last month's logs
//   php stats.php count you@example.com     and then emails a short summary there

declare(strict_types=1);

const GITHUB_LIST = 'https://api.github.com/meta';
const LIST_SECONDS = 72000;       // the list of GitHub's addresses is fetched again after 20 hours
const SIGNED_IN_SECONDS = 2592000;
const COUNTING = 2;              // raise it when days are counted differently, so the days still in the logs are counted again
const SAME_START_SECONDS = 120;  // two checks that put a PC's start this close together came from one start
const TRIES_EACH = 10;            // wrong passwords an hour from one connection
const TRIES_ALL = 50;             // and from everyone
const ROBOTS = '/bot|crawl|spider|slurp|scan|preview|externalhit|curl|wget|python|powershell|http-client|okhttp|headless/i';

/** The part of an address that stands for one home: an IPv6 connection has a whole /64 to itself. */
function home(string $address): ?string {
    $raw = @inet_pton($address);
    if ($raw === false) return null;
    return strlen($raw) === 16 ? substr($raw, 0, 8) : $raw;
}

/** @param string[] $ranges Such as "192.0.2.0/24". Returned so that looking one address up is quick. */
function rangeTable(array $ranges): array {
    $table = [];
    foreach ($ranges as $range) {
        [$address, $bits] = explode('/', $range) + [1 => ''];
        $raw = @inet_pton($address);
        if ($raw === false || !ctype_digit($bits)) continue;
        $table[strlen($raw)][(int)$bits][masked($raw, (int)$bits)] = true;
    }
    return $table;
}

function masked(string $raw, int $bits): string {
    $mask = str_repeat("\xff", intdiv($bits, 8));
    if ($bits % 8) $mask .= chr(0xff << (8 - $bits % 8) & 0xff);
    return $raw & str_pad($mask, strlen($raw), "\0");
}

function inRanges(string $address, array $table): bool {
    $raw = @inet_pton($address);
    if ($raw === false) return false;
    foreach ($table[strlen($raw)] ?? [] as $bits => $starts) if (isset($starts[masked($raw, $bits)])) return true;
    return false;
}

/**
 * Where GitHub's test computers connect from. Every test run installs FocusGuard on a new one, and without this they would
 * be most of the count. Null if the list was never fetched.
 */
function githubRanges(string $dir, string $url): ?array {
    $file = "$dir/github.json";
    if (!is_file($file) || filemtime($file) < time() - LIST_SECONDS) {
        $curl = curl_init($url);
        curl_setopt_array($curl, [CURLOPT_RETURNTRANSFER => true, CURLOPT_TIMEOUT => 20, CURLOPT_USERAGENT => 'stats/1.0']);
        $ranges = json_decode((string)curl_exec($curl), true)['actions'] ?? null;
        if (is_array($ranges) && $ranges) save($file, $ranges);
    }
    $ranges = is_file($file) ? json_decode((string)file_get_contents($file), true) : null;
    return is_array($ranges) && $ranges ? rangeTable($ranges) : null;
}

function save(string $file, array $data): void {
    $new = $file . '.' . getmypid();
    if (file_put_contents($new, json_encode($data)) === false || !rename($new, $file)) throw new RuntimeException("Could not save $file");
}

function load(string $dir): array {
    $file = "$dir/totals.json";
    if (!is_file($file)) return ['upto' => 0, 'days' => []];
    $totals = json_decode((string)file_get_contents($file), true);
    if (!is_array($totals) || !isset($totals['upto'], $totals['days'])) throw new RuntimeException('totals.json is damaged');
    return $totals;
}

/**
 * The fewest PCs that could have made these checks from one connection. When a PC checks its clock it says how long it has
 * been on. Checks that point to one start are one PC, and two that were on at the same moment are two. A PC that only
 * starts after another was last heard from could be the same one, so it isn't counted again.
 * @param array $checks [when it asked, when it was started], both in seconds
 */
function fewestPcs(array $checks): int {
    sort($checks);
    $starts = [];
    foreach ($checks as [$at, $start]) {
        foreach ($starts as &$s) if (abs($s[0] - $start) <= SAME_START_SECONDS) { $s = [$start, $at]; continue 2; }
        unset($s);
        $starts[] = [$start, $at];
    }
    unset($s);
    $most = 0;
    foreach ($starts as [$start]) $most = max($most, count(array_filter($starts, fn($s) => $s[0] <= $start && $s[1] >= $start)));
    return $most;
}

/**
 * Adds what the logs hold to the totals. A day is counted again until the logs have gone past it, then left alone, so
 * removed logs never lower it.
 */
function count_up(array $config, string $dir): array {
    $lock = fopen("$dir/lock", 'c');
    flock($lock, LOCK_EX);
    $totals = load($dir);
    $again = ($totals['counting'] ?? 1) < COUNTING;
    $github = githubRanges($dir, $config['github'] ?? GITHUB_LIST);
    // Part of a Setup file isn't a download, and a paused one arrives in pieces. Versions differ a little in size.
    $whole = is_file($config['setup']) ? 0.8 * filesize($config['setup']) : INF;
    $from = $totals['upto'] && !$again ? date('Y-m-d', $totals['upto']) : '';
    $upto = $totals['upto'];
    $homes = $bytes = $seen = $checks = [];
    foreach (glob($config['logs']) ?: [] as $file) {
        $log = gzopen($file, 'r');
        if (!$log) throw new RuntimeException("Could not read $file");
        while (($line = gzgets($log, 65536)) !== false) {
            if (!preg_match('~^(\S+) \S+ .*?\[([^\]]+)\] "([A-Z]+) (\S+)[^"]*" (\d+) (\d+|-) "(?:[^"\\\\]|\\\\.)*" "((?:[^"\\\\]|\\\\.)*)"~', $line, $m)) continue;
            [, $address, $at, $method, $path, $status, $size, $agent] = $m;
            $time = DateTimeImmutable::createFromFormat('d/M/Y:H:i:s O', $at);
            if (!$time) continue;
            $day = date('Y-m-d', $time->getTimestamp());
            $upto = max($upto, $time->getTimestamp());
            $home = home($address);
            $app = (bool)preg_match('~^FocusGuard/\d~', $agent);
            // The PCs in use are counted over 30 days, so these are read from older days too.
            if ($home !== null && $app && $method === 'HEAD' && $github !== null && preg_match('~\?t=(\d{1,12})$~D', $path, $on) && !inRanges($address, $github))
                $checks[$home][] = [$time->getTimestamp(), $time->getTimestamp() - intdiv((int)$on[1], 1000)];
            if ($day < $from) continue;
            $seen[$day] = true;
            if ($home === null || (int)$status >= 400) continue;
            $path = strtok($path, '?');
            if ($app) {
                if ($github !== null && !inRanges($address, $github) && (str_starts_with($path, '/updates/') || $path === '/api/relay.php')) $homes[$day][$home] = true;
            } elseif ($method === 'GET' && preg_match('~^/download/FocusGuard-Setup[\w.-]*\.exe$~D', $path) && !preg_match(ROBOTS, $agent) && !($github !== null && inRanges($address, $github))) {
                $bytes[$day][$home] = ($bytes[$day][$home] ?? 0) + (int)$size;
            }
        }
        gzclose($log);
    }
    foreach (array_keys($seen) as $day) {
        // Around the end of a month one day is in two logs, and the first may have gone. So a count only goes up.
        $old = ($again ? null : $totals['days'][$day] ?? null) ?? ['homes' => null, 'downloads' => 0];
        $totals['days'][$day] = [
            'homes' => $github === null ? $old['homes'] : max($old['homes'] ?? 0, count($homes[$day] ?? [])),
            'downloads' => max($old['downloads'], count(array_filter($bytes[$day] ?? [], fn($b) => $b >= $whole))),
            'pcs' => $github === null ? $old['pcs'] ?? null : max($old['pcs'] ?? 0, pcsSince($checks, strtotime($day), strtotime("$day +1 day"))),
        ];
    }
    if ($github !== null) $totals['pcs'] = [7 => pcsSince($checks, $upto - 7 * 86400, $upto + 1), 30 => pcsSince($checks, $upto - 30 * 86400, $upto + 1)];
    $totals['counting'] = COUNTING;
    ksort($totals['days']);
    $totals['upto'] = $upto;
    save("$dir/totals.json", $totals);
    return $totals;
}

/** @param array $checks For each home, as fewestPcs takes them. */
function pcsSince(array $checks, int $from, int $to): int {
    return array_sum(array_map(fn($home) => fewestPcs(array_filter($home, fn($c) => $c[0] >= $from && $c[0] < $to)), $checks));
}

/** PCs with a phone connected that have been in touch in the last day, week and 30 days. */
function connected(array $config): array {
    $relay = require $config['relay'];
    $db = new PDO($relay['dsn'], $relay['user'] ?? null, $relay['password'] ?? null, [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION]);
    $q = $db->prepare('SELECT COUNT(*) FROM fg_pcs WHERE seen > ? AND EXISTS (SELECT 1 FROM fg_phones WHERE fg_phones.pc = fg_pcs.id)');
    $counts = [];
    foreach ([1, 7, 30] as $days) { $q->execute([time() - $days * 86400]); $counts[$days] = (int)$q->fetchColumn(); }
    return $counts;
}

/** The day's email: its subject and words. The last whole day in the logs, against the day before it. */
function summary(array $totals, array $phones): array {
    $midday = $totals['upto'];
    $day = date('Y-m-d', strtotime(date('Y-m-d', $midday) . ' -1 day'));
    $before = date('Y-m-d', strtotime("$day -1 day"));
    $change = fn(?int $now, ?int $then) => $now === null || $then === null ? '' : ($now === $then ? ' (no change)' : ' (' . ($now > $then ? 'up ' : 'down ') . abs($now - $then) . ')');
    $row = fn(string $name) => ($totals['days'][$day][$name] ?? 'not known') . $change($totals['days'][$day][$name] ?? null, $totals['days'][$before][$name] ?? null);
    $told = $totals['told'] ?? [];
    $pcs = $totals['pcs'][7] ?? null;
    $lines = [
        'In the last 7 days',
        'PCs using it, roughly: ' . ($pcs ?? 'not known') . $change($pcs, $told['pcs'] ?? null),
        "PCs with a phone: {$phones[7]}" . $change($phones[7], $told['phones'] ?? null),
        '',
        date('l j F', strtotime($day)) . ', and the change from the day before',
        'PCs, roughly: ' . $row('pcs'),
        'Homes: ' . $row('homes'),
        'Downloads: ' . $row('downloads'),
        '',
        'Downloads since ' . date('j F Y', strtotime((string)array_key_first($totals['days']))) . ': ' . array_sum(array_column($totals['days'], 'downloads')),
        'Our own tests are left out. A download can be a person or a robot that doesn’t say so.',
    ];
    if (time() - $midday > 2 * 86400) array_unshift($lines, 'The hosting’s log hasn’t been brought up to date since ' . date('j F', $midday) . ', so these numbers are old.', '');
    return ['FocusCollie: ' . ($pcs === null ? 'the day’s numbers' : "about $pcs " . ($pcs === 1 ? 'PC' : 'PCs') . ' this week'), implode("\r\n", $lines) . "\r\n"];
}

function signature(array $config, int $until): string { return hash_hmac('sha256', "stats|$until|{$config['password']}", $config['key']); }

function signedIn(array $config): bool {
    [$until, $sign] = explode('.', (string)($_COOKIE['fg_stats'] ?? '')) + [1 => ''];
    return ctype_digit($until) && (int)$until > time() && hash_equals(signature($config, (int)$until), $sign);
}

/** Takes one try for each name, or says no if one has none left this hour. */
function mayTry(string $dir, array $names): bool {
    $file = fopen("$dir/tries.json", 'c+');
    flock($file, LOCK_EX);
    $hour = intdiv(time(), 3600);
    $tries = json_decode((string)stream_get_contents($file), true);
    if (!is_array($tries) || ($tries['hour'] ?? 0) !== $hour) $tries = ['hour' => $hour, 'uses' => []];
    foreach ($names as $name => $max) if (($tries['uses'][$name] ?? 0) >= $max) return false;
    foreach ($names as $name => $max) $tries['uses'][$name] = ($tries['uses'][$name] ?? 0) + 1;
    ftruncate($file, 0);
    rewind($file);
    return fwrite($file, json_encode($tries)) !== false;
}

function page(string $body): void { ?>
<!doctype html>
<html lang="en-GB"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex,nofollow">
<title>FocusGuard in numbers</title><style>
:root{--accent:#0F766E;--dark:#0B4F4A;--light:#CCEDE9;--line:#DDE4E3;--text:#1F2A2A;--muted:#4B5B5B}
*{box-sizing:border-box}body{margin:0;background:#F3F6F6;color:var(--text);font:16px/1.5 Inter,"Segoe UI",system-ui,-apple-system,Roboto,Arial,sans-serif}
main{max-width:760px;margin:0 auto;padding:32px 20px 48px}h1{color:var(--dark);font-size:1.7rem;margin:0 0 4px}h2{font-size:1.1rem;margin:0 0 12px}p{margin:0}
.muted{color:var(--muted);font-size:.93rem}.tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:14px;margin:22px 0 14px}
.card{background:#fff;border:1px solid var(--line);border-radius:12px;padding:20px}.tiles strong{display:block;color:var(--dark);font-size:2.6rem;line-height:1.15;margin:4px 0}
main>.card{margin-top:14px}.warn{background:#FEF3C7;border-color:#F5D58A}
table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}th{text-align:right;font-size:.88rem;color:var(--muted);font-weight:500}th:first-child,td:first-child{text-align:left}td{text-align:right}th,td{padding:7px 0;border-bottom:1px solid var(--line)}tr:last-child td{border:0}
label{display:block;margin:18px 0 6px}input,button{font:inherit;width:100%;padding:11px 12px;border-radius:8px;border:1px solid #84918F}button{margin-top:12px;border:0;background:var(--accent);color:#fff;font-weight:600;cursor:pointer}
li{margin:6px 0}ul{margin:0;padding-left:20px}
</style></head><body><main><?= $body ?></main></body></html>
<?php }

function numbers(array $config, string $dir): string {
    $warn = [];
    try { $totals = count_up($config, $dir); }
    catch (Throwable $e) { error_log('FocusGuard stats: ' . $e->getMessage()); $totals = load($dir); $warn[] = 'The logs could not be read just now, so these are the last figures saved.'; }
    try { $phones = connected($config); }
    catch (Throwable $e) { error_log('FocusGuard stats: ' . $e->getMessage()); $phones = null; $warn[] = 'The phone server’s database could not be read just now.'; }
    $days = $totals['days'];
    $upto = $totals['upto'];
    if (!$upto) $warn[] = 'The hosting hasn’t written its first log yet, so there is nothing to count.';
    elseif ($upto < time() - 3 * 86400) $warn[] = 'The hosting’s logs stopped on ' . date('j F', $upto) . ', so the counts have too.';
    // The newest day is only part of a day.
    $full = array_filter($days, fn($d) => $d < date('Y-m-d', $upto), ARRAY_FILTER_USE_KEY);
    $since = fn(int $n) => array_filter($days, fn($d) => $d > date('Y-m-d', $upto - $n * 86400), ARRAY_FILTER_USE_KEY);
    $homes = array_filter(array_column($since(7), 'homes'), 'is_int');
    if (array_filter($days, fn($d) => $d['homes'] === null)) $warn[] = 'Homes could not be counted on some days, because the list of GitHub’s test computers wasn’t available. Those days show a dash.';
    $latest = $full ? end($full)['homes'] : null;
    $show = fn(?int $n) => $n === null ? '–' : number_format($n);

    $html = '<h1>FocusGuard in numbers</h1><p class="muted">' . ($upto ? 'Counted up to ' . date('H:i \o\n j F Y', $upto) . '. The hosting adds to its logs once a day.' : '') . '</p>';
    foreach ($warn as $w) $html .= "<p class=\"card warn\">$w</p>";
    $html .= '<div class="tiles">'
        . '<div class="card">PCs using it<strong>' . $show($totals['pcs'][7] ?? null) . '</strong><span class="muted">at least, in the last 7 days' . (isset($totals['pcs'][30]) ? '. ' . $show($totals['pcs'][30]) . ' in 30 days' : '') . '</span></div>'
        . '<div class="card">Homes using it<strong>' . $show($homes ? max($homes) : null) . '</strong><span class="muted">on the busiest of the last 7 days' . ($latest === null ? '' : '. ' . $show($latest) . ' on ' . date('j F', strtotime((string)array_key_last($full)))) . '</span></div>'
        . '<div class="card">Setup downloads<strong>' . $show(array_sum(array_column($days, 'downloads'))) . '</strong><span class="muted">' . ($days ? 'since ' . date('j F Y', strtotime((string)array_key_first($days))) . '. ' . $show(array_sum(array_column($since(7), 'downloads'))) . ' in the last 7 days' : '') . '</span></div>'
        . '<div class="card">PCs with a phone<strong>' . $show($phones[7] ?? null) . '</strong><span class="muted">' . ($phones ? "in touch in the last 7 days. {$phones[1]} in the last day, {$phones[30]} in 30 days" : '') . '</span></div></div>';
    if ($days) {
        $html .= '<div class="card"><h2>Day by day</h2><table><thead><tr><th>Day</th><th>PCs</th><th>Homes</th><th>Downloads</th></tr></thead><tbody>';
        foreach (array_reverse(array_slice($days, -30, null, true), true) as $day => $d)
            $html .= '<tr><td>' . date('D j M', strtotime($day)) . (isset($full[$day]) ? '' : ' <span class="muted">so far</span>') . '</td><td>' . $show($d['pcs'] ?? null) . '</td><td>' . $show($d['homes']) . '</td><td>' . $show($d['downloads']) . '</td></tr>';
        $html .= '</tbody></table></div>';
    }
    return $html . '<div class="card"><h2>What is counted</h2><ul class="muted">'
        . '<li><b>PCs</b>: worked out from how long each PC says it has been on when it checks its clock. Two PCs in one home are only told apart if both were on at the same time, so there can be more. A PC that moves to another connection counts again.</li>'
        . '<li><b>Homes</b>: internet connections that a PC with FocusGuard used that day. Two PCs in one home count once, and a laptop used in two places counts twice.</li>'
        . '<li><b>Downloads</b>: whole copies of Setup, once a day for each connection. Search engines and other robots are left out where they say what they are. PCs updating themselves aren’t included.</li>'
        . '<li><b>PCs with a phone</b>: an exact count, but only of families who use the phone app.</li>'
        . '<li>Your own PCs and downloads are included. GitHub’s test computers are left out.</li></ul></div>';
}

function web(array $config, string $dir): void {
    header('Content-Type: text/html; charset=utf-8');
    header('Cache-Control: no-store');
    header('X-Robots-Tag: noindex, nofollow');
    header('X-Content-Type-Options: nosniff');
    header('Referrer-Policy: no-referrer');
    header("Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'");
    if (signedIn($config)) { page(numbers($config, $dir)); return; }
    $error = '';
    if (($_SERVER['REQUEST_METHOD'] ?? '') === 'POST') {
        $given = is_string($_POST['password'] ?? null) ? $_POST['password'] : '';
        $who = substr(hash_hmac('sha256', bin2hex((string)home((string)($_SERVER['REMOTE_ADDR'] ?? ''))), $config['key']), 0, 32);
        if (!mayTry($dir, [$who => TRIES_EACH, 'all' => TRIES_ALL])) { http_response_code(429); $error = 'Too many tries. Please wait an hour.'; }
        elseif (password_verify($given, $config['password'])) {
            $until = time() + SIGNED_IN_SECONDS;
            setcookie('fg_stats', "$until." . signature($config, $until), ['expires' => $until, 'path' => strtok($_SERVER['REQUEST_URI'], '?'), 'secure' => empty($config['test']), 'httponly' => true, 'samesite' => 'Strict']);
            header('Location: ' . strtok($_SERVER['REQUEST_URI'], '?'), true, 303);
            return;
        } else { http_response_code(403); $error = 'That password isn’t right.'; }
    }
    page('<h1>FocusGuard in numbers</h1><form method="post" class="card" style="max-width:380px;margin-top:20px"><label for="p" style="margin-top:0">Password</label>'
        . '<input id="p" name="password" type="password" autocomplete="current-password" required autofocus><button>Open</button>' . ($error ? "<p role=\"alert\" style=\"margin-top:12px\">$error</p>" : '') . '</form>');
}

function setup(string $dir): void {
    if (is_file("$dir/config.php")) { fwrite(STDERR, "There is a config.php already.\n"); exit(2); }
    $password = rtrim((string)fgets(STDIN), "\r\n");
    if (strlen($password) < 12) { fwrite(STDERR, "Give a password of at least 12 characters.\n"); exit(2); }
    $home = dirname($dir);
    umask(0077);
    file_put_contents("$dir/config.php", "<?php\nreturn " . var_export([
        'password' => password_hash($password, PASSWORD_DEFAULT), 'key' => bin2hex(random_bytes(32)),
        'logs' => "$home/logs/focusguard.uk-*.gz", 'setup' => "$home/public_html/download/FocusGuard-Setup.exe", 'relay' => "$home/fg-relay/config.php",
    ], true) . ";\n");
    echo "Wrote $dir/config.php\n";
}

date_default_timezone_set('Europe/London');
$dir = getenv('FG_STATS_DIR') ?: __DIR__;
if (PHP_SAPI === 'cli') {
    if (realpath($_SERVER['SCRIPT_FILENAME']) !== __FILE__) return; // stats-test.php uses the functions.
    $what = $argv[1] ?? '';
    if ($what === 'setup') { setup($dir); exit; }
    if ($what !== 'count') { fwrite(STDERR, "Usage: php stats.php setup|count\n"); exit(2); }
    $config = require "$dir/config.php";
    $totals = count_up($config, $dir);
    $phones = connected($config);
    echo date('Y-m-d H:i'), ' counted up to ', date('Y-m-d H:i', $totals['upto']), ', PCs with a phone in 1, 7 and 30 days: ', implode(', ', $phones), "\n";
    if (isset($argv[2])) {
        [$subject, $body] = summary($totals, $phones);
        $headers = "From: FocusCollie numbers <noreply@focusguard.uk>\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64";
        if (!mail($argv[2], '=?UTF-8?B?' . base64_encode($subject) . '?=', chunk_split(base64_encode($body)), $headers, '-fnoreply@focusguard.uk')) { echo "The summary could not be sent\n"; exit(1); }
        $totals['told'] = ['pcs' => $totals['pcs'][7] ?? null, 'phones' => $phones[7]];
        save("$dir/totals.json", $totals);
        echo "Summary sent\n";
    }
    exit;
}
web(require "$dir/config.php", $dir);
