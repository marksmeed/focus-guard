<?php
// FocusGuard: what sites.php, site-answers.php and lookup.php share about websites. Opened by itself it does nothing.
//
// A PC whose parent said yes to that sends the name of a website on none of its lists. Cloudflare's family filter is asked at
// once whether it is for adults, and what it doesn't block is looked up by the same Claude scheduled task as programs (see
// lookups.php). Once there is an answer the name is deleted, and only a code made from it is kept, with the kind of website
// it is. Kept in fg-programs, outside public_html:
//   sites-waiting.json   names without an answer, for 30 days at most
//   sites-kinds.json     code => kind, the day, and who said so
//   sites-signed.json    what the PCs collect
//   sites-on             an empty file: look-ups of websites may start

require_once __DIR__ . '/lookups.php';

const SITE_KINDS = [
    // Groups a parent can block.
    'porn', 'gambling', 'dating', 'violence', 'piracy', 'vpn', 'games', 'streaming', 'social',
    // Kinds that are most likely fine. The parent is asked.
    'learning', 'reference', 'news', 'shopping', 'sport', 'hobby', 'music', 'health', 'business', 'community',
    'unclear',
];
const SITES_A_DAY = 100;            // Handed out to look-ups, whoever sent them.
const SITE_LOOKUPS_A_DAY = 10;
const SITES_AT_ONCE = 20;
const FILTER_A_DAY = 20000;         // Questions to Cloudflare.
const MOST_SITES_WAITING = 5000;
const SITE_NAMES_KEPT = 30;         // Days, without an answer.
const UNCLEAR_AGAIN_AFTER = 30;     // Days.
const MOST_KINDS = 40000;           // The newest. PCs refuse a file over 2 MB.

/** The same as SiteAnswers.CodeOf in the app. */
function siteCode(string $site): string { return substr(hash('sha256', 'focusguard-site|' . $site), 0, 16); }

/** The PC leaves these out already. Anyone can write to this address, so it is checked again. */
function isSiteName(string $s): bool {
    return strlen($s) <= 100 && preg_match('/^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.){1,4}[a-z]([a-z0-9-]{0,30}[a-z0-9])\z/', $s) === 1 &&
        !preg_match('/\.(local|lan|home|internal|localdomain|arpa|test|example|invalid|localhost|corp|onion)\z|(^|\.)(sch|ac|gov|nhs|police|mod)\.uk\z|\.(gov|edu|mil)\z/', $s);
}

/** Runs $change with the list of names and the kinds, and saves what it gives back. False when they can't be read or saved. */
function changeSites(callable $change): bool {
    $folder = programsFolder();
    if (!is_dir($folder)) @mkdir($folder, 0700, true);
    $lock = @fopen("$folder/sites-lock", 'c');
    if (!$lock || !flock($lock, LOCK_EX)) return false;
    [$waiting, $kinds] = [readList('sites-waiting.json'), readList('sites-kinds.json')];
    if ($waiting === null || $kinds === null) return false;
    $old = gmdate('Y-m-d', time() - SITE_NAMES_KEPT * 86400);
    [$names, $answers] = $change(array_filter($waiting, fn($w) => $w['first'] >= $old), $kinds);
    ksort($names, SORT_STRING); // So the order they came in can't be seen.
    if ($names != $waiting && !writeWhole("$folder/sites-waiting.json", json_encode((object)$names, JSON_PRETTY_PRINT))) return false;
    if ($answers == $kinds) return true;
    uasort($answers, fn($a, $b) => $b['day'] <=> $a['day']);
    $answers = array_slice($answers, 0, MOST_KINDS, true);
    ksort($answers, SORT_STRING);
    return publishSites($answers) && writeWhole("$folder/sites-kinds.json", json_encode((object)$answers));
}

function publishSites(array $kinds): bool {
    $file = programsFolder() . '/sites-signed.json';
    $old = json_decode((string)@file_get_contents($file), true);
    $last = json_decode((string)base64_decode($old['data'] ?? ''), true)['version'] ?? 0;
    $data = json_encode(['kind' => 'site-answers', 'version' => max(time(), $last + 1), 'sites' => (object)array_map(fn($k) => $k['kind'], $kinds)]);
    $key = openssl_pkey_get_private((string)@file_get_contents(lookupSettings()['answers_key'] ?? ''));
    return $key && openssl_sign($data, $signature, $key, OPENSSL_ALGO_SHA256) &&
        writeWhole($file, json_encode(['data' => base64_encode($data), 'signature' => base64_encode($signature)]));
}

/** Counts something once more today. False once there have been $most. */
function countToday(string $what, int $more, int $most): bool {
    $file = @fopen(programsFolder() . "/$what", 'c+');
    if (!$file || !flock($file, LOCK_EX)) return false;
    [$day, $n] = array_pad(explode('|', (string)stream_get_contents($file)), 2, '0');
    $n = ($day === gmdate('Y-m-d') ? (int)$n : 0) + $more;
    if ($n > $most) return false;
    ftruncate($file, 0);
    rewind($file);
    fwrite($file, gmdate('Y-m-d') . '|' . $n);
    return true;
}

/**
 * True when Cloudflare's family filter calls this website adult. The filter answers "0.0.0.0" for what it blocks, and it
 * blocks malware too, which the other address does without the adult websites. Null when it can't be asked.
 */
function filterSaysAdult(string $site): ?bool {
    $family = askFilter('family', $site);
    if ($family !== true) return $family;
    $security = askFilter('security', $site);
    return $security === null ? null : !$security;
}

function askFilter(string $which, string $site): ?bool {
    if (!countToday('sites-filter', 1, FILTER_A_DAY)) return null;
    $where = lookupSettings()['filter_url'] ?? 'https://%s.cloudflare-dns.com/dns-query'; // Another address only for testing.
    $curl = curl_init(sprintf($where, $which) . '?' . http_build_query(['name' => $site, 'type' => 'A']));
    curl_setopt_array($curl, [CURLOPT_RETURNTRANSFER => true, CURLOPT_CONNECTTIMEOUT => 4, CURLOPT_TIMEOUT => 6, CURLOPT_HTTPHEADER => ['Accept: application/dns-json']]);
    $reply = json_decode((string)curl_exec($curl), true);
    if (curl_getinfo($curl, CURLINFO_RESPONSE_CODE) !== 200 || !is_array($reply) || ($reply['Status'] ?? -1) !== 0) return null;
    return in_array('0.0.0.0', array_column($reply['Answer'] ?? [], 'data'), true);
}

/** Starts the same look-up as for programs, with limits of its own. Says nothing to whoever asked. */
function startSiteLookupIfDue(): void {
    $settings = lookupSettings();
    // Only once the empty file "sites-on" is there, put there after the task's text knows about websites. A file of its own, so
    // that nobody has to open the settings, which hold a key.
    if (empty($settings['fire_url']) || empty($settings['fire_token']) || !is_file(programsFolder() . '/sites-on')) return;
    $file = @fopen(programsFolder() . '/sites-state', 'c+');
    if (!$file || !flock($file, LOCK_EX | LOCK_NB)) return;
    $state = json_decode((string)stream_get_contents($file), true) ?: [];
    $today = gmdate('Y-m-d');
    $count = ($state['day'] ?? '') === $today ? (int)$state['count'] : 0;
    if (time() - (int)($state['last'] ?? 0) < BETWEEN_LOOKUPS || $count >= SITE_LOOKUPS_A_DAY || !countToday('sites-handed-out', 0, SITES_A_DAY - 1)) return;
    $names = count(readList('sites-waiting.json') ?? []);
    if ($names === 0 || !worthStarting($names, time() - (int)($state['last'] ?? 0), time() - (int)@filemtime(programsFolder() . '/sites-waiting.json'), $count)) return;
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

/** For lookup.php, once the password was right: gives names out, or takes their kinds. */
function answerSiteLookup(): void {
    if ($_SERVER['REQUEST_METHOD'] === 'GET') {
        $some = [];
        $left = 0;
        $done = changeSites(function ($names, $kinds) use (&$some, &$left) {
            $left = count($names);
            // Half sent most often and half the newest, as for programs.
            $all = array_map('strval', array_keys($names));
            shuffle($all);
            $newest = $all;
            usort($all, fn($a, $b) => $names[$b]['count'] <=> $names[$a]['count']);
            usort($newest, fn($a, $b) => $names[$b]['first'] <=> $names[$a]['first']);
            $most = SITES_AT_ONCE;
            while ($most > 0 && !countToday('sites-handed-out', min($most, $left), SITES_A_DAY)) $most--;
            $some = array_slice(array_values(array_unique(array_merge(array_slice($all, 0, intdiv($most + 1, 2)), $newest))), 0, $most);
            return [$names, $kinds];
        });
        if (!$done) reply(500, ['error' => 'Could not read the lists']);
        reply(200, ['websites' => $some, 'waiting' => $left]);
    }
    if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, ['error' => 'GET or POST']);
    $body = (string)file_get_contents('php://input', false, null, 0, 20001);
    $given = strlen($body) <= 20000 ? json_decode($body, true, 5)['websites'] ?? null : null;
    if (!is_array($given) || count($given) < 1 || count($given) > SITES_AT_ONCE * 2) reply(400, ['error' => 'Send {"websites":{"name":"kind"}}, 1 to ' . SITES_AT_ONCE * 2]);
    // One word from the list is all that is ever taken, whatever a website says.
    foreach ($given as $site => $kind) if (!in_array($kind, SITE_KINDS, true)) reply(400, ['error' => "Nothing was saved. The kind of $site must be one of: " . implode(', ', SITE_KINDS)]);
    [$saved, $left] = [0, 0];
    $done = changeSites(function ($names, $kinds) use ($given, &$saved, &$left) {
        foreach ($given as $site => $kind) {
            if (!isset($names[$site])) continue; // Only what was asked about.
            $before = $kinds[siteCode($site)]['kind'] ?? null;
            // A second look that can't tell leaves the answer there was.
            $kinds[siteCode($site)] = ['kind' => $kind === 'unclear' && $before !== null ? $before : $kind, 'day' => gmdate('Y-m-d'), 'by' => empty($names[$site]['again']) ? 'look-up' : 'second look'];
            unset($names[$site]);
            $saved++;
        }
        $left = count($names);
        return [$names, $kinds];
    });
    if (!$done) reply(500, ['error' => 'Could not save them']);
    reply(200, ['saved' => $saved, 'waiting' => $left]);
}
