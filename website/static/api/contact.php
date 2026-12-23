<?php
// FocusGuard: messages from the website's Contact page.
// Saves each message outside public_html and emails it to hello@focusguard.uk, with Reply-To set to the sender,
// so the address itself never has to appear on the website.
// No account, no reCAPTCHA: a hidden honeypot field and a per-connection limit (kept as hashed, short-lived files).

header('Content-Type: application/json');
header('Cache-Control: no-store');

function reply(int $status, string $error = ''): void {
    http_response_code($status);
    echo json_encode($status === 200 ? ['ok' => true] : ['ok' => false, 'error' => $error]);
    exit;
}

if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, 'POST only');

// Bots fill in every field; people never see this one.
if (trim((string)($_POST['website'] ?? '')) !== '') reply(200);

$clean = fn(string $s, int $max) => mb_substr(trim(preg_replace('/[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]/u', '', $s) ?? ''), 0, $max);
$name = $clean((string)($_POST['name'] ?? ''), 100);
$topics = ['help' => 'Help with FocusCollie', 'idea' => 'An idea', 'other' => 'Something else'];
$topic = $topics[(string)($_POST['topic'] ?? '')] ?? 'Something else';
$message = $clean((string)($_POST['message'] ?? ''), 5000);
$version = $clean((string)($_POST['v'] ?? ''), 40);
$email = trim((string)($_POST['email'] ?? ''));
if ($email === '' || !filter_var($email, FILTER_VALIDATE_EMAIL) || strlen($email) > 200) reply(400, 'Please add your email address so that I can reply.');
if ($message === '') reply(400, 'Please write a message first.');

$home = dirname(__DIR__, 2);
$rate = $home . '/fg-rate';
if (!is_dir($rate)) @mkdir($rate, 0700, true);
$file = $rate . '/' . hash('sha256', 'focusguard:contact:' . ($_SERVER['REMOTE_ADDR'] ?? ''));
$now = time();
$times = [];
if (is_file($file)) foreach (explode("\n", (string)@file_get_contents($file)) as $t) if ($t !== '' && (int)$t > $now - 3600) $times[] = (int)$t;
if (count($times) >= 5) reply(429, 'Sorry, that is a lot of messages in one hour. Please try again later.');
$times[] = $now;
@file_put_contents($file, implode("\n", $times), LOCK_EX);

$store = $home . '/fg-contact';
if (!is_dir($store)) @mkdir($store, 0700, true);
$record = ['at' => gmdate('c'), 'name' => $name, 'email' => $email, 'topic' => $topic, 'message' => $message, 'version' => $version];
if (@file_put_contents($store . '/messages.jsonl', json_encode($record, JSON_UNESCAPED_UNICODE) . "\n", FILE_APPEND | LOCK_EX) === false)
    reply(500, 'Sorry, your message didn’t save. Please try again.');

$subject = "FocusCollie contact: $topic" . ($name === '' ? '' : ' from ' . preg_replace('/[\r\n]+/', ' ', $name));
$body = "From: " . ($name === '' ? '(no name)' : $name) . " <$email>\r\nAbout: $topic\r\n" . ($version === '' ? '' : "FocusCollie version: $version\r\n") . "\r\n$message\r\n";
// The address was checked above, so it can't carry extra header lines.
$headers = "From: FocusCollie website <noreply@focusguard.uk>\r\nContent-Type: text/plain; charset=UTF-8\r\nReply-To: $email\r\n";
@mail('hello@focusguard.uk', '=?UTF-8?B?' . base64_encode($subject) . '?=', $body, $headers, '-fnoreply@focusguard.uk');
reply(200);
