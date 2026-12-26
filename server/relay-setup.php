<?php
// Sets up the relay's database tables and its alert-signing (VAPID) key. Run once from the command line, not the web:
//   php relay-setup.php /home/<user>/fg-relay "mysql:host=localhost;dbname=..." <db user>
// For instant commands, also add the two lines in cloudflare/README.md to the config it writes.
// The database password is read from standard input. Running it again keeps an existing config and adds missing tables.

declare(strict_types=1);
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }

umask(0077);
[, $dir, $dsn, $user] = $argv + [null, null, null, null];
if (!$dir) { fwrite(STDERR, "Usage: php relay-setup.php <config folder> <dsn> <db user>\n"); exit(2); }

$file = rtrim($dir, '/') . '/config.php';
if (!is_file($file)) {
    if (!$dsn || !$user) { fwrite(STDERR, "Give the database address and user the first time.\n"); exit(2); }
    $password = rtrim((string)fgets(STDIN), "\r\n");
    $key = openssl_pkey_new(['private_key_type' => OPENSSL_KEYTYPE_EC, 'curve_name' => 'prime256v1']);
    openssl_pkey_export($key, $private);
    $ec = openssl_pkey_get_details($key)['ec'];
    $public = "\x04" . str_pad($ec['x'], 32, "\0", STR_PAD_LEFT) . str_pad($ec['y'], 32, "\0", STR_PAD_LEFT);
    if (!is_dir($dir)) mkdir($dir, 0700, true);
    file_put_contents($file, "<?php\nreturn " . var_export([
        'dsn' => $dsn, 'user' => $user, 'password' => $password,
        'vapid_subject' => 'mailto:hello@focusguard.uk',
        'vapid_public' => rtrim(strtr(base64_encode($public), '+/', '-_'), '='),
        'vapid_private' => $private,
    ], true) . ";\n");
    chmod($file, 0600);
    echo "Wrote $file\n";
}

$config = require $file;
$db = new PDO($config['dsn'], $config['user'], $config['password'], [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION]);
$ascii = 'CHARACTER SET ascii COLLATE ascii_bin';
foreach ([
    "CREATE TABLE IF NOT EXISTS fg_pcs (id CHAR(22) $ascii PRIMARY KEY, token CHAR(64) $ascii NOT NULL, seen INT UNSIGNED NOT NULL)",
    "CREATE TABLE IF NOT EXISTS fg_phones (id CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, token CHAR(64) $ascii NOT NULL, seen INT UNSIGNED NOT NULL, KEY (pc))",
    "CREATE TABLE IF NOT EXISTS fg_offers (id CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, expires INT UNSIGNED NOT NULL, KEY (pc))",
    "CREATE TABLE IF NOT EXISTS fg_messages (id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, phone CHAR(22) $ascii NOT NULL, kind VARCHAR(10) $ascii NOT NULL, body TEXT $ascii NOT NULL, expires INT UNSIGNED NOT NULL, KEY (pc, id), KEY (phone))",
    "CREATE TABLE IF NOT EXISTS fg_slots (phone CHAR(22) $ascii NOT NULL, slot VARCHAR(10) $ascii NOT NULL, version INT UNSIGNED NOT NULL, body MEDIUMTEXT $ascii NOT NULL, PRIMARY KEY (phone, slot))",
    "CREATE TABLE IF NOT EXISTS fg_alarms (phone CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, endpoint TEXT $ascii NOT NULL, body TEXT $ascii NOT NULL, off TINYINT UNSIGNED NOT NULL, sent INT UNSIGNED NOT NULL, KEY (pc))",
    "CREATE TABLE IF NOT EXISTS fg_away (phone CHAR(22) $ascii PRIMARY KEY, pc CHAR(22) $ascii NOT NULL, endpoint TEXT $ascii NOT NULL, body TEXT $ascii NOT NULL, sent INT UNSIGNED NOT NULL, tried INT UNSIGNED NOT NULL, KEY (pc))",
    "CREATE TABLE IF NOT EXISTS fg_limits (id CHAR(64) $ascii PRIMARY KEY, hour INT UNSIGNED NOT NULL, uses INT UNSIGNED NOT NULL, KEY (hour))",
] as $sql) $db->exec("$sql ENGINE=InnoDB");
echo "Tables ready\n";
