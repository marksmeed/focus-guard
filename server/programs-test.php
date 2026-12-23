<?php
// Tests server/api/programs.php on PHP's own web server: php server/programs-test.php

$home = sys_get_temp_dir() . '/fg-programs-test-' . bin2hex(random_bytes(4));
mkdir("$home/public_html/api", 0700, true);
foreach (['programs', 'lookups'] as $file) copy(__DIR__ . "/api/$file.php", "$home/public_html/api/$file.php");
$port = random_int(20000, 40000);
$server = proc_open([PHP_BINARY, '-S', "127.0.0.1:$port", '-t', "$home/public_html"], [1 => ['file', '/dev/null', 'w'], 2 => ['file', '/dev/null', 'w']], $pipes);
for ($i = 0; $i < 50 && !@fsockopen('127.0.0.1', $port); $i++) usleep(100000);

$failed = 0;
function check(string $what, bool $ok): void { global $failed; echo ($ok ? 'ok   ' : 'FAIL '), $what, "\n"; if (!$ok) $failed++; }
function post($body, string $method = 'POST'): int {
    global $port;
    @file_get_contents("http://127.0.0.1:$port/api/programs.php", false, stream_context_create(['http' => [
        'method' => $method, 'header' => 'Content-Type: application/json', 'ignore_errors' => true, 'content' => is_string($body) ? $body : json_encode($body)]]));
    return (int)explode(' ', $http_response_header[0])[1];
}
function saved(): string { global $home; return (string)@file_get_contents("$home/fg-programs/programs.json"); }

$good = ['name' => 'Sound Helper', 'company' => 'Example Audio Ltd', 'version' => '2.1', 'folder' => 'Program Files', 'sha256' => str_repeat('a', 64)];
check('GET is refused', post('', 'GET') === 405);
check('a program is taken', post($good) === 200);
check('again, with another version', post(['version' => '2.2', 'sha256' => str_repeat('b', 64)] + $good) === 200);
check('another program', post(['name' => 'Aardvark'] + $good) === 200);
$list = json_decode(saved(), true);
check('counted once per program', count($list) === 2 && $list['sound helper|example audio ltd']['count'] === 2 && $list['sound helper|example audio ltd']['versions'] === ['2.1', '2.2']);
check('kept in order of name', array_key_first($list) === 'aardvark|example audio ltd');
check('only the day is kept', $list['aardvark|example audio ltd']['first'] === gmdate('Y-m-d'));
check('no address is saved anywhere', !preg_match('/127\.0\.0\.1/', saved() . file_get_contents("$home/fg-programs/lock")));
foreach ([
    'a path in the name' => ['name' => 'C:\\Users\\Sam\\thing'] + $good, 'an email address' => ['name' => 'me@example.com'] + $good, 'a new line' => ['name' => "a\nb"] + $good,
    'no company' => ['company' => ''] + $good, 'words in the version' => ['version' => '1 by Sam'] + $good, 'a folder of its own' => ['folder' => 'C:\\Users\\Sam'] + $good,
    'a wrong fingerprint' => ['sha256' => 'abc'] + $good, 'something extra' => $good + ['pc' => 'SAMS-PC'], 'a list in a field' => ['name' => ['x']] + $good,
    'something missing' => array_diff_key($good, ['folder' => 1]), 'a long name' => ['name' => str_repeat('n', 121)] + $good, 'not JSON' => 'hello', 'too much' => str_repeat(' ', 5000) . json_encode($good),
    'text that is not UTF-8' => '{"name":"' . "\xff\xfe" . 'ab","company":"Example","version":"1","folder":"AppData","sha256":"' . str_repeat('a', 64) . '"}',
] as $what => $bad) check("refused: $what", post($bad) === 400);
check('refused: a slash in the name', post(['name' => 'a/b'] + $good) === 400);
$before = saved();
check('nothing refused was saved', count(json_decode($before, true)) === 2);
file_put_contents("$home/fg-programs/lock", gmdate('Y-m-d H') . '|600');
check('no more than 600 an hour from everyone', post($good) === 429 && saved() === $before);
file_put_contents("$home/fg-programs/lock", '2020-01-01 00|600');
check('and again the next hour', post($good) === 200);
check('a company that is an A/S is taken', post(['company' => 'Example A/S'] + $good) === 200);
file_put_contents("$home/fg-programs/programs.json", '{broken');
check('a list that cannot be read is left alone', post($good) === 500 && saved() === '{broken');

proc_terminate($server);
foreach (["$home/fg-programs", "$home/public_html/api"] as $dir) array_map('unlink', glob("$dir/*"));
array_map('rmdir', ["$home/fg-programs", "$home/public_html/api", "$home/public_html", $home]);
echo $failed === 0 ? "All passed\n" : "$failed failed\n";
exit($failed === 0 ? 0 : 1);
