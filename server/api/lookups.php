<?php
// FocusGuard: what programs.php, answers.php and lookup.php share. Opened by itself it does nothing.
//
// When a name arrives that nobody has looked up, a Claude scheduled task is started to find out what the program does. Its
// settings are in fg-programs/lookup-settings.php, outside public_html. Without that file nothing is ever started:
//   <?php return ['fire_url' => 'https://api.anthropic.com/v1/claude_code/routines/.../fire', 'fire_token' => '...',
//                 'password_sha256' => 'of the password lookup.php asks for', 'answers_key' => '/path/to/answers-key.pem'];

const BETWEEN_LOOKUPS = 600;    // Seconds. Anyone can send a name, so this and the next line limit what it can cost.
const LOOKUPS_A_DAY = 12;
const ONE_GO = 60;              // Names, as many as one look-up gets through.
const STOPPED_ARRIVING = 300;   // Seconds without a name.
const LONGEST_WAIT = 3600;      // Seconds, while names keep arriving.
const KEPT_BACK = 4;            // Of the day's look-ups: not for fewer names than the next line.
const ENOUGH_NAMES = 20;
const NAMES_A_DAY = 150;        // Handed out to look-ups, whoever sent them.
const ASK_AGAIN_AFTER = 30;     // Days, for a program nothing could be found out about.

function programsFolder(): string { return dirname(__DIR__, 2) . '/fg-programs'; }

function lookupSettings(): array {
    // Uploading by FTP leaves the folder open to other accounts on the same server, and the settings hold a key.
    if (((int)@fileperms(programsFolder()) & 077) !== 0) @chmod(programsFolder(), 0700);
    $file = programsFolder() . '/lookup-settings.php';
    $settings = is_file($file) ? include $file : [];
    return is_array($settings) ? $settings : [];
}

/** A list kept as JSON. Null when it is there but can't be read, so that it is never written over. */
function readList(string $name): ?array {
    $file = programsFolder() . '/' . $name;
    if (!is_file($file)) return [];
    $list = json_decode((string)file_get_contents($file), true);
    return is_array($list) ? $list : null;
}

function writeWhole(string $file, string $text): bool {
    return @file_put_contents($file . '.new', $text) === strlen($text) && @rename($file . '.new', $file);
}

/** Programs nobody has looked up yet, or could find out about before more was known of them. */
function unanswered(): array {
    [$programs, $answers] = [readList('programs.json'), readList('answers.json')];
    if ($programs === null || $answers === null) return [];
    $old = gmdate('Y-m-d', time() - ASK_AGAIN_AFTER * 86400);
    return array_filter($programs, fn($p, $key) => !isset($answers[$key]) || ($answers[$key]['suggest'] === 'unknown' &&
        ($answers[$key]['day'] < $old || (!empty($p['more']) && empty($answers[$key]['more'])))), ARRAY_FILTER_USE_BOTH);
}

/** Lets the PC go, so that it doesn't wait for what comes next. */
function finishReply(): void {
    if (function_exists('fastcgi_finish_request')) fastcgi_finish_request();
    elseif (function_exists('litespeed_finish_request')) litespeed_finish_request();
}

/** How many names look-ups were given today, after adding $more. */
function handedOut(int $more = 0): int {
    $file = @fopen(programsFolder() . '/handed-out', 'c+');
    if (!$file || !flock($file, LOCK_EX)) return NAMES_A_DAY;
    [$day, $n] = array_pad(explode('|', (string)stream_get_contents($file)), 2, '0');
    $n = ($day === gmdate('Y-m-d') ? (int)$n : 0) + $more;
    ftruncate($file, 0);
    rewind($file);
    fwrite($file, gmdate('Y-m-d') . '|' . $n);
    return $n;
}

/**
 * Whether now is a good time, so that a long list is looked up in a few goes. A PC sends its names one at a time, about one a
 * minute, and asks for answers every ten minutes afterwards. After a calm hour the first name is looked up at once. Then names
 * are gathered until they stop arriving, there are as many as one look-up takes, or an hour has gone by.
 */
function worthStarting(int $names, int $sinceLookup, int $sinceName, int $count): bool {
    if ($names >= ONE_GO || $sinceLookup >= LONGEST_WAIT) return true;
    // The day's last few are kept for a long list, or for an hour later.
    return $sinceName >= STOPPED_ARRIVING && ($count < LOOKUPS_A_DAY - KEPT_BACK || $names >= ENOUGH_NAMES);
}

/** Sends a signed file from fg-programs, or says that the PC has it already. */
function sendSigned(string $name): void {
    header('Content-Type: application/json');
    header('Cache-Control: no-cache');
    $file = programsFolder() . '/' . $name;
    if ($_SERVER['REQUEST_METHOD'] !== 'GET') http_response_code(405);
    elseif (!is_file($file)) http_response_code(404);
    else {
        $text = (string)file_get_contents($file);
        $tag = '"' . substr(hash('sha256', $text), 0, 32) . '"';
        header('ETag: ' . $tag);
        // The server may add "-gzip" to the tag or a W/ in front.
        if (str_contains($_SERVER['HTTP_IF_NONE_MATCH'] ?? '', trim($tag, '"'))) http_response_code(304);
        else echo $text;
    }
}

/** Starts the scheduled task. None of what was sent goes along: it fetches the names itself, as text that anyone may have written. */
function fireLookup(array $settings): string {
    $curl = curl_init($settings['fire_url']);
    curl_setopt_array($curl, [
        CURLOPT_POST => true, CURLOPT_RETURNTRANSFER => true, CURLOPT_CONNECTTIMEOUT => 4, CURLOPT_TIMEOUT => 8,
        CURLOPT_HTTPHEADER => ['Authorization: Bearer ' . $settings['fire_token'], 'anthropic-version: 2026-10-21', 'Content-Type: application/json'],
        CURLOPT_POSTFIELDS => json_encode(['text' => 'There are new names to look up.']),
    ]);
    curl_exec($curl);
    return (string)(curl_errno($curl) ? curl_error($curl) : curl_getinfo($curl, CURLINFO_RESPONSE_CODE));
}

/** Notes that a look-up really got its names. Without it, one that the hosting turned away looks the same as one that worked. */
function noteFetched(): void {
    $file = @fopen(programsFolder() . '/lookup-state', 'c+');
    if (!$file || !flock($file, LOCK_EX)) return;
    $state = json_decode((string)stream_get_contents($file), true);
    if (!is_array($state)) return;
    ftruncate($file, 0);
    rewind($file);
    fwrite($file, json_encode(['fetched' => time()] + $state));
}

/** Starts a look-up if there are names to look up and the limits allow one. Says nothing to whoever asked. */
function startLookupIfDue(): void {
    $settings = lookupSettings();
    if (empty($settings['fire_url']) || empty($settings['fire_token'])) return;
    $file = @fopen(programsFolder() . '/lookup-state', 'c+');
    if (!$file || !flock($file, LOCK_EX | LOCK_NB)) return;
    $state = json_decode((string)stream_get_contents($file), true) ?: [];
    $today = gmdate('Y-m-d');
    $count = ($state['day'] ?? '') === $today ? (int)$state['count'] : 0;
    $passed = time() - (int)($state['last'] ?? 0);
    if ($passed < BETWEEN_LOOKUPS || $count >= LOOKUPS_A_DAY || handedOut() >= NAMES_A_DAY) return;
    $names = count(unanswered());
    if ($names === 0 || !worthStarting($names, $passed, time() - (int)@filemtime(programsFolder() . '/programs.json'), $count)) return;
    // Counted before it is started, so one that fails can't be tried over and over.
    $save = function (string $result) use ($file, $today, $count): void {
        ftruncate($file, 0);
        rewind($file);
        fwrite($file, json_encode(['last' => time(), 'day' => $today, 'count' => $count + 1, 'result' => $result]));
        fflush($file);
    };
    $save('started');
    $save(fireLookup($settings));
}
