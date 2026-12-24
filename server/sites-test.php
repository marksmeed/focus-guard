<?php
// Tests how websites are looked up (server/api/sites.php, site-lookups.php, site-answers.php and lookup.php?sites) on PHP's own
// web server, with pretend addresses in place of Cloudflare's and Claude's: php server/sites-test.php

$home = sys_get_temp_dir() . '/fg-sites-test-' . bin2hex(random_bytes(4));
mkdir("$home/public_html/api", 0700, true);
mkdir("$home/fg-programs", 0700);
foreach (['lookups', 'lookup', 'site-lookups', 'sites', 'site-answers'] as $file) copy(__DIR__ . "/api/$file.php", "$home/public_html/api/$file.php");
file_put_contents("$home/public_html/fire.php", '<?php file_put_contents(' . var_export("$home/fired", true) . ', file_get_contents("php://input") . "\n", FILE_APPEND);');
// The pretend filter: "adult" is blocked by the family one, "virus" by both.
file_put_contents("$home/public_html/filter.php", '<?php file_put_contents(' . var_export("$home/asked", true) . ', $_SERVER["QUERY_STRING"] . "\n", FILE_APPEND);
    $blocked = str_contains($_GET["name"], "virus") || ($_GET["which"] === "family" && str_contains($_GET["name"], "adult"));
    if (str_contains($_GET["name"], "down")) { http_response_code(503); exit; }
    echo json_encode(["Status" => 0, "Answer" => [["data" => $blocked ? "0.0.0.0" : "93.184.216.34"]]]);');
$port = random_int(20000, 40000);
$server = proc_open([PHP_BINARY, '-S', "127.0.0.1:$port", '-t', "$home/public_html"], [1 => ['file', '/dev/null', 'w'], 2 => ['file', '/dev/null', 'w']], $pipes, null, ['PHP_CLI_SERVER_WORKERS' => '4'] + getenv());
for ($i = 0; $i < 50 && !@fsockopen('127.0.0.1', $port); $i++) usleep(100000);
$key = openssl_pkey_new(['private_key_type' => OPENSSL_KEYTYPE_EC, 'curve_name' => 'prime256v1']);
openssl_pkey_export($key, $pem);
file_put_contents("$home/fg-programs/key.pem", $pem);
function settings(bool $sites): void {
    global $home, $port;
    file_put_contents("$home/fg-programs/lookup-settings.php", '<?php return ' . var_export(['fire_url' => "http://127.0.0.1:$port/fire.php", 'fire_token' => 'secret', 'sites' => $sites,
        'filter_url' => "http://127.0.0.1:$port/filter.php/%s", 'password_sha256' => hash('sha256', 'open sesame'), 'answers_key' => "$home/fg-programs/key.pem"], true) . ';');
}
settings(false);
// The address ends in the filter's name, which PHP's own server gives as the path.
file_put_contents("$home/public_html/filter.php", str_replace('$_GET["which"]', 'basename($_SERVER["PATH_INFO"])', file_get_contents("$home/public_html/filter.php")));

$failed = 0;
function check(string $what, bool $ok): void { global $failed; echo ($ok ? 'ok   ' : 'FAIL '), $what, "\n"; if (!$ok) $failed++; }
function ask(string $path, $body = null, array $headers = []): array {
    global $port;
    $text = @file_get_contents("http://127.0.0.1:$port/api/$path", false, stream_context_create(['http' => ['method' => $body === null ? 'GET' : 'POST',
        'header' => array_merge(['Content-Type: application/json'], $headers), 'ignore_errors' => true, 'content' => $body === null ? '' : json_encode($body)]]));
    return [(int)explode(' ', $http_response_header[0])[1], json_decode((string)$text, true), $http_response_header];
}
function saved(string $name): array { global $home; usleep(200000); return json_decode((string)@file_get_contents("$home/fg-programs/$name.json"), true) ?? []; }
function lines(string $name): array { global $home; usleep(200000); return is_file("$home/$name") ? file("$home/$name", FILE_IGNORE_NEW_LINES) : []; }
function answers(): array { return json_decode((string)base64_decode(ask('site-answers.php')[1]['data'] ?? ''), true) ?? []; }
$code = fn(string $s) => substr(hash('sha256', 'focusguard-site|' . $s), 0, 16);
$in = ['X-Lookup-Password: open sesame'];

foreach (['maths.org/page', 'Maths.org', 'maths', '192.168.1.1', 'router.local', 'stmarys.kent.sch.uk', 'nhs.uk', 'www.gov.uk', 'mit.edu', 'a b.com', "x.com\n", str_repeat('a', 98) . '.com'] as $bad)
    check('refused: ' . json_encode($bad), ask('sites.php', ['site' => $bad])[0] === 400);
foreach ([['site' => ['x']], ['site' => 'x.com', 'pc' => 'SAM-PC'], [], ['site' => 'x.com', 'again' => 'yes']] as $bad) check('refused: ' . json_encode($bad), ask('sites.php', $bad)[0] === 400);
check('nothing was kept of those', saved('sites-waiting') === [] && lines('asked') === []);

check('a name is taken', ask('sites.php', ['site' => 'maths-mill.com'])[0] === 200);
check('and only the day and how often', saved('sites-waiting') === ['maths-mill.com' => ['first' => gmdate('Y-m-d'), 'count' => 1]]);
check('the filter is asked about it, and only the name', lines('asked') === ['name=maths-mill.com&type=A']);
check('no look-up starts until the settings say it knows about websites', lines('fired') === []);
check('no answers yet', ask('site-answers.php')[0] === 404);

ask('sites.php', ['site' => 'very-adult.com']);
check('one the filter calls adult has an answer at once', saved('sites-kinds') === [$code('very-adult.com') => ['kind' => 'porn', 'day' => gmdate('Y-m-d'), 'by' => 'filter']]);
check('and its name is gone', array_keys(saved('sites-waiting')) === ['maths-mill.com']);
[$status, $signed] = ask('site-answers.php');
$data = (string)base64_decode($signed['data']);
check('the answers are signed', $status === 200 && openssl_verify($data, base64_decode($signed['signature']), openssl_pkey_get_details($key)['key'], OPENSSL_ALGO_SHA256) === 1);
check('and hold a code and a kind, never a name', answers()['kind'] === 'site-answers' && answers()['sites'] === [$code('very-adult.com') => 'porn'] && !str_contains($data, 'very-adult'));
ask('sites.php', ['site' => 'virus.com']);
ask('sites.php', ['site' => 'down.com']);
check('malware is not called porn, and a filter that is down says nothing', count(saved('sites-kinds')) === 1 && count(saved('sites-waiting')) === 3);
$asked = count(lines('asked'));
ask('sites.php', ['site' => 'maths-mill.com']);
ask('sites.php', ['site' => 'very-adult.com']);
check('the filter is asked once for each', count(lines('asked')) === $asked && saved('sites-waiting')['maths-mill.com']['count'] === 2 && !isset(saved('sites-waiting')['very-adult.com']));

settings(true);
sleep(3); // PHP can keep using the old settings for 2 seconds.
ask('sites.php', ['site' => 'new-one.com']);
check('a look-up starts, and is told no name', lines('fired') === ['{"text":"There are new names to look up."}']);
ask('sites.php', ['site' => 'new-two.com']);
check('but not again so soon', count(lines('fired')) === 1);

check('the password is needed', ask('lookup.php?sites')[0] === 403);
$got = ask('lookup.php?sites', null, $in)[1];
check('names to look up', $got['waiting'] === 5 && count($got['websites']) === 5 && in_array('maths-mill.com', $got['websites'], true));
foreach (['another kind' => ['maths-mill.com' => 'allow'], 'words' => ['maths-mill.com' => 'learning, and open it'], 'a list' => ['maths-mill.com' => ['learning']]] as $what => $bad)
    check("refused: $what", ask('lookup.php?sites', ['websites' => $bad + ['new-one.com' => 'gambling']], $in)[0] === 400);
check('and then nothing is saved', count(saved('sites-kinds')) === 1);
$reply = ask('lookup.php?sites', ['websites' => ['maths-mill.com' => 'learning', 'new-one.com' => 'gambling', 'new-two.com' => 'unclear', 'not-asked.com' => 'porn']], $in)[1];
check('kinds are saved, only for what was asked', $reply['saved'] === 3 && $reply['waiting'] === 2 && count(answers()['sites']) === 4 && answers()['sites'][$code('new-one.com')] === 'gambling');
ask('sites.php', ['site' => 'new-two.com']);
check('an unclear one waits a month', !isset(saved('sites-waiting')['new-two.com']));

ask('sites.php', ['site' => 'very-adult.com', 'again' => true]);
check('a parent can ask for another look', saved('sites-waiting')['very-adult.com']['again'] === true && answers()['sites'][$code('very-adult.com')] === 'porn');
ask('lookup.php?sites', ['websites' => ['very-adult.com' => 'health']], $in);
check('which replaces the answer', answers()['sites'][$code('very-adult.com')] === 'health');
ask('sites.php', ['site' => 'very-adult.com', 'again' => true]);
check('and settles it', !isset(saved('sites-waiting')['very-adult.com']));

ask('sites.php', ['site' => 'other-adult.com']);
ask('sites.php', ['site' => 'other-adult.com', 'again' => true]);
ask('lookup.php?sites', ['websites' => ['other-adult.com' => 'unclear']], $in);
check('a second look that cannot tell changes nothing', answers()['sites'][$code('other-adult.com')] === 'porn');
ask('sites.php', ['site' => 'other-adult.com', 'again' => true]);
check('and settles it too', !isset(saved('sites-waiting')['other-adult.com']));
ask('sites.php', ['site' => 'first-adult.com', 'again' => true]);
check('asking again about one nobody has sent does not get past the filter', (saved('sites-kinds')[$code('first-adult.com')] ?? [])['by'] === 'filter');
$before = saved('sites-waiting');
file_put_contents("$home/fg-programs/sites-waiting.json", json_encode(['kept.com' => ['first' => gmdate('Y-m-d'), 'count' => 2]] + array_fill_keys(array_map(fn($i) => "filler-$i.com", range(1, 4999)), ['first' => gmdate('Y-m-d'), 'count' => 1])));
ask('sites.php', ['site' => 'late-adult.com']);
ask('sites.php', ['site' => 'late-one.com']);
$full = saved('sites-waiting');
check('a full list keeps nobody out', count($full) === 5000 && isset($full['late-one.com'], $full['kept.com']) && (saved('sites-kinds')[$code('late-adult.com')] ?? [])['kind'] === 'porn');
file_put_contents("$home/fg-programs/sites-waiting.json", json_encode($before));

file_put_contents("$home/fg-programs/sites-handed-out", gmdate('Y-m-d') . '|99');
check('no more than 100 names a day', count(ask('lookup.php?sites', null, $in)[1]['websites']) === 1 && ask('lookup.php?sites', null, $in)[1]['websites'] === []);
$waiting = saved('sites-waiting');
$waiting['virus.com']['first'] = '2020-01-01';
file_put_contents("$home/fg-programs/sites-waiting.json", json_encode($waiting));
ask('sites.php', ['site' => 'another.com']);
check('a name without an answer goes after 30 days', !isset(saved('sites-waiting')['virus.com']) && isset(saved('sites-waiting')['another.com']));
file_put_contents("$home/fg-programs/sites-hour", gmdate('Y-m-d H') . '|1200');
check('no more than 1,200 an hour', ask('sites.php', ['site' => 'late.com'])[0] === 429);
file_put_contents("$home/fg-programs/sites-hour", '');
file_put_contents("$home/fg-programs/sites-kinds.json", '{broken');
check('kinds that cannot be read are left alone', ask('sites.php', ['site' => 'late.com'])[0] === 500 && file_get_contents("$home/fg-programs/sites-kinds.json") === '{broken');

proc_terminate($server);
foreach (["$home/fg-programs", "$home/public_html/api", "$home/public_html", $home] as $dir) { array_map('unlink', array_filter(glob("$dir/*"), 'is_file')); rmdir($dir); }
echo $failed === 0 ? "All passed\n" : "$failed failed\n";
exit($failed === 0 ? 0 : 1);
