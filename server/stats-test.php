<?php
// Checks stats.php with made-up logs: php server/stats-test.php
declare(strict_types=1);
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }
date_default_timezone_set('Europe/London');
$failed = 0;
function check(string $what, mixed $want, mixed $got): void {
    global $failed;
    $ok = $want === $got;
    if (!$ok) $failed++;
    echo $ok ? 'ok   ' : 'FAIL ', $what, $ok ? '' : ': wanted ' . json_encode($want) . ', got ' . json_encode($got), "\n";
}

$dir = sys_get_temp_dir() . '/fg-stats-' . bin2hex(random_bytes(4));
mkdir("$dir/logs", 0700, true);
$size = 1000000;
file_put_contents("$dir/setup.exe", str_repeat('x', $size));
file_put_contents("$dir/meta.json", json_encode(['actions' => ['20.64.0.0/15', '2a01:111::/32']]));
file_put_contents("$dir/relay.php", '<?php return ' . var_export(['dsn' => "sqlite:$dir/relay.db"], true) . ';');
$db = new PDO("sqlite:$dir/relay.db", null, null, [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION]);
$db->exec('CREATE TABLE fg_pcs (id TEXT, seen INT)');
$db->exec('CREATE TABLE fg_phones (id TEXT, pc TEXT)');
foreach (['today' => 60, 'week' => 3 * 86400, 'month' => 20 * 86400, 'old' => 40 * 86400, 'no-phone' => 60] as $id => $ago) {
    $db->exec("INSERT INTO fg_pcs VALUES ('$id', " . (time() - $ago) . ')');
    if ($id !== 'no-phone') $db->exec("INSERT INTO fg_phones VALUES ('p-$id', '$id'), ('q-$id', '$id')");
}
$password = 'a test password';
$config = [
    'password' => password_hash($password, PASSWORD_DEFAULT), 'key' => 'test', 'test' => true, 'logs' => "$dir/logs/focusguard.uk-*.gz",
    'setup' => "$dir/setup.exe", 'relay' => "$dir/relay.php", 'github' => "file://$dir/meta.json",
];
file_put_contents("$dir/config.php", '<?php return ' . var_export($config, true) . ';');
putenv("FG_STATS_DIR=$dir");

$yesterday = date('Y-m-d', strtotime('yesterday'));
$today = date('Y-m-d');
function line(string $address, string $day, string $path, string $agent, int $bytes = 500, int $status = 200, string $method = 'GET'): string {
    $at = (new DateTimeImmutable("$day 00:00:05"))->format('d/M/Y:H:i:s O');
    return "$address - - [$at] \"$method $path HTTP/1.1\" $status $bytes \"-\" \"$agent\"\n";
}
function logs(string $name, string ...$lines): void { global $dir; file_put_contents("$dir/logs/$name", gzencode(implode('', $lines)), FILE_APPEND); }
function run(): array { // As a separate program, the way the daily job does it.
    global $dir;
    exec(escapeshellarg(PHP_BINARY) . ' ' . escapeshellarg(__DIR__ . '/stats.php') . ' count 2>&1', $out, $code);
    if ($code) echo implode("\n", $out), "\n";
    return json_decode((string)file_get_contents("$dir/totals.json"), true)['days'];
}
$app = 'FocusGuard/0.7.6';
$browser = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/160.0.0.0 Safari/537.36';
$setup = '/download/FocusGuard-Setup.exe';

logs('focusguard.uk-ssl_log-Dec-2026.gz',
    line('192.0.2.1', $yesterday, '/updates/latest.json', $app), line('192.0.2.1', $yesterday, '/updates/latest.json?t=5', $app, 0, 200, 'HEAD'),
    line('192.0.2.2', $yesterday, '/api/relay.php', $app, 300, 200, 'POST'),
    line('2001:db8:1:2::a', $yesterday, '/updates/latest.json', $app), line('2001:db8:1:2::b', $yesterday, '/updates/latest.json', $app),
    line('192.0.2.3', $yesterday, '/updates/latest.json', $browser), line('192.0.2.4', $yesterday, '/updates/missing.json', $app, 500, 404),
    line('20.65.1.1', $yesterday, '/updates/latest.json', $app), line('20.65.1.1', $yesterday, $setup, $browser, $size),
    line('192.0.2.12', $yesterday, $setup, 'Mozilla/5.0 (Windows NT 10.0; Microsoft Windows 10.0.26100; en-US) PowerShell/7.4.6', $size), line('2a01:111:f::1', $yesterday, '/updates/latest.json', $app),
    line('192.0.2.5', $yesterday, $setup, $browser, $size), line('192.0.2.5', $yesterday, $setup, $browser, $size),
    line('192.0.2.6', $yesterday, '/download/FocusGuard-Setup-0.7.5.exe', $browser, 500000, 206), line('192.0.2.6', $yesterday, '/download/FocusGuard-Setup-0.7.5.exe', $browser, 490000, 206),
    line('192.0.2.7', $yesterday, $setup, $browser, 1000), line('192.0.2.8', $yesterday, $setup, 'Mozilla/5.0 (compatible; GPTBot/1.2)', $size),
    line('192.0.2.9', $yesterday, $setup, 'say \\"hi\\" ' . $browser, $size), "not a log line\n");
logs('ftp.focusguard.uk-ftp_log-Dec-2026.gz', line('192.0.2.77', $yesterday, '/updates/latest.json', $app));
$days = run();
check('homes: each connection once, no test computers, browsers or errors', 3, $days[$yesterday]['homes'] ?? null);
check('downloads: whole ones once, pieces added up, no robots', 3, $days[$yesterday]['downloads'] ?? null);
check('nothing about anyone is saved', 0, preg_match('/192\.0\.2|2001:db8/', file_get_contents("$dir/totals.json")));

logs('focusguard.uk-Dec-2026.gz', line('192.0.2.10', $yesterday, '/updates/latest.json', $app), line('192.0.2.1', $today, '/updates/latest.json', $app));
$days = run();
check('more of the same day, in the other log', 4, $days[$yesterday]['homes'] ?? null);
check('the next day', 1, $days[$today]['homes'] ?? null);

file_put_contents("$dir/meta.json", json_encode(['actions' => ['198.51.100.0/24']]));
unlink("$dir/github.json");
check('a finished day stays as it was when GitHub changes its list', 4, run()[$yesterday]['homes'] ?? null);

array_map('unlink', glob("$dir/logs/*"));
logs('focusguard.uk-ssl_log-Jan-2027.gz', line('192.0.2.11', $today, $setup, $browser, $size));
$days = run();
check('a removed log takes nothing away', [4, 3], [$days[$yesterday]['homes'] ?? null, $days[$yesterday]['downloads'] ?? null]);
check('and part of a day never lowers it', [1, 1], [$days[$today]['homes'] ?? null, $days[$today]['downloads'] ?? null]);

// PCs, told apart by how long each says it has been on.
require __DIR__ . '/stats.php';
$h = 3600;
check('one PC all day', 1, fewestPcs([[$h, 0], [7 * $h, 20], [13 * $h, 45]]));
check('two on at once', 2, fewestPcs([[$h, 0], [2 * $h, $h + 600], [7 * $h, 0]]));
check('one that was restarted, or two that took turns', 1, fewestPcs([[$h, 0], [3 * $h, 2 * $h]]));
check('none', 0, fewestPcs([]));
file_put_contents("$dir/meta.json", json_encode(['actions' => ['20.64.0.0/15']]));
unlink("$dir/github.json");
$noon = strtotime("$yesterday 12:00");
$head = fn(string $address, int $at, int $on) => "$address - - [" . date('d/M/Y:H:i:s O', $at) . "] \"HEAD /updates/latest.json?t=" . $on * 1000 . " HTTP/1.1\" 200 0 \"-\" \"$app\"\n";
logs('focusguard.uk-ssl_log-Feb-2027.gz', $head('192.0.2.1', $noon, 7200), $head('192.0.2.1', $noon + 60, 600), $head('192.0.2.2', $noon, 100), $head('20.65.1.1', $noon, 100));
$totals = json_decode((string)file_get_contents("$dir/totals.json"), true);
$totals['counting'] = 1; // As if this file had just been updated.
$totals['days'][$yesterday]['downloads'] = 9;
file_put_contents("$dir/totals.json", json_encode($totals));
check('PCs that day, without test computers', 3, run()[$yesterday]['pcs'] ?? null);
$totals = json_decode((string)file_get_contents("$dir/totals.json"), true);
check('PCs in 7 and 30 days', [7 => 3, 30 => 3], $totals['pcs']);
check('days still in the logs are counted again after a change', 0, $totals['days'][$yesterday]['downloads']);
array_map('unlink', glob("$dir/logs/*"));
$totals['days'][$yesterday]['homes'] = 4;
file_put_contents("$dir/totals.json", json_encode($totals));

// The day's email.
$noon = strtotime('today 12:00');
[$subject, $body] = summary([
    'upto' => $noon, 'pcs' => [7 => 3, 30 => 4], 'told' => ['pcs' => 2, 'phones' => 3],
    'days' => [date('Y-m-d', strtotime('-2 days')) => ['homes' => 2, 'downloads' => 0, 'pcs' => 2], $yesterday => ['homes' => 1, 'downloads' => 4, 'pcs' => 2], $today => ['homes' => 1, 'downloads' => 1, 'pcs' => 1]],
], [1 => 1, 7 => 3, 30 => 3]);
check('email subject', 'FocusCollie: about 3 PCs this week', $subject);
foreach (['PCs using it, roughly: 3 (up 1)', 'PCs with a phone: 3 (no change)', 'PCs, roughly: 2 (no change)', 'Homes: 1 (down 1)', 'Downloads: 4 (up 4)', ': 5'] as $words) check("email: $words", true, str_contains($body, "$words\r\n"));
check('email: no warning', false, str_contains($body, 'are old'));
[$subject, $body] = summary(['upto' => $noon - 4 * 86400, 'days' => [$today => ['homes' => null, 'downloads' => 0]]], [1 => 0, 7 => 0, 30 => 0]);
check('email: an old log is said', true, str_contains($body, 'are old'));
check('email: and what isn’t known', true, str_contains($body, 'Homes: not known'));

// The page.
file_put_contents("$dir/index.php", '<?php require ' . var_export(__DIR__ . '/stats.php', true) . ';');
$port = random_int(20000, 40000);
$server = proc_open([PHP_BINARY, '-S', "127.0.0.1:$port", '-t', $dir], [1 => ['file', '/dev/null', 'w'], 2 => ['file', '/dev/null', 'w']], $pipes);
usleep(700000);
function get(string $cookie = '', ?string $password = null): array {
    global $port;
    $c = curl_init("http://127.0.0.1:$port/index.php");
    curl_setopt_array($c, [CURLOPT_RETURNTRANSFER => true, CURLOPT_HEADER => true, CURLOPT_COOKIE => $cookie]);
    if ($password !== null) curl_setopt($c, CURLOPT_POSTFIELDS, http_build_query(['password' => $password]));
    $all = (string)curl_exec($c);
    return [curl_getinfo($c, CURLINFO_RESPONSE_CODE), $all];
}
check('no numbers without the password', false, str_contains(get()[1], 'Setup downloads'));
check('a wrong password', 403, get('', 'wrong')[0]);
[$status, $all] = get('', $password);
check('the right password', 303, $status);
$cookie = preg_match('/fg_stats=[^;]+/', $all, $m) ? $m[0] : '';
[, $all] = get($cookie);
check('the page', [true, true], [str_contains($all, '<strong>4</strong>'), str_contains($all, '1 in the last day, 3 in 30 days')]);
check('PCs with a phone this week', 1, preg_match('/PCs with a phone<strong>2</', $all));
check('no warnings', false, str_contains($all, 'card warn'));
check('a made-up sign-in', false, str_contains(get('fg_stats=' . (time() + 999) . '.' . str_repeat('0', 64))[1], 'Setup downloads'));
for ($i = 0; $i < 8; $i++) get('', 'wrong');
check('too many tries, even with the right one', 429, get('', $password)[0]);
if (in_array('keep', $argv)) { echo "http://127.0.0.1:$port/index.php $cookie\n"; fgets(STDIN); }
proc_terminate($server);
exec('rm -rf ' . escapeshellarg($dir));
echo $failed ? "$failed failed\n" : "All passed\n";
exit($failed ? 1 : 0);
