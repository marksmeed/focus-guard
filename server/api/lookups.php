<?php
// FocusGuard: what programs.php, answers.php and lookup.php share. Opened by itself it does nothing.
//
// When a name arrives that nobody has looked up, a Claude scheduled task is started to find out what the program does. Its
// settings are in fg-programs/lookup-settings.php, outside public_html. Without that file nothing is ever started:
//   <?php return ['fire_url' => 'https://api.anthropic.com/v1/claude_code/routines/.../fire', 'fire_token' => '...',
//                 'password_sha256' => 'of the password lookup.php asks for', 'answers_key' => '/path/to/answers-key.pem'];

const BETWEEN_LOOKUPS = 600;    // Seconds. Anyone can send a name, so this and the next line limit what it can cost.
const LOOKUPS_A_DAY = 12;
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

/** Programs nobody has looked up yet. */
function unanswered(): array {
    [$programs, $answers] = [readList('programs.json'), readList('answers.json')];
    if ($programs === null || $answers === null) return [];
    $old = gmdate('Y-m-d', time() - ASK_AGAIN_AFTER * 86400);
    return array_filter($programs, fn($key) => !isset($answers[$key]) || ($answers[$key]['suggest'] === 'unknown' && $answers[$key]['day'] < $old), ARRAY_FILTER_USE_KEY);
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

/** Starts a look-up if there are names to look up and the limits allow one. Says nothing to whoever asked. */
function startLookupIfDue(): void {
    $settings = lookupSettings();
    if (empty($settings['fire_url']) || empty($settings['fire_token'])) return;
    $file = @fopen(programsFolder() . '/lookup-state', 'c+');
    if (!$file || !flock($file, LOCK_EX | LOCK_NB)) return;
    $state = json_decode((string)stream_get_contents($file), true) ?: [];
    $today = gmdate('Y-m-d');
    $count = ($state['day'] ?? '') === $today ? (int)$state['count'] : 0;
    if (time() - (int)($state['last'] ?? 0) < BETWEEN_LOOKUPS || $count >= LOOKUPS_A_DAY || handedOut() >= NAMES_A_DAY || !unanswered()) return;
    // Counted before it is started, so one that fails can't be tried over and over.
    $save = function (string $result) use ($file, $today, $count): void {
        ftruncate($file, 0);
        rewind($file);
        fwrite($file, json_encode(['last' => time(), 'day' => $today, 'count' => $count + 1, 'result' => $result]));
        fflush($file);
    };
    $save('started');
    // None of what was sent goes along: the look-up fetches the names itself, as text that anyone may have written.
    $curl = curl_init($settings['fire_url']);
    curl_setopt_array($curl, [
        CURLOPT_POST => true, CURLOPT_RETURNTRANSFER => true, CURLOPT_CONNECTTIMEOUT => 4, CURLOPT_TIMEOUT => 8,
        CURLOPT_HTTPHEADER => ['Authorization: Bearer ' . $settings['fire_token'], 'anthropic-version: 2026-10-21', 'Content-Type: application/json'],
        CURLOPT_POSTFIELDS => json_encode(['text' => 'There are new names to look up.']),
    ]);
    curl_exec($curl);
    $save((string)(curl_errno($curl) ? curl_error($curl) : curl_getinfo($curl, CURLINFO_RESPONSE_CODE)));
}
