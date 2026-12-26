<?php
// Tests how look-ups are started and how their answers are published (server/api/lookups.php, lookup.php and answers.php) on
// PHP's own web server, with a pretend address in place of Claude's: php server/lookup-test.php

$home = sys_get_temp_dir() . '/fg-lookup-test-' . bin2hex(random_bytes(4));
mkdir("$home/public_html/api", 0700, true);
mkdir("$home/public_html/updates");
mkdir("$home/fg-programs");
foreach (['programs', 'lookups', 'lookup', 'answers', 'site-lookups'] as $file) copy(__DIR__ . "/api/$file.php", "$home/public_html/api/$file.php");
// The pretend address notes what it was sent.
file_put_contents("$home/public_html/fire.php", '<?php file_put_contents(' . var_export("$home/fired", true) . ', json_encode([$_SERVER["HTTP_AUTHORIZATION"] ?? "", file_get_contents("php://input")]) . "\n", FILE_APPEND);');
$port = random_int(20000, 40000);
$server = proc_open([PHP_BINARY, '-S', "127.0.0.1:$port", '-t', "$home/public_html"], [1 => ['file', '/dev/null', 'w'], 2 => ['file', '/dev/null', 'w']], $pipes, null, ['PHP_CLI_SERVER_WORKERS' => '4'] + getenv());
for ($i = 0; $i < 50 && !@fsockopen('127.0.0.1', $port); $i++) usleep(100000);

$failed = 0;
function check(string $what, bool $ok): void { global $failed; echo ($ok ? 'ok   ' : 'FAIL '), $what, "\n"; if (!$ok) $failed++; }
function ask(string $path, $body = null, array $headers = []): array {
    global $port;
    $text = @file_get_contents("http://127.0.0.1:$port/api/$path", false, stream_context_create(['http' => ['method' => $body === null ? 'GET' : 'POST',
        'header' => array_merge(['Content-Type: application/json'], $headers), 'ignore_errors' => true, 'content' => $body === null ? '' : (is_string($body) ? $body : json_encode($body))]]));
    return [(int)explode(' ', $http_response_header[0])[1], json_decode((string)$text, true), $http_response_header];
}
function fired(): array { global $home; usleep(200000); return is_file("$home/fired") ? file("$home/fired", FILE_IGNORE_NEW_LINES) : []; }
function state(array $change): void { global $home; $f = "$home/fg-programs/lookup-state"; file_put_contents($f, json_encode($change + json_decode(file_get_contents($f), true))); }
function lastName(int $secondsAgo): void { global $home; touch("$home/fg-programs/programs.json", time() - $secondsAgo); }
function name(string $name): array { return ['name' => $name, 'company' => 'Example Audio Ltd', 'version' => '2.1', 'folder' => 'Program Files', 'sha256' => str_repeat('a', 64)]; }

check('without settings a name is taken and nothing is started', ask('programs.php', name('Sound Helper'))[0] === 200 && !fired() && !is_file("$home/fg-programs/lookup-state"));
clearstatcache();
check('only this account can open the folder', (fileperms("$home/fg-programs") & 0777) === 0700);
check('without settings nobody gets in', ask('lookup.php', null, ['X-Lookup-Password: '])[0] === 403);

$key = openssl_pkey_new(['private_key_type' => OPENSSL_KEYTYPE_EC, 'curve_name' => 'prime256v1']);
openssl_pkey_export($key, $pem);
file_put_contents("$home/fg-programs/key.pem", $pem);
file_put_contents("$home/fg-programs/lookup-settings.php", '<?php return ' . var_export(['fire_url' => "http://127.0.0.1:$port/fire.php", 'fire_token' => 'secret',
    'password_sha256' => hash('sha256', 'open sesame'), 'answers_key' => "$home/fg-programs/key.pem"], true) . ';');
sleep(3); // PHP can keep using the old settings for 2 seconds.

check('a new name starts a look-up', ask('programs.php', name('Aardvark'))[0] === 200 && count(fired()) === 1);
check('which is told nothing about the name', fired()[0] === json_encode(['Bearer secret', '{"text":"There are new names to look up."}']));
ask('programs.php', name('Badger'));
check('not again within ten minutes', count(fired()) === 1);
state(['last' => time() - 700]);
ask('programs.php', name('Badger'));
check('not while names are still arriving', count(fired()) === 1);
lastName(400);
ask('answers.php');
check('a PC that waits starts the next one when they have stopped', count(fired()) === 2);
state(['last' => time() - 4000, 'count' => 12]);
ask('programs.php', name('Badger'));
check('no more than 12 a day', count(fired()) === 2);
state(['last' => time() - 4000, 'day' => '2020-01-01']);
ask('programs.php', name('Badger'));
check('and again the next day', count(fired()) === 3 && json_decode(file_get_contents("$home/fg-programs/lookup-state"), true)['count'] === 1);

$in = ['X-Lookup-Password: open sesame'];
check('no password', ask('lookup.php')[0] === 403);
check('a wrong password', ask('lookup.php', null, ['X-Lookup-Password: x'])[0] === 403);
check('the password the other way', ask('lookup.php', null, ['Authorization: Bearer open sesame'])[0] === 200);
$before = json_decode(file_get_contents("$home/fg-programs/lookup-state"), true);
state(['fetched' => 0]);
$got = ask('lookup.php', null, $in)[1];
$after = json_decode(file_get_contents("$home/fg-programs/lookup-state"), true);
check('it is noted that the names were fetched', $after['fetched'] >= time() - 5 && $after['count'] === $before['count'] && $after['last'] === $before['last']);
$names = array_column($got['names'], 'name');
check('names to look up, the most sent first', $got['waiting'] === 3 && count($names) === 3 && $names[0] === 'Badger');
$programs = file_get_contents("$home/fg-programs/programs.json");
$many = [];
for ($i = 0; $i < 40; $i++) $many["old $i|x"] = ['name' => "old $i", 'company' => 'x', 'first' => '2026-01-01', 'count' => 9, 'versions' => [], 'folders' => [], 'sha256' => []];
for ($i = 0; $i < 10; $i++) $many["new $i|x"] = ['first' => '2026-02-02', 'count' => 1, 'name' => "new $i"] + $many['old 0|x'];
file_put_contents("$home/fg-programs/programs.json", json_encode($many));
$names = array_column(ask('lookup.php', null, $in)[1]['names'], 'name');
check('names sent often leave room for the newest', count($names) === 20 && count(preg_grep('/^new/', $names)) === 10);
file_put_contents("$home/fg-programs/handed-out", gmdate('Y-m-d') . '|145');
check('no more than 150 names a day', count(ask('lookup.php', null, $in)[1]['names']) === 5 && ask('lookup.php', null, $in)[1]['names'] === []);
state(['last' => 0, 'count' => 0]);
ask('answers.php');
check('and then no look-up is started', count(fired()) === 3);
file_put_contents("$home/fg-programs/handed-out", '2020-01-01|150');
check('until the next day', count(ask('lookup.php', null, $in)[1]['names']) === 20);
file_put_contents("$home/fg-programs/programs.json", $programs);
state(['last' => time()]);

// When it is a good time: names, seconds since the last look-up, seconds since the last name, look-ups today.
require __DIR__ . '/api/lookups.php';
check('the first name after a calm hour is looked up at once', worthStarting(1, 3600, 0, 0));
check('names that keep arriving wait to be taken together', !worthStarting(30, 1800, 30, 1));
check('until they stop', worthStarting(30, 1800, 300, 1));
check('or there are enough for one go', worthStarting(60, 700, 0, 1));
check('or an hour has gone by', worthStarting(30, 3600, 0, 1));
check('the last few of the day are not for one or two names', !worthStarting(2, 700, 900, 8) && worthStarting(20, 700, 900, 8) && worthStarting(2, 3600, 900, 8));
// A PC with 120 names, one a minute from 10:00, that asks for answers every ten minutes. The last look-up was yesterday.
[$goes, $last, $waiting] = [[], -86400, 0];
for ($minute = 0; $minute < 300; $minute++) {
    if ($minute < 120) $waiting++;
    elseif ($minute % 10 !== 0) continue;
    if ($waiting === 0 || $minute * 60 - $last < BETWEEN_LOOKUPS || !worthStarting($waiting, $minute * 60 - $last, max(0, $minute - 119) * 60, count($goes))) continue;
    [$goes[], $last, $waiting] = [$waiting, $minute * 60, 0];
}
check('120 names in two hours take ' . count($goes) . ' look-ups (' . implode(', ', $goes) . ' names)', count($goes) <= 4 && array_sum($goes) === 120);

$good = ['key' => 'badger|example audio ltd', 'what' => 'Keeps this PC’s sound settings.', 'suggest' => 'open', 'source' => 'https://example.com/badger'];
foreach ([
    'an unknown program' => ['key' => 'fox|x'], 'no source' => ['source' => 'example.com'], 'a web address' => ['what' => 'Get help at www.example.com today.'], 'a plain address' => ['what' => 'Get help at example.com today.'],
    'a phone number' => ['what' => 'Something is wrong, call 0800 123 4567.'], 'two lines' => ['what' => "Keeps this PC’s\nsound settings."], 'markup' => ['what' => 'Keeps <b>sound</b> settings.'],
    'too short' => ['what' => 'Sound'], 'too long' => ['what' => str_repeat('a ', 101) . 'b'], 'another suggestion' => ['suggest' => 'exempt'], 'times without a group' => ['suggest' => 'times'],
    'a group of its own' => ['suggest' => 'times', 'group' => 'utilities'], 'a group without times' => ['group' => 'games'], 'something extra' => ['companies' => 'x'], 'a list' => ['what' => ['x']],
    'unknown with a description' => ['suggest' => 'unknown'],
] as $what => $change) check("refused: $what", ask('lookup.php', ['answers' => [$change + $good]], $in)[0] === 400);
check('one bad answer refuses them all', ask('lookup.php', ['answers' => [$good, ['key' => 'x'] + $good]], $in)[0] === 400 && !is_file("$home/fg-programs/answers.json"));
check('no answers yet', ask('answers.php')[0] === 404);

$reply = ask('lookup.php', ['answers' => [$good, ['key' => 'aardvark|example audio ltd', 'suggest' => 'unknown']]], $in);
check('answers are saved', $reply[0] === 200 && $reply[1]['saved'] === 2 && $reply[1]['waiting'] === 1);
[$status, $signed, $headers] = ask('answers.php');
$data = base64_decode($signed['data']);
$public = json_decode($data, true);
check('signed with the second key', $status === 200 && openssl_verify($data, base64_decode($signed['signature']), openssl_pkey_get_details($key)['key'], OPENSSL_ALGO_SHA256) === 1);
check('"open" is never published', $public['kind'] === 'program-answers' && $public['answers']['badger|example audio ltd'] === ['what' => $good['what'], 'suggest' => 'choose'] && !str_contains($data, 'open'));
check('but is kept for a person', json_decode(file_get_contents("$home/fg-programs/answers.json"), true)['badger|example audio ltd']['suggest'] === 'open');
check('"unknown" is published too', $public['answers']['aardvark|example audio ltd'] === ['suggest' => 'unknown']);
$again = ask('lookup.php', ['answers' => [['what' => 'Something else altogether.'] + $good]], $in);
check('an answer that is there is never changed', $again[0] === 200 && $again[1]['saved'] === 0 && str_contains(file_get_contents("$home/fg-programs/answers.json"), $good['what']) && !str_contains(file_get_contents("$home/fg-programs/answers.json"), 'altogether'));
$tag = current(array_filter($headers, fn($h) => str_starts_with($h, 'ETag:')));
check('nothing is sent twice', ask('answers.php', null, ['If-None-Match: ' . substr($tag, 6)])[0] === 304);
ask('lookup.php', ['answers' => [['key' => 'sound helper|example audio ltd', 'what' => 'Plays games with sound.', 'suggest' => 'times', 'group' => 'games', 'source' => 'https://example.com']]], $in);
$later = json_decode(base64_decode(ask('answers.php')[1]['data']), true);
ask('programs.php', name('Advert Maker'));
ask('lookup.php', ['answers' => [['key' => 'advert maker|example audio ltd', 'what' => 'Shows adverts on the screen.', 'suggest' => 'block', 'source' => 'https://example.com']]], $in);
check('"block" waits for a person too', json_decode(base64_decode(ask('answers.php')[1]['data']), true)['answers']['advert maker|example audio ltd']['suggest'] === 'choose' &&
    json_decode(file_get_contents("$home/fg-programs/answers.json"), true)['advert maker|example audio ltd']['suggest'] === 'block');
check('each version is higher', $later['version'] > $public['version'] && count($later['answers']) === 3);
state(['last' => 0, 'count' => 0]);
ask('programs.php', name('Badger'));
check('nothing is started when every name is answered', count(fired()) === 3 && ask('lookup.php', null, $in)[1]['waiting'] === 0);
$answers = json_decode(file_get_contents("$home/fg-programs/answers.json"), true);
$answers['aardvark|example audio ltd']['day'] = $answers['badger|example audio ltd']['day'] = '2020-01-01';
file_put_contents("$home/fg-programs/answers.json", json_encode($answers));
check('one that stayed unknown is looked up again after a month', array_column(ask('lookup.php', null, $in)[1]['names'], 'name') === ['Aardvark']);
// What newer versions send as well.
$more = ['product' => 'Example Desktop', 'original' => 'Helper.exe', 'folders' => 'Example / Telemetry / collectors', 'opener' => ''];
foreach (['a part missing' => ['product' => null], 'a whole path' => ['folders' => 'C:\\Users\\x'], 'too many folders' => ['folders' => 'a1 / b1 / c1 / d1 / e1'], 'a path as the file' => ['original' => 'a/b.exe'], 'an address' => ['opener' => 'me@example.com'],
    'a list' => ['product' => ['x']], 'something extra' => ['pc' => 'x']] as $what => $change)
    check("refused: $what", ask('programs.php', array_filter($change + $more + name('Aardvark'), fn($v) => $v !== null))[0] === 400);
$answers['aardvark|example audio ltd']['day'] = gmdate('Y-m-d');
file_put_contents("$home/fg-programs/answers.json", json_encode($answers));
ask('programs.php', name('Aardvark'));
check('the same facts again change nothing', ask('lookup.php', null, $in)[1]['waiting'] === 0);
check('more facts are taken', ask('programs.php', $more + name('Aardvark'))[0] === 200);
$again = ask('lookup.php', null, $in)[1]['names'];
check('and one that stayed unknown is looked up with them', count($again) === 1 && $again[0]['products'] === ['Example Desktop'] && $again[0]['originals'] === ['Helper.exe'] &&
    $again[0]['folderNames'] === ['Example / Telemetry / collectors'] && !isset($again[0]['openers']) && $again[0]['folders'] === ['Program Files']);
ask('lookup.php', ['answers' => [['key' => 'aardvark|example audio ltd', 'suggest' => 'unknown']]], $in);
ask('programs.php', ['opener' => 'Example Service'] + $more + name('Aardvark'));
check('but only once', ask('lookup.php', null, $in)[1]['waiting'] === 0);
ask('programs.php', $more + name('Badger'));
check('one that has an answer keeps it', ask('lookup.php', null, $in)[1]['waiting'] === 0);
file_put_contents("$home/fg-programs/answers.json", '{broken');
check('answers that cannot be read are left alone', ask('lookup.php', ['answers' => [$good]], $in)[0] === 500 && file_get_contents("$home/fg-programs/answers.json") === '{broken');

// A list has to be signed with FocusGuard's own key, which isn't here.
file_put_contents("$home/public_html/updates/known-programs.json", '{"kind":"known-programs","version":4}');
$list = '{"kind":"known-programs","version":5}';
openssl_sign($list, $signature, $key, OPENSSL_ALGO_SHA256);
check('a list signed with the second key is refused', ask('lookup.php?list=known-programs', ['data' => base64_encode($list), 'signature' => base64_encode($signature)], $in)[0] === 400);
check('so is another file', ask('lookup.php?list=latest', ['data' => base64_encode($list), 'signature' => base64_encode($signature)], $in)[0] === 400);
check('and the list is as it was', file_get_contents("$home/public_html/updates/known-programs.json") === '{"kind":"known-programs","version":4}');
// With a key of our own in place of FocusGuard's.
$page = file_get_contents("$home/public_html/api/lookup.php");
file_put_contents("$home/public_html/api/lookup2.php", preg_replace('/const LIST_KEY = .*;/', 'const LIST_KEY = ' . var_export(openssl_pkey_get_details($key)['key'], true) . ';', $page));
$put = function (string $list) use ($key, $in) { openssl_sign($list, $s, $key, OPENSSL_ALGO_SHA256); return ask('lookup2.php?list=known-programs', ['data' => base64_encode($list), 'signature' => base64_encode($s)], $in)[0]; };
check('a newer signed list goes up with its signature', $put($list) === 200 && file_get_contents("$home/public_html/updates/known-programs.json") === $list && filesize("$home/public_html/updates/known-programs.json.sig") > 60);
check('the same one again, an older one and another kind do not', $put($list) === 409 && $put('{"kind":"known-programs","version":4}') === 409 && $put('{"kind":"other","version":9}') === 400);

proc_terminate($server);
foreach (["$home/fg-programs", "$home/public_html/api", "$home/public_html/updates", "$home/public_html", $home] as $dir) { array_map('unlink', array_filter(glob("$dir/*"), 'is_file')); rmdir($dir); }
echo $failed === 0 ? "All passed\n" : "$failed failed\n";
exit($failed === 0 ? 0 : 1);
