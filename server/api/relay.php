<?php
// FocusGuard: passes sealed messages between a PC and the parents' phones, and forwards sealed alerts.
//
// Everything in a "body" is encrypted by the PC or the phone, with keys this server never sees (docs/phone-link.md).
// It stores random ids, hashes of their tokens, when each last connected, and the latest sealed messages. Nothing else.
//
// Settings (database and alert-signing key) are in ../../fg-relay/config.php, outside public_html. server/relay-setup.php
// makes that file's key and the tables.
//
// Run from the command line every 5 minutes, it sends the alerts a PC left for when it goes quiet:
//   php relay.php watch
//
// With 'apple_key' (the .p8 file's text), 'apple_key_id' and 'apple_team' in that file, the iPhone app gets alerts too.
// With 'nudge_url' and 'nudge_secret' in that file, PCs keep a line open to cloudflare/worker.js and are told when to ask.

declare(strict_types=1);

header('Content-Type: application/json');
header('Cache-Control: no-store');
header('X-Content-Type-Options: nosniff');

const MESSAGE_SECONDS = 600;      // how long a phone's message waits for the PC
const RULES_SECONDS = 1209600;    // and rules from another of the parent's PCs, for one that is off: 14 days
const OFFER_SECONDS = 1200;       // a little longer than the PC keeps its side
const IDLE_SECONDS = 30;          // how often a PC asks while no phone has the app open; most of the server's work
const LINE_IDLE_SECONDS = 300;    // under MESSAGE_SECONDS, so a missed nudge never loses a message; the same for a PC with a line open, which is told when there is something to collect
const LINE_BUSY_SECONDS = 15;     // and while a phone has the app open or a code is showing
const LINE_RETRY_SECONDS = 60;    // after a nudge fails, none is tried for this long
const LINE_TRUST_SECONDS = 600;   // and PCs ask as often as they would without a line for this long, or until one works
const WATCHING_SECONDS = 45;      // a phone that asked this recently has the app open
const UNUSED_SECONDS = 31536000;  // ids unused for a year are removed
const QUIET_SECONDS = 900;        // a PC that is on asks at least every 5 minutes, so after this long something is wrong
const QUIET_AGAIN_SECONDS = 3600; // between two of those alerts to one phone
const AWAY_SECONDS = 172800;      // a PC that said goodbye can be off for this long before parents are told
const QUIET_KEEP_SECONDS = 86400; // a phone that is off still gets one when it is next on
const MAX_PHONES = 10;
const MAX_WAITING = 50;
const RULES_LENGTH = 60000;       // the most that fits in fg_messages is 65535
const SLOTS = ['now' => 65536, 'apps' => 262144, 'activity' => 131072, 'sites' => 262144, 'report' => 262144, 'preview' => 204800, 'rules' => 262144];
const PUSH_HOSTS = '/^(web\.push\.apple\.com|fcm\.googleapis\.com|updates\.push\.services\.mozilla\.com|[a-z0-9-]+(\.[a-z0-9-]+)?\.notify\.windows\.com)$/';
const APPLE_PHONE = '#^https://api(\.sandbox)?\.push\.apple\.com/3/device/[0-9a-f]{64,200}$#D'; // the iPhone app; the Home Screen app has an address on web.push.apple.com
const APPLE_APP = 'uk.focuscollie.app';
const APPLE_MOST = 4096;          // bytes in one alert

final class Refusal extends Exception {
    public function __construct(public string $reason, public int $status = 400) { parent::__construct($reason); }
}

function answer(array $data, int $status = 200): void {
    http_response_code($status);
    echo json_encode($data, JSON_UNESCAPED_SLASHES);
}

function text(array $in, string $name, string $pattern): string {
    $value = $in[$name] ?? null;
    if (!is_string($value) || !preg_match($pattern, $value)) throw new Refusal("bad $name");
    return $value;
}

function id(array $in, string $name): string { return text($in, $name, '/^[A-Za-z0-9_-]{22}$/D'); }

function body(array $in, int $max): string {
    $value = $in['body'] ?? null;
    if (!is_string($value) || strlen($value) > $max) throw new Refusal('bad body', 413);
    if (!preg_match('/^[A-Za-z0-9_-]+$/D', $value)) throw new Refusal('bad body');
    return $value;
}

function run(PDO $db, string $sql, array $args = []): PDOStatement {
    $q = $db->prepare($sql);
    $q->execute($args);
    return $q;
}

/** Counts one use of $key and refuses once it is over $max in the current hour. */
function limit(PDO $db, string $key, int $max): void {
    $hour = intdiv(time(), 3600);
    $hash = hash('sha256', "focusguard:$hour:$key");
    run($db, 'INSERT INTO fg_limits (id, hour, uses) VALUES (?, ?, 1) ON DUPLICATE KEY UPDATE uses = uses + 1', [$hash, $hour]);
    if ((int)run($db, 'SELECT uses FROM fg_limits WHERE id = ?', [$hash])->fetchColumn() > $max) throw new Refusal('too many', 429);
}

function signIn(PDO $db, string $table, string $id, string $token, string $missing): array {
    $row = run($db, "SELECT * FROM $table WHERE id = ?", [$id])->fetch();
    if (!$row) throw new Refusal($missing, 403);
    if (!hash_equals($row['token'], hash('sha256', $token))) throw new Refusal('denied', 403);
    return $row;
}

function b64u(string $data): string { return rtrim(strtr(base64_encode($data), '+/', '-_'), '='); }

/** A signed address on the Worker that holds PCs' lines, or null when it isn't set up. */
function lineAddress(array $config, string $use, string $id, int $seconds): ?string {
    if (empty($config['nudge_url']) || empty($config['nudge_secret'])) return null;
    $name = b64u(hash('sha256', "focusguard/line|$id", true));
    $expires = time() + $seconds;
    $base = rtrim($config['nudge_url'], '/');
    if ($use === 'listen') $base = preg_replace('/^http/', 'ws', $base);
    return "$base/$use/$name/$expires/" . b64u(hash_hmac('sha256', "$use|$name|$expires", $config['nudge_secret'], true));
}

function settings(): string { return getenv('FG_RELAY_CONFIG') ?: dirname(__DIR__, 2) . '/fg-relay/config.php'; }

function connect(array $config): PDO {
    return new PDO($config['dsn'], $config['user'], $config['password'], [
        PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION, PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC, PDO::ATTR_EMULATE_PREPARES => false,
    ]);
}

/** Seconds since a nudge last failed with none working after it, or null. Kept in the limits table, where it goes by itself. */
function nudgeFailed(PDO $db): ?int {
    $at = run($db, 'SELECT uses FROM fg_limits WHERE id = ?', [hash('sha256', 'focusguard:nudge-failed')])->fetchColumn();
    return $at === false ? null : max(0, time() - (int)$at);
}

/** Whether PCs can count on being told when to ask. */
function lineWorks(PDO $db, array $config): bool {
    if (empty($config['nudge_url']) || empty($config['nudge_secret'])) return false;
    $failed = nudgeFailed($db);
    return $failed === null || $failed >= LINE_TRUST_SECONDS;
}

/** Tells a PC or a phone to ask now. If this fails, it still asks by itself later. */
function nudge(?PDO &$db, array $config, string $id): void {
    if (!$address = lineAddress($config, 'nudge', $id, 300)) return;
    $failed = nudgeFailed($db);
    if ($failed !== null && $failed < LINE_RETRY_SECONDS) return;
    $db = null; // So a slow answer doesn't hold a database connection.
    // The sender has its answer already where PHP can finish early; elsewhere it waits, but not for long.
    if (function_exists('fastcgi_finish_request')) fastcgi_finish_request();
    elseif (function_exists('litespeed_finish_request')) litespeed_finish_request();
    $curl = curl_init($address);
    curl_setopt_array($curl, [CURLOPT_POST => true, CURLOPT_POSTFIELDS => '', CURLOPT_RETURNTRANSFER => true, CURLOPT_CONNECTTIMEOUT => 1, CURLOPT_TIMEOUT => 2]);
    curl_exec($curl);
    $status = (int)curl_getinfo($curl, CURLINFO_RESPONSE_CODE);
    if ($status === 200 && $failed === null) return;
    $note = hash('sha256', 'focusguard:nudge-failed');
    if ($status === 200) { run(connect($config), 'DELETE FROM fg_limits WHERE id = ?', [$note]); return; }
    error_log("FocusGuard relay: nudge got $status");
    run(connect($config), 'INSERT INTO fg_limits (id, hour, uses) VALUES (?, ?, ?) ON DUPLICATE KEY UPDATE hour = VALUES(hour), uses = VALUES(uses)', [$note, intdiv(time(), 3600) + 1, time()]);
}

/** A note signed with an ES256 key (RFC 7519). */
function signedNote(array $header, array $claims, string $key): string {
    $input = b64u(json_encode($header)) . '.' . b64u(json_encode($claims, JSON_UNESCAPED_SLASHES));
    if (!@openssl_sign($input, $der, $key, OPENSSL_ALGO_SHA256)) throw new RuntimeException('Could not sign');
    // OpenSSL writes SEQUENCE { INTEGER r, INTEGER s }; the note needs r and s as 32 bytes each.
    $at = 2;
    $raw = '';
    for ($i = 0; $i < 2; $i++) {
        $length = ord($der[$at + 1]);
        $raw .= str_pad(ltrim(substr($der, $at + 2, $length), "\0"), 32, "\0", STR_PAD_LEFT);
        $at += 2 + $length;
    }
    return "$input." . b64u($raw);
}

/** Tells the push service who is sending (RFC 8292). */
function vapid(array $config, string $endpoint): string {
    $claims = ['aud' => 'https://' . parse_url($endpoint, PHP_URL_HOST), 'exp' => time() + 43200, 'sub' => $config['vapid_subject']];
    return 'vapid t=' . signedNote(['typ' => 'JWT', 'alg' => 'ES256'], $claims, $config['vapid_private']) . ", k={$config['vapid_public']}";
}

/** The same for the iPhone app. Apple wants one note used for 20 minutes to an hour, so it is kept beside the settings. */
function appleNote(array $config): string {
    $file = dirname(settings()) . '/apple-note.json';
    $kept = json_decode((string)@file_get_contents($file), true);
    if (is_array($kept) && ($kept['at'] ?? 0) > time() - 2700 && $kept['at'] <= time() && ($kept['key'] ?? null) === $config['apple_key_id']) return $kept['note'];
    $note = signedNote(['alg' => 'ES256', 'kid' => $config['apple_key_id']], ['iss' => $config['apple_team'], 'iat' => time()], $config['apple_key']);
    $new = @tempnam(dirname($file), 'note'); // Only this server's own account can read what tempnam makes.
    if (!$new || dirname($new) !== dirname($file) || file_put_contents($new, json_encode(['at' => time(), 'key' => $config['apple_key_id'], 'note' => $note])) === false || !rename($new, $file)) {
        if ($new) @unlink($new);
        error_log('FocusGuard relay: the note for Apple was not kept, and Apple refuses too many new ones');
    }
    return $note;
}

/** Hands a sealed alert to Apple for the iPhone app, which opens it (ios/AlertService). Until then it only says to open the app. */
function pushApple(array $config, string $endpoint, string $sealed, int $keep): void {
    if (empty($config['apple_key']) || empty($config['apple_key_id']) || empty($config['apple_team'])) throw new Refusal('apple not set up', 503); // The PC tries again later.
    $payload = ['aps' => ['alert' => ['title' => 'FocusCollie', 'body' => 'Open the app to see what’s new.'], 'sound' => 'default', 'mutable-content' => 1], 'sealed' => b64u($sealed)];
    $json = json_encode($payload, JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE);
    if (strlen($json) > APPLE_MOST) { unset($payload['sealed']); $json = json_encode($payload, JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE); }
    try { $note = appleNote($config); }
    catch (RuntimeException $e) { error_log('FocusGuard relay: apple_key can\'t be used'); throw new Refusal('apple not set up', 503); } // Other phones' alerts still go.
    $curl = curl_init($endpoint);
    curl_setopt_array($curl, [
        CURLOPT_POST => true, CURLOPT_POSTFIELDS => $json, CURLOPT_RETURNTRANSFER => true, CURLOPT_FOLLOWLOCATION => false, CURLOPT_TIMEOUT => 15,
        CURLOPT_HTTP_VERSION => CURL_HTTP_VERSION_2TLS, // Apple takes nothing older.
        CURLOPT_HTTPHEADER => ['Content-Type: application/json', 'Authorization: bearer ' . $note, 'apns-topic: ' . APPLE_APP, 'apns-push-type: alert', 'apns-priority: 10', 'apns-expiration: ' . (time() + $keep)],
    ]);
    $reply = curl_exec($curl);
    $status = (int)curl_getinfo($curl, CURLINFO_RESPONSE_CODE);
    $reason = json_decode((string)$reply, true)['reason'] ?? '';
    if ($status === 410 || in_array($reason, ['BadDeviceToken', 'DeviceTokenNotForTopic'], true)) throw new Refusal('gone', 410);
    if ($status !== 200) { error_log("FocusGuard relay: Apple said $status $reason"); throw new Refusal("push $status", 502); }
}

/** @param int $keep How many seconds the push service keeps it for a phone that is off. */
function push(array $config, string $endpoint, string $sealed, int $keep = 1800): void {
    $url = parse_url($endpoint);
    $ok = is_array($url) && ($url['scheme'] ?? '') === 'https' && preg_match(PUSH_HOSTS, $url['host'] ?? '')
        && !isset($url['port']) && !isset($url['user']) && !isset($url['pass']);
    $test = $config['push_test_prefix'] ?? null; // A test setup can send alerts to itself instead.
    if (preg_match(APPLE_PHONE, $endpoint) || ($test !== null && str_starts_with($endpoint, "{$test}3/device/"))) { pushApple($config, $endpoint, $sealed, $keep); return; }
    if (!$ok && !($test !== null && str_starts_with($endpoint, $test))) throw new Refusal('bad endpoint');
    $curl = curl_init($endpoint);
    curl_setopt_array($curl, [
        CURLOPT_POST => true,
        CURLOPT_POSTFIELDS => $sealed,
        CURLOPT_RETURNTRANSFER => true,
        CURLOPT_FOLLOWLOCATION => false,
        CURLOPT_TIMEOUT => 15,
        CURLOPT_HTTPHEADER => [
            'Content-Type: application/octet-stream', 'Content-Encoding: aes128gcm', "TTL: $keep", 'Urgency: high',
            'Authorization: ' . vapid($config, $endpoint),
        ],
    ]);
    curl_exec($curl);
    $status = (int)curl_getinfo($curl, CURLINFO_RESPONSE_CODE);
    if ($status === 404 || $status === 410) throw new Refusal('gone', 410);
    if ($status < 200 || $status > 299) throw new Refusal("push $status", 502);
}

/** @param ?string $tell Set to the PC or phone that should ask now. */
function handle(PDO $db, array $config, array $in, ?string &$tell): array {
    $now = time();
    $op = is_string($in['op'] ?? null) ? $in['op'] : '';
    if ($op === 'key') return ['key' => $config['vapid_public']];

    // One IPv6 connection has a whole /64 to itself, so that part is what counts.
    $connection = (string)($_SERVER['REMOTE_ADDR'] ?? '');
    if (str_contains($connection, ':')) $connection = bin2hex(substr((string)inet_pton($connection), 0, 8));
    $pc = id($in, 'pc');
    $token = text($in, 'token', '/^[A-Za-z0-9_-]{43}$/D');

    if ($op === 'pc.register') {
        $row = run($db, 'SELECT token FROM fg_pcs WHERE id = ?', [$pc])->fetch();
        if (!$row) {
            limit($db, "register:$connection", 20);
            $db->beginTransaction();
            $new = run($db, 'INSERT IGNORE INTO fg_pcs (id, token, seen) VALUES (?, ?, ?)', [$pc, hash('sha256', $token), $now])->rowCount();
            // A PC this server has forgotten brings its phones back with it.
            foreach ($new ? array_slice(is_array($in['phones'] ?? null) ? $in['phones'] : [], 0, MAX_PHONES) : [] as $p) {
                if (!is_array($p)) throw new Refusal('bad phones');
                run($db, 'INSERT IGNORE INTO fg_phones (id, pc, token, seen) VALUES (?, ?, ?, ?)', [id($p, 'id'), $pc, text($p, 'token', '/^[0-9a-f]{64}$/D'), $now - WATCHING_SECONDS]);
            }
            $db->commit();
        }
        signIn($db, 'fg_pcs', $pc, $token, 'unknown');
        return [];
    }

    if ($op === 'phone.pair') {
        limit($db, "pair:$connection", 30);
        $phone = id($in, 'phone');
        $pair = id($in, 'pair');
        $body = body($in, 2048);
        $db->beginTransaction();
        // Deleting the offer is what claims it, so two phones can't use one code.
        $claimed = run($db, 'DELETE FROM fg_offers WHERE id = ? AND pc = ? AND expires > ?', [$pair, $pc, $now])->rowCount();
        if ($claimed !== 1) { $db->rollBack(); throw new Refusal('expired', 404); }
        if ((int)run($db, 'SELECT COUNT(*) FROM fg_phones WHERE pc = ?', [$pc])->fetchColumn() >= MAX_PHONES) {
            $db->rollBack();
            throw new Refusal('too many phones', 409);
        }
        if (run($db, 'INSERT IGNORE INTO fg_phones (id, pc, token, seen) VALUES (?, ?, ?, ?)', [$phone, $pc, hash('sha256', $token), $now])->rowCount() !== 1) {
            $db->rollBack();
            throw new Refusal('bad phone', 409);
        }
        run($db, 'INSERT INTO fg_messages (pc, phone, kind, body, expires) VALUES (?, ?, ?, ?, ?)', [$pc, $phone, 'pair', $body, $now + MESSAGE_SECONDS]);
        $db->commit();
        $tell = $pc;
        return [];
    }

    if (str_starts_with($op, 'phone.')) {
        $phone = id($in, 'phone');
        // If the PC is missing too, this server has lost its data and the PC will put both back.
        $known = run($db, 'SELECT 1 FROM fg_pcs WHERE id = ?', [$pc])->fetchColumn();
        $row = signIn($db, 'fg_phones', $phone, $token, $known ? 'gone' : 'waiting');
        if ($row['pc'] !== $pc) throw new Refusal('gone', 403);
        switch ($op) {
            case 'phone.poll':
                run($db, 'UPDATE fg_phones SET seen = ? WHERE id = ?', [$now, $phone]);
                if ((int)$row['seen'] <= $now - WATCHING_SECONDS) $tell = $pc; // The app has just been opened.
                $have = is_array($in['have'] ?? null) ? $in['have'] : [];
                $slots = [];
                foreach (run($db, 'SELECT slot, version FROM fg_slots WHERE phone = ?', [$phone])->fetchAll() as $s) {
                    if ((int)($have[$s['slot']] ?? 0) === (int)$s['version']) continue;
                    $full = run($db, 'SELECT version, body FROM fg_slots WHERE phone = ? AND slot = ?', [$phone, $s['slot']])->fetch();
                    if ($full) $slots[$s['slot']] = ['version' => (int)$full['version'], 'body' => $full['body']];
                }
                $seen = (int)run($db, 'SELECT seen FROM fg_pcs WHERE id = ?', [$pc])->fetchColumn();
                $lineWorks = lineWorks($db, $config);
                return [
                    'time' => (int)(microtime(true) * 1000), 'pcSeen' => max(0, $now - $seen), 'slots' => (object)$slots,
                    'lineWorks' => $lineWorks, // If not, a phone with one open shouldn't count on it.
                    'line' => $lineWorks && ($in['line'] ?? null) === false ? lineAddress($config, 'listen', $phone, 3600) : null,
                ];

            case 'phone.send':
                // Rules for a PC are longer than other messages and wait for longer, but only the last ones count.
                $rules = ($in['rules'] ?? null) === true;
                $body = body($in, $rules ? RULES_LENGTH : 8192);
                $waiting = (int)run($db, 'SELECT COUNT(*) FROM fg_messages WHERE phone = ? AND expires > ?', [$phone, $now])->fetchColumn();
                if ($waiting >= MAX_WAITING) throw new Refusal('too many', 429);
                if ($rules) run($db, "DELETE FROM fg_messages WHERE phone = ? AND kind = 'rules'", [$phone]);
                run($db, 'INSERT INTO fg_messages (pc, phone, kind, body, expires) VALUES (?, ?, ?, ?, ?)', [$pc, $phone, $rules ? 'rules' : 'command', $body, $now + ($rules ? RULES_SECONDS : MESSAGE_SECONDS)]);
                run($db, 'UPDATE fg_phones SET seen = ? WHERE id = ?', [$now, $phone]);
                $tell = $pc;
                return [];

            case 'phone.leave':
                removePhone($db, $pc, $phone);
                $tell = $pc;
                return [];
        }
        throw new Refusal('bad op');
    }

    signIn($db, 'fg_pcs', $pc, $token, 'unknown');
    switch ($op) {
        case 'pc.offer':
            limit($db, "offer:$pc", 40);
            run($db, 'INSERT INTO fg_offers (id, pc, expires) VALUES (?, ?, ?)', [id($in, 'pair'), $pc, $now + OFFER_SECONDS]);
            return [];

        case 'pc.poll':
            run($db, 'UPDATE fg_pcs SET seen = ? WHERE id = ?', [$now, $pc]);
            // On a laptop with its lid shut, services can carry on for a while. That doesn't take its goodbye back.
            if (($in['asleep'] ?? null) !== true) quietAlerts($db, 'UPDATE fg_alarms SET off = 0 WHERE pc = ? AND off > 0', [$pc]);
            foreach (array_slice(is_array($in['ack'] ?? null) ? $in['ack'] : [], 0, 100) as $done) {
                if (is_int($done)) run($db, 'DELETE FROM fg_messages WHERE id = ? AND pc = ?', [$done, $pc]);
            }
            $messages = [];
            foreach (run($db, 'SELECT id, phone, kind, body FROM fg_messages WHERE pc = ? AND expires > ? ORDER BY id LIMIT 50', [$pc, $now]) as $m) {
                $messages[] = ['id' => (int)$m['id'], 'phone' => $m['phone'], 'kind' => $m['kind'], 'body' => $m['body']];
            }
            $phones = [];
            $watching = [];
            foreach (run($db, 'SELECT id, seen FROM fg_phones WHERE pc = ?', [$pc]) as $p) {
                $phones[] = $p['id'];
                if ((int)$p['seen'] > $now - WATCHING_SECONDS) $watching[] = $p['id'];
            }
            $pairing = (bool)run($db, 'SELECT 1 FROM fg_offers WHERE pc = ? AND expires > ? LIMIT 1', [$pc, $now])->fetchColumn();
            if (random_int(1, 200) === 1) tidy($db, $now);
            $lineWorks = lineWorks($db, $config);
            $hasLine = $lineWorks && ($in['line'] ?? null) === true;
            return [
                'time' => (int)(microtime(true) * 1000),
                'next' => $hasLine ? ($pairing || $watching ? LINE_BUSY_SECONDS : LINE_IDLE_SECONDS) : ($pairing ? 2 : ($watching ? 3 : IDLE_SECONDS)),
                'messages' => $messages, 'watching' => $watching, 'phones' => $phones,
                'line' => $lineWorks && !$hasLine ? lineAddress($config, 'listen', $pc, 3600) : null,
            ];

        case 'pc.put':
            $phone = id($in, 'phone');
            $slot = is_string($in['slot'] ?? null) && isset(SLOTS[$in['slot']]) ? $in['slot'] : throw new Refusal('bad slot');
            $body = body($in, SLOTS[$slot]);
            $seen = run($db, 'SELECT seen FROM fg_phones WHERE id = ? AND pc = ?', [$phone, $pc])->fetchColumn();
            if ($seen === false) throw new Refusal('gone', 410);
            limit($db, "put:$pc", 6000);
            run($db, 'INSERT INTO fg_slots (phone, slot, version, body) VALUES (?, ?, 1, ?) ON DUPLICATE KEY UPDATE version = version + 1, body = VALUES(body)', [$phone, $slot, $body]);
            if ((int)$seen > $now - WATCHING_SECONDS) $tell = $phone;
            return [];

        case 'pc.remove':
            removePhone($db, $pc, id($in, 'phone'));
            return [];

        case 'pc.bye': // It is going to sleep, shutting down or being removed.
            quietAlerts($db, 'UPDATE fg_alarms SET off = 1 WHERE pc = ?', [$pc]);
            return [];

        case 'pc.alarm': // The alert to send a phone if this PC goes quiet without saying so. No endpoint takes it away.
            $phone = id($in, 'phone');
            limit($db, "alarm:$pc", 120);
            if (($in['endpoint'] ?? null) === null) { run($db, 'DELETE FROM fg_alarms WHERE phone = ? AND pc = ?', [$phone, $pc]); return []; }
            $endpoint = text($in, 'endpoint', '/^https?:\/\/[\x21-\x7e]{1,1000}$/D');
            $body = body($in, 5400);
            if (!run($db, 'SELECT 1 FROM fg_phones WHERE id = ? AND pc = ?', [$phone, $pc])->fetchColumn()) throw new Refusal('gone', 410);
            run($db, 'INSERT INTO fg_alarms (phone, pc, endpoint, body, off, sent) VALUES (?, ?, ?, ?, 0, 0) ON DUPLICATE KEY UPDATE endpoint = VALUES(endpoint), body = VALUES(body)', [$phone, $pc, $endpoint, $body]);
            return [];

        case 'pc.away': // The same for a PC that said goodbye and then isn't heard from for two days.
            $phone = id($in, 'phone');
            limit($db, "alarm:$pc", 120);
            if (($in['endpoint'] ?? null) === null) { quietAlerts($db, 'DELETE FROM fg_away WHERE phone = ? AND pc = ?', [$phone, $pc]); return []; }
            $endpoint = text($in, 'endpoint', '/^https?:\/\/[\x21-\x7e]{1,1000}$/D');
            $body = body($in, 5400);
            if (!run($db, 'SELECT 1 FROM fg_phones WHERE id = ? AND pc = ?', [$phone, $pc])->fetchColumn()) throw new Refusal('gone', 410);
            run($db, 'INSERT INTO fg_away (phone, pc, endpoint, body, sent, tried) VALUES (?, ?, ?, ?, 0, 0) ON DUPLICATE KEY UPDATE endpoint = VALUES(endpoint), body = VALUES(body)', [$phone, $pc, $endpoint, $body]);
            return [];

        case 'pc.push':
            limit($db, "push:$pc", 120);
            $endpoint = text($in, 'endpoint', '/^https?:\/\/[\x21-\x7e]{1,1000}$/D');
            push($config, $endpoint, (string)base64_decode(strtr(body($in, 5400), '-_', '+/')));
            return [];
    }
    throw new Refusal('bad op');
}

/** For a database from before there were alarms: `relay.php watch` adds the tables. */
function quietAlerts(PDO $db, string $sql, array $args): void {
    try { run($db, $sql, $args); }
    catch (PDOException $e) { if ($e->getCode() !== '42S02') throw $e; }
}

/** Alerts parents whose PC has gone quiet without saying that it was going to. */
function watch(PDO $db, array $config): void {
    $ascii = 'CHARACTER SET ascii COLLATE ascii_bin';
    $db->exec("CREATE TABLE IF NOT EXISTS fg_alarms (phone CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, endpoint TEXT $ascii NOT NULL, body TEXT $ascii NOT NULL, off TINYINT UNSIGNED NOT NULL, sent INT UNSIGNED NOT NULL, KEY (pc)) ENGINE=InnoDB");
    $db->exec("CREATE TABLE IF NOT EXISTS fg_away (phone CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, endpoint TEXT $ascii NOT NULL, body TEXT $ascii NOT NULL, sent INT UNSIGNED NOT NULL, tried INT UNSIGNED NOT NULL, KEY (pc)) ENGINE=InnoDB");
    $now = time();

    // If this server was off, every PC looks quiet. So it has to have been running all along itself.
    [$last, $since] = [hash('sha256', 'focusguard:watch-last'), hash('sha256', 'focusguard:watch-since')];
    $note = fn(string $id) => (int)run($db, 'SELECT uses FROM fg_limits WHERE id = ?', [$id])->fetchColumn();
    $start = $note($last) >= $now - 2 * QUIET_SECONDS / 3 ? $note($since) : 0;
    foreach ([[$last, $now], [$since, $start = $start ?: $now]] as [$id, $at]) {
        run($db, 'INSERT INTO fg_limits (id, hour, uses) VALUES (?, ?, ?) ON DUPLICATE KEY UPDATE hour = VALUES(hour), uses = VALUES(uses)', [$id, intdiv($now, 3600) + 1, $at]);
    }
    if ($start > $now - QUIET_SECONDS) return;

    // Once for each time it goes quiet: it must have been heard from since the last one, unless that one was refused (off = 2).
    $quiet = run($db, 'SELECT a.phone, a.endpoint, a.body, a.sent FROM fg_alarms a JOIN fg_pcs c ON c.id = a.pc
        WHERE (a.off = 2 OR a.off = 0 AND c.seen > a.sent) AND c.seen < ? AND c.seen > ? AND a.sent < ? ORDER BY RAND() LIMIT 500', [$now - QUIET_SECONDS, $now - 86400, $now - QUIET_AGAIN_SECONDS])->fetchAll();
    foreach ($quiet as $a) {
        if (time() > $now + 240) return; // The next run takes the rest.
        if (run($db, 'UPDATE fg_alarms SET sent = ?, off = 0 WHERE phone = ? AND sent = ? AND off <> 1', [$now, $a['phone'], $a['sent']])->rowCount() !== 1) continue;
        try { push($config, $a['endpoint'], (string)base64_decode(strtr($a['body'], '-_', '+/')), QUIET_KEEP_SECONDS); }
        catch (Refusal $e) {
            if (in_array($e->reason, ['gone', 'bad endpoint'], true)) run($db, 'DELETE FROM fg_alarms WHERE phone = ? AND endpoint = ?', [$a['phone'], $a['endpoint']]);
            else run($db, 'UPDATE fg_alarms SET off = 2 WHERE phone = ? AND sent = ? AND off = 0', [$a['phone'], $now]); // Try again in an hour.
        }
    }

    // PCs that said goodbye. This server having been off for a while makes no difference over two days.
    $away = run($db, 'SELECT w.phone, w.endpoint, w.body FROM fg_away w JOIN fg_alarms a ON a.phone = w.phone JOIN fg_pcs c ON c.id = w.pc
        WHERE a.off = 1 AND c.seen < ? AND c.seen > ? AND c.seen > w.sent AND w.tried < ? ORDER BY RAND() LIMIT 200', [$now - AWAY_SECONDS, $now - 5 * AWAY_SECONDS, $now - QUIET_AGAIN_SECONDS])->fetchAll();
    foreach ($away as $a) {
        if (time() > $now + 240) return;
        // Noted first, so two runs at once can't both send it.
        if (run($db, 'UPDATE fg_away SET sent = ?, tried = ? WHERE phone = ? AND tried < ?', [$now, $now, $a['phone'], $now - QUIET_AGAIN_SECONDS])->rowCount() !== 1) continue;
        try { push($config, $a['endpoint'], (string)base64_decode(strtr($a['body'], '-_', '+/')), QUIET_KEEP_SECONDS); }
        catch (Refusal $e) {
            if (in_array($e->reason, ['gone', 'bad endpoint'], true)) run($db, 'DELETE FROM fg_away WHERE phone = ? AND endpoint = ?', [$a['phone'], $a['endpoint']]);
            else run($db, 'UPDATE fg_away SET sent = 0 WHERE phone = ?', [$a['phone']]); // Try again in an hour.
        }
    }
}

function removePhone(PDO $db, string $pc, string $phone): void {
    if (run($db, 'DELETE FROM fg_phones WHERE id = ? AND pc = ?', [$phone, $pc])->rowCount() === 0) return;
    run($db, 'DELETE FROM fg_slots WHERE phone = ?', [$phone]);
    run($db, 'DELETE FROM fg_messages WHERE phone = ?', [$phone]);
    quietAlerts($db, 'DELETE FROM fg_alarms WHERE phone = ?', [$phone]);
    quietAlerts($db, 'DELETE FROM fg_away WHERE phone = ?', [$phone]);
}

function tidy(PDO $db, int $now): void {
    run($db, 'DELETE FROM fg_messages WHERE expires <= ?', [$now]);
    run($db, 'DELETE FROM fg_offers WHERE expires <= ?', [$now]);
    run($db, 'DELETE FROM fg_limits WHERE hour < ?', [intdiv($now, 3600)]);
    foreach (run($db, 'SELECT p.id, p.pc FROM fg_phones p LEFT JOIN fg_pcs c ON c.id = p.pc WHERE p.seen < ? OR c.id IS NULL OR c.seen < ? LIMIT 100',
        [$now - UNUSED_SECONDS, $now - UNUSED_SECONDS])->fetchAll() as $old) removePhone($db, $old['pc'], $old['id']);
    // A PC that has no phones doesn't connect, and registers again when it next needs to.
    run($db, 'DELETE FROM fg_pcs WHERE seen < ? AND NOT EXISTS (SELECT 1 FROM fg_phones WHERE fg_phones.pc = fg_pcs.id)', [$now - 86400]);
}

if (PHP_SAPI === 'cli') {
    if (($argv[1] ?? '') !== 'watch') { fwrite(STDERR, "Usage: php relay.php watch\n"); exit(2); }
    $config = require settings();
    watch(connect($config), $config);
    exit;
}
if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'POST') { answer(['ok' => false, 'error' => 'POST only'], 405); exit; }
try {
    if ((int)($_SERVER['CONTENT_LENGTH'] ?? 0) > 300000) throw new Refusal('too large', 413);
    $in = json_decode((string)file_get_contents('php://input', false, null, 0, 300001), true, 8);
    if (!is_array($in)) throw new Refusal('bad request');
    $config = require settings();
    $db = connect($config);
    $tell = null;
    answer(['ok' => true] + handle($db, $config, $in, $tell));
    if ($tell !== null) {
        try { nudge($db, $config, $tell); }
        catch (Throwable $e) { error_log('FocusGuard relay: ' . $e->getMessage()); } // The answer has already gone.
    }
} catch (Refusal $e) {
    answer(['ok' => false, 'error' => $e->reason], $e->status);
} catch (Throwable $e) {
    error_log('FocusGuard relay: ' . $e->getMessage());
    answer(['ok' => false, 'error' => 'server'], 500);
}
