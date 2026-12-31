<?php
// Checks how relay.php hands alerts to Apple for the iPhone app, with a stand-in for Apple. Needs the same as relay-test.php:
//   php apple-test.php <config file>
declare(strict_types=1);
if (PHP_SAPI === 'cli-server') { // The stand-in: keeps what it was sent, and answers as the address says.
    file_put_contents(getenv('APPLE_LOG'), json_encode(['headers' => array_change_key_case(getallheaders()), 'body' => file_get_contents('php://input')]) . "\n", FILE_APPEND);
    [$status, $reason] = match (basename($_SERVER['REQUEST_URI'])) { 'old' => [410, 'Unregistered'], 'wrong' => [400, 'BadDeviceToken'], 'busy' => [429, 'TooManyRequests'], default => [200, null] };
    http_response_code($status);
    if ($reason) echo json_encode(['reason' => $reason]);
    return;
}
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }

$folder = sys_get_temp_dir() . '/apple-test-' . bin2hex(random_bytes(4));
mkdir($folder, 0700);
$key = openssl_pkey_new(['private_key_type' => OPENSSL_KEYTYPE_EC, 'curve_name' => 'prime256v1']);
openssl_pkey_export($key, $private);
$settings = ['push_test_prefix' => 'http://127.0.0.1:8097/', 'apple_key' => $private, 'apple_key_id' => 'KEY1234567', 'apple_team' => 'TEAM123456'] + require $argv[1];
$save = fn(array $s) => file_put_contents("$folder/config.php", '<?php return ' . var_export($s, true) . ';');
$save($settings);
$start = function (string $command, array $env) { $pipes = []; return proc_open("exec $command", [1 => ['file', '/dev/null', 'w'], 2 => ['file', '/dev/null', 'w']], $pipes, null, $env + getenv()); };
$php = escapeshellarg(PHP_BINARY);
$running = [$start("$php -S 127.0.0.1:8097 " . escapeshellarg(__FILE__), ['APPLE_LOG' => "$folder/log"]),
    $start("$php -d opcache.enable=0 -S 127.0.0.1:8096 -t " . escapeshellarg(__DIR__), ['FG_RELAY_CONFIG' => "$folder/config.php"])];
usleep(700_000);

$failed = 0;
function check(string $what, mixed $want, mixed $got): void {
    global $failed;
    if ($want !== $got) $failed++;
    echo $want === $got ? 'ok   ' : 'FAIL ', $what, $want === $got ? '' : ': wanted ' . json_encode($want) . ', got ' . json_encode($got), "\n";
}
$b64 = fn(string $s) => rtrim(strtr(base64_encode($s), '+/', '-_'), '=');
function call(string $op, array $data): array {
    $c = curl_init('http://127.0.0.1:8096/api/relay.php');
    curl_setopt_array($c, [CURLOPT_POSTFIELDS => json_encode(['op' => $op] + $data), CURLOPT_RETURNTRANSFER => true]);
    return json_decode((string)curl_exec($c), true) ?? ['error' => 'not JSON'];
}
$pc = ['pc' => $b64(random_bytes(16)), 'token' => $b64(random_bytes(32))];
call('pc.register', $pc);
$push = fn(string $to, string $sealed = 'sealed bytes') => call('pc.push', $pc + ['endpoint' => $to, 'body' => $b64($sealed)]);
$sent = fn() => array_map(fn($l) => json_decode($l, true), file("$folder/log", FILE_IGNORE_NEW_LINES) ?: []);

check('an alert is taken', true, $push('http://127.0.0.1:8097/3/device/good')['ok'] ?? null);
$first = $sent()[0];
$body = json_decode($first['body'], true);
check('it goes on sealed', $b64('sealed bytes'), $body['sealed'] ?? null);
check('with general words, for a phone that can\'t open it', 'Open the app to see what’s new.', $body['aps']['alert']['body'] ?? null);
check('and is opened on the phone', 1, $body['aps']['mutable-content'] ?? null);
check('for this app', 'uk.focuscollie.app', $first['headers']['apns-topic'] ?? null);
[$header, $claims, $signature] = explode('.', substr($first['headers']['authorization'], 7));
$part = fn(string $p) => json_decode(base64_decode(strtr($p, '-_', '+/')), true);
check('Apple is told which key', 'KEY1234567', $part($header)['kid'] ?? null);
check('and whose', 'TEAM123456', $part($claims)['iss'] ?? null);
$raw = base64_decode(strtr($signature, '-_', '+/'));
$number = function (string $n) { $n = ltrim($n, "\0"); if (ord($n[0]) > 127) $n = "\0$n"; return "\x02" . chr(strlen($n)) . $n; };
$der = $number(substr($raw, 0, 32)) . $number(substr($raw, 32));
check('and it is signed', 1, openssl_verify("$header.$claims", "\x30" . chr(strlen($der)) . $der, openssl_pkey_get_details($key)['key'], OPENSSL_ALGO_SHA256));
$push('http://127.0.0.1:8097/3/device/good');
check('the same note is used again', $first['headers']['authorization'], $sent()[1]['headers']['authorization'] ?? null);
$push('http://127.0.0.1:8097/3/device/good', str_repeat('x', 3900));
$long = $sent()[2]['body'];
check('one that is too long goes without the sealed part', [false, true], [isset(json_decode($long, true)['sealed']), strlen($long) < 4096]);
check('a phone without the app', 'gone', $push('http://127.0.0.1:8097/3/device/old')['error'] ?? null);
check('a wrong address', 'gone', $push('http://127.0.0.1:8097/3/device/wrong')['error'] ?? null);
check('a busy Apple is tried again', 'push 429', $push('http://127.0.0.1:8097/3/device/busy')['error'] ?? null);
foreach (['https://api.push.apple.com/3/device/../x', 'https://api.push.apple.com/3/device/' . str_repeat('g', 64), 'https://api.push.apple.com.example.com/3/device/' . str_repeat('a', 64)] as $bad)
    check("nothing goes to $bad", 'bad endpoint', $push($bad)['error'] ?? null);
$save(['apple_key' => null] + $settings);
check('not set up yet', 'apple not set up', $push('https://api.push.apple.com/3/device/' . str_repeat('a', 64))['error'] ?? null);

$save(['apple_key' => 'not a key', 'apple_key_id' => 'OTHER'] + $settings);
check('a key that can\'t be used only stops Apple\'s', 'apple not set up', $push('https://api.push.apple.com/3/device/' . str_repeat('a', 64))['error'] ?? null);
check('the note is only for this server', '0600', substr(sprintf('%o', fileperms("$folder/apple-note.json")), -4));

foreach ($running as $process) { proc_terminate($process); proc_close($process); }
$db = new PDO($settings['dsn'], $settings['user'], $settings['password']);
$db->prepare('DELETE FROM fg_pcs WHERE id = ?')->execute([$pc['pc']]);
array_map('unlink', glob("$folder/*"));
rmdir($folder);
echo $failed ? "\n$failed failed\n" : "\nAll passed\n";
exit($failed ? 1 : 0);
