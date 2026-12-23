<?php
// FocusGuard: feature ideas from the website's Ideas page.
// Saves each idea outside public_html and emails a copy to hello@focusguard.uk so it can be read and triaged.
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
$idea = $clean((string)($_POST['idea'] ?? ''), 200);
$why = $clean((string)($_POST['why'] ?? ''), 2000);
$email = trim((string)($_POST['email'] ?? ''));
if ($idea === '') reply(400, 'Please write your idea.');
if ($email !== '' && (!filter_var($email, FILTER_VALIDATE_EMAIL) || strlen($email) > 200)) reply(400, 'That email address doesn’t look right.');

$home = dirname(__DIR__, 2);
$rate = $home . '/fg-rate';
if (!is_dir($rate)) @mkdir($rate, 0700, true);
$file = $rate . '/' . hash('sha256', 'focusguard:idea:' . ($_SERVER['REMOTE_ADDR'] ?? ''));
$now = time();
$times = [];
if (is_file($file)) foreach (explode("\n", (string)@file_get_contents($file)) as $t) if ($t !== '' && (int)$t > $now - 3600) $times[] = (int)$t;
if (count($times) >= 5) reply(429, 'Thanks! That’s a lot of ideas for one hour. Please try again later.');
$times[] = $now;
@file_put_contents($file, implode("\n", $times), LOCK_EX);

$store = $home . '/fg-ideas';
if (!is_dir($store)) @mkdir($store, 0700, true);
$record = ['at' => gmdate('c'), 'idea' => $idea, 'why' => $why, 'email' => $email];
if (@file_put_contents($store . '/ideas.jsonl', json_encode($record, JSON_UNESCAPED_UNICODE) . "\n", FILE_APPEND | LOCK_EX) === false)
    reply(500, 'That didn’t save. Please try again.');

$subject = 'FocusCollie idea: ' . mb_substr(preg_replace('/[\r\n]+/', ' ', $idea), 0, 80);
$body = "Idea: $idea\r\n\r\nWhy: " . ($why === '' ? '(not given)' : $why) . "\r\n\r\nReply to: " . ($email === '' ? '(no email given)' : $email) . "\r\n";
$headers = "From: FocusCollie website <noreply@focusguard.uk>\r\nContent-Type: text/plain; charset=UTF-8\r\n";
if ($email !== '') $headers .= "Reply-To: $email\r\n";
@mail('hello@focusguard.uk', '=?UTF-8?B?' . base64_encode($subject) . '?=', $body, $headers, '-fnoreply@focusguard.uk');
reply(200);
