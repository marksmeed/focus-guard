<?php
// Checks relay.php against a real database. Needs a running copy with an empty test database, never the live one:
//   php relay-test.php http://localhost:8080/api/relay.php /tmp/fg-relay/config.php
// With a nudge_url in the config where nothing answers, add the word "broken".
declare(strict_types=1);
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }
[, $url, $configFile, $worker] = $argv + [3 => null];
$config = require $configFile;
$db = new PDO($config['dsn'], $config['user'], $config['password'], [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION]);
if ($db->query('SELECT COUNT(*) FROM fg_pcs')->fetchColumn() > 0) { fwrite(STDERR, "That database isn't empty.\n"); exit(2); }

function b64(int $n): string { return rtrim(strtr(base64_encode(random_bytes($n)), '+/', '-_'), '='); }
function request(string $op, array $data) {
    global $url;
    $c = curl_init($url);
    curl_setopt_array($c, [CURLOPT_POSTFIELDS => json_encode(['op' => $op] + $data), CURLOPT_HTTPHEADER => ['Content-Type: application/json'], CURLOPT_RETURNTRANSFER => true]);
    return $c;
}
function call(string $op, array $data = []): array {
    $r = json_decode((string)curl_exec(request($op, $data)), true);
    return is_array($r) ? $r : ['error' => 'not JSON'];
}
$failed = 0;
function check(string $what, mixed $want, mixed $got): void {
    global $failed;
    $ok = $want === $got;
    if (!$ok) $failed++;
    echo $ok ? 'ok   ' : 'FAIL ', $what, $ok ? '' : ': wanted ' . json_encode($want) . ', got ' . json_encode($got), "\n";
}
$why = fn(array $r) => $r['error'] ?? null;

$pc = ['pc' => b64(16), 'token' => b64(32)];
$other = ['pc' => b64(16), 'token' => b64(32)];
check('unknown PC', 'unknown', $why(call('pc.poll', $pc)));
check('register', true, call('pc.register', $pc)['ok'] ?? null);
check('register again', true, call('pc.register', $pc)['ok'] ?? null);
check('register with another token', 'denied', $why(call('pc.register', ['token' => b64(32)] + $pc)));
call('pc.register', $other);
check('key', $config['vapid_public'], call('key')['key'] ?? null);

$pair = b64(16);
call('pc.offer', $pc + ['pair' => $pair]);
check('poll faster while a code shows', 2, call('pc.poll', $pc)['next'] ?? null);
$phone = fn(string $pcId) => ['pc' => $pcId, 'phone' => b64(16), 'token' => b64(32)];
$intruder = $phone($other['pc']);
check('a code for another PC', 'expired', $why(call('phone.pair', $intruder + ['pair' => $pair, 'body' => 'AAAA'])));

// Eight phones claim one code at the same moment.
$many = curl_multi_init();
$tries = [];
for ($i = 0; $i < 8; $i++) {
    $p = $phone($pc['pc']);
    $c = request('phone.pair', $p + ['pair' => $pair, 'body' => 'AAAA']);
    curl_multi_add_handle($many, $c);
    $tries[] = [$p, $c];
}
do { curl_multi_exec($many, $running); curl_multi_select($many, 0.1); } while ($running);
$won = array_values(array_filter($tries, fn($t) => json_decode((string)curl_multi_getcontent($t[1]), true)['ok'] ?? false));
check('one code connects one phone', 1, count($won));
$mum = $won[0][0];

$poll = call('pc.poll', $pc);
check('the pairing message arrives', ['pair', $mum['phone']], [$poll['messages'][0]['kind'] ?? null, $poll['messages'][0]['phone'] ?? null]);
$works = !empty($config['nudge_url']) && $worker !== 'broken';
$withLine = fn(array $who) => call('pc.poll', $who + ['line' => true]);
check('a PC with a line is told when to ask, if nudges work', [$works ? 15 : 3, null], [($r = $withLine($pc))['next'] ?? null, $r['line'] ?? null]);
check('phones are listed', [$mum['phone']], $poll['phones'] ?? null);
check('not acknowledged, so sent again', 1, count(call('pc.poll', $pc)['messages'] ?? []));
check('acknowledged', 0, count(call('pc.poll', $pc + ['ack' => [$poll['messages'][0]['id']]])['messages'] ?? [1]));

$pair = b64(16);
call('pc.offer', $pc + ['pair' => $pair]);
check('a phone id already in use', 'bad phone', $why(call('phone.pair', ['phone' => $mum['phone'], 'token' => b64(32), 'pc' => $pc['pc'], 'pair' => $pair, 'body' => 'AAAA'])));
$dad = $phone($pc['pc']);
check('the code still works after that', true, call('phone.pair', $dad + ['pair' => $pair, 'body' => 'AAAA'])['ok'] ?? null);
$pair = b64(16);
call('pc.offer', $pc + ['pair' => $pair]);
$db->exec('UPDATE fg_offers SET expires = UNIX_TIMESTAMP() - 1');
check('an old code', 'expired', $why(call('phone.pair', $phone($pc['pc']) + ['pair' => $pair, 'body' => 'AAAA'])));

check('send', true, call('phone.send', $mum + ['body' => 'BBBB'])['ok'] ?? null);
check('send with a wrong token', 'denied', $why(call('phone.send', ['token' => b64(32)] + $mum + ['body' => 'BBBB'])));
check('send to another PC', 'gone', $why(call('phone.send', ['pc' => $other['pc']] + $mum + ['body' => 'BBBB'])));
check('another PC sees nothing', 0, count(call('pc.poll', $other)['messages'] ?? [1]));
$ids = array_column(call('pc.poll', $pc)['messages'], 'id');
call('pc.poll', $other + ['ack' => $ids]);
check("another PC can't delete them", count($ids), count(call('pc.poll', $pc)['messages'] ?? []));
$db->exec('UPDATE fg_messages SET expires = UNIX_TIMESTAMP() - 1');
check('old messages are dropped', 0, count(call('pc.poll', $pc)['messages'] ?? [1]));

check('put', true, call('pc.put', $pc + ['phone' => $mum['phone'], 'slot' => 'now', 'body' => 'CCCC'])['ok'] ?? null);
check("put on another PC's phone", 'gone', $why(call('pc.put', $other + ['phone' => $mum['phone'], 'slot' => 'now', 'body' => 'DDDD'])));
check('put with a bad slot', 'bad slot', $why(call('pc.put', $pc + ['phone' => $mum['phone'], 'slot' => 'x', 'body' => 'CCCC'])));
check('put too much', 'bad body', $why(call('pc.put', $pc + ['phone' => $mum['phone'], 'slot' => 'now', 'body' => str_repeat('A', 65537)])));
check('put characters that are not base64', 'bad body', $why(call('pc.put', $pc + ['phone' => $mum['phone'], 'slot' => 'now', 'body' => "AA\n"])));
$got = call('phone.poll', $mum);
$db->exec('UPDATE fg_phones SET seen = seen - 60');
check('and hardly needs to while nothing is happening', $works ? 300 : 30, (function () use ($db, $pc) { $db->exec('DELETE FROM fg_offers'); return call('pc.poll', $pc + ['line' => true])['next'] ?? null; })());
check('without a line it asks more', 30, call('pc.poll', $pc)['next'] ?? null);
foreach (['pc.poll' => $pc, 'phone.poll' => $mum] as $op => $who) {
    $line = call($op, $who + ['line' => false])['line'] ?? null;
    check("$op offers a line only where that is set up", $works, is_string($line) && preg_match('~^wss?://.+/listen/[\w-]{43}/\d{10}/[\w-]{43}$~D', $line) === 1);
}
check('read', 'CCCC', $got['slots']['now']['body'] ?? null);
check('nothing new', [], call('phone.poll', $mum + ['have' => ['now' => $got['slots']['now']['version'] ?? 0]])['slots'] ?? null);
check("another phone doesn't see it", [], call('phone.poll', $dad)['slots'] ?? null);

foreach (['http://127.0.0.1/', 'https://127.0.0.1/', 'https://example.com/x', 'https://fcm.googleapis.com.example.com/x', 'https://fcm.googleapis.com@example.com/x', 'https://fcm.googleapis.com:8443/x'] as $bad)
    check("no alerts to $bad", 'bad endpoint', $why(call('pc.push', $pc + ['endpoint' => $bad, 'body' => 'AAAA'])));

check('leave', true, call('phone.leave', $mum)['ok'] ?? null);
check('after leaving', 'gone', $why(call('phone.poll', $mum)));
check('its messages went too', 0, (int)$db->query("SELECT COUNT(*) FROM fg_slots")->fetchColumn());
check("a PC can't remove another PC's phone", true, (bool)call('pc.remove', $other + ['phone' => $dad['phone']])['ok'] && isset(call('phone.poll', $dad)['ok']));

if ($worker === 'broken') {
    $db->exec('UPDATE fg_limits SET uses = UNIX_TIMESTAMP() - 700 WHERE id = SHA2("focusguard:nudge-failed", 256)');
    check('lines are tried again later', 300, $withLine($other)['next'] ?? null);
}
$db->exec('DELETE FROM fg_pcs');
$db->exec('DELETE FROM fg_phones');
check('a phone waits when the data is lost', 'waiting', $why(call('phone.poll', $dad)));
call('pc.register', $pc + ['phones' => [['id' => $dad['phone'], 'token' => hash('sha256', $dad['token'])]]]);
check('and works again once the PC is back', true, call('phone.poll', $dad)['ok'] ?? null);

for ($i = 0; $i < 60; $i++) $last = call('phone.send', $dad + ['body' => 'BBBB']);
check('too many waiting', 'too many', $why($last));
$db->exec('DELETE FROM fg_messages');
$db->exec('UPDATE fg_pcs SET seen = 0');
$long = str_repeat('A', 60000);
check('only rules may be long', 'bad body', $why(call('phone.send', $dad + ['body' => $long])));
check('or longer still', 'bad body', $why(call('phone.send', $dad + ['body' => $long . 'A', 'rules' => true])));
call('phone.send', $dad + ['body' => 'BBBB']);
call('phone.send', $dad + ['body' => 'OLD1', 'rules' => true]);
check('rules', true, call('phone.send', $dad + ['body' => $long, 'rules' => true])['ok'] ?? null);
$waits = call('pc.poll', $pc)['messages'] ?? [];
check('the last rules take the place of earlier ones', [['command', 'BBBB'], ['rules', $long]], array_map(fn($m) => [$m['kind'], $m['body']], $waits));
$db->exec('UPDATE fg_messages SET expires = expires - 1209000');
check('rules wait 14 days and nothing else does', ['rules'], array_column(call('pc.poll', $pc)['messages'] ?? [], 'kind'));
$db->exec('UPDATE fg_messages SET expires = expires - 700');
check('and no longer', [], call('pc.poll', $pc)['messages'] ?? null);
check('rules have a place of their own', true, call('pc.put', $pc + ['phone' => $dad['phone'], 'slot' => 'rules', 'body' => str_repeat('A', 262144)])['ok'] ?? null);
check('nonsense', 'bad request', (function () { global $url; $c = curl_init($url); curl_setopt_array($c, [CURLOPT_POSTFIELDS => '[[[', CURLOPT_RETURNTRANSFER => true]); return json_decode((string)curl_exec($c), true)['error'] ?? null; })());
check('wrong types', 'bad pc', $why(call('pc.poll', ['pc' => ['x'], 'token' => 1])));
// The alert for a PC that goes quiet. Its address isn't a push service, so trying to send it takes the alarm away.
$watch = function () use ($configFile): int {
    putenv("FG_RELAY_CONFIG=$configFile");
    passthru(escapeshellarg(PHP_BINARY) . ' ' . escapeshellarg(__DIR__ . '/api/relay.php') . ' watch', $code);
    return $code;
};
$quiet = ['pc' => b64(16), 'token' => b64(32)];
$stranger = ['pc' => b64(16), 'token' => b64(32)];
call('pc.register', $stranger);
$mum = b64(16);
call('pc.register', $quiet + ['phones' => [['id' => $mum, 'token' => hash('sha256', 'x')]]]);
check('watching starts', 0, $watch());
$leave = fn() => call('pc.alarm', $quiet + ['phone' => $mum, 'endpoint' => 'https://push.invalid/x', 'body' => 'AAAA']);
$left = fn() => (int)$db->query("SELECT COUNT(*) FROM fg_alarms WHERE phone = '$mum'")->fetchColumn();
$ago = fn(int $seconds) => $db->exec('UPDATE fg_pcs SET seen = ' . (time() - $seconds) . " WHERE id = '{$quiet['pc']}'");
$running = fn(int $seconds) => $db->exec('UPDATE fg_limits SET uses = ' . (time() - $seconds) . " WHERE id = '" . hash('sha256', 'focusguard:watch-since') . "'");
check('leave an alarm', true, $leave()['ok'] ?? null);
check('an alarm for another PC\'s phone', 'gone', $why(call('pc.alarm', $stranger + ['phone' => $mum, 'endpoint' => 'https://push.invalid/x', 'body' => 'AAAA'])));
$ago(1000);
$watch();
check('not sent when this server has only just started', 1, $left());
$running(1000);
$ago(600);
$watch();
check('not sent after 10 minutes', 1, $left());
call('pc.bye', $quiet);
$ago(1000);
$watch();
check('not sent after a goodbye', 1, $left());
call('pc.poll', $quiet + ['asleep' => true]);
$ago(1000);
$watch();
check('nor when it asks again half asleep', 1, $left());
call('pc.poll', $quiet);
$ago(1000);
$db->exec("UPDATE fg_alarms SET sent = " . (time() - 900));
$watch();
check('not sent twice for one silence', 1, $left());
$db->exec("UPDATE fg_alarms SET off = 2");
$watch();
check('a refused one is not tried again soon', 1, $left());
$db->exec("UPDATE fg_alarms SET sent = " . (time() - 3700));
$watch();
check('but is after an hour', 0, $left());
$leave();
$watch();
check('sent when it goes quiet', 0, $left());
$leave();
call('pc.alarm', $quiet + ['phone' => $mum, 'endpoint' => null]);
check('taken away', 0, $left());
$leave();
call('pc.remove', $quiet + ['phone' => $mum]);
check('goes with the phone', 0, $left());
// The one for a PC that said goodbye and then isn't heard from for two days.
$dad2 = b64(16);
$off = ['pc' => b64(16), 'token' => b64(32)];
call('pc.register', $off + ['phones' => [['id' => $dad2, 'token' => hash('sha256', 'x')]]]);
$to = ['phone' => $dad2, 'endpoint' => 'https://push.invalid/x', 'body' => 'AAAA'];
$awayLeft = fn() => (int)$db->query("SELECT COUNT(*) FROM fg_away WHERE phone = '$dad2'")->fetchColumn();
$heard = fn(int $seconds) => $db->exec('UPDATE fg_pcs SET seen = ' . (time() - $seconds) . " WHERE id = '{$off['pc']}'");
call('pc.alarm', $off + $to);
check('leave one for days away', true, call('pc.away', $off + $to)['ok'] ?? null);
check('one for another PC\'s phone', 'gone', $why(call('pc.away', $stranger + $to)));
call('pc.bye', $off);
$heard(170000);
$watch();
check('not sent within two days', 1, $awayLeft());
$heard(180000);
$db->exec('UPDATE fg_away SET sent = ' . (time() - 100));
$watch();
check('not sent twice for one absence', 1, $awayLeft());
$db->exec('UPDATE fg_away SET sent = 0');
$db->exec('UPDATE fg_alarms SET off = 0, sent = ' . time());
$watch();
check('not when there was no goodbye: that has its own alert', 1, $awayLeft());
$db->exec('UPDATE fg_alarms SET off = 1');
$watch();
check('sent after two days', 0, $awayLeft());
check('and the other one stays', 1, (int)$db->query("SELECT COUNT(*) FROM fg_alarms WHERE phone = '$dad2'")->fetchColumn());
call('pc.away', $off + $to);
call('pc.away', $off + ['phone' => $dad2, 'endpoint' => null]);
check('taken away too', 0, $awayLeft());
call('pc.away', $off + $to);
call('pc.remove', $off + ['phone' => $dad2]);
check('goes with the phone too', 0, $awayLeft());

foreach (['fg_away', 'fg_alarms', 'fg_pcs', 'fg_phones', 'fg_offers', 'fg_messages', 'fg_slots', 'fg_limits'] as $t) $db->exec("DELETE FROM $t");
echo $failed ? "\n$failed failed\n" : "\nAll passed\n";
exit($failed ? 1 : 0);
