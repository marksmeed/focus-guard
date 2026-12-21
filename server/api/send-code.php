<?php
// FocusGuard: email a PIN-reset code to a parent.
//
// The PC makes the code and keeps only its hash; this script just sends the email and stores nothing about the parent.
// To stop it being used to spam people, it sends a fixed message (only the 6-digit code changes) and limits how often
// any one address or connection can use it. The limits are kept as hashed, short-lived files outside public_html.

header('Content-Type: application/json');
header('Cache-Control: no-store');

function reply(int $status, string $message): void {
    http_response_code($status);
    echo json_encode(['ok' => $status === 200, 'message' => $message]);
    exit;
}

if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, 'POST only');

$email = trim((string)($_POST['email'] ?? ''));
$code = trim((string)($_POST['code'] ?? ''));
if (!filter_var($email, FILTER_VALIDATE_EMAIL) || strlen($email) > 254) reply(400, 'Bad email address');
if (!preg_match('/^[0-9]{6}$/', $code)) reply(400, 'Bad code');

// Rate limits: 3 an hour per email address, 10 an hour per connection.
$dir = dirname(__DIR__, 2) . '/fg-rate';
if (!is_dir($dir)) @mkdir($dir, 0700, true);
function allowed(string $dir, string $key, int $max): bool {
    $file = $dir . '/' . hash('sha256', 'focusguard:' . $key);
    $now = time();
    $times = [];
    if (is_file($file)) {
        foreach (explode("\n", (string)@file_get_contents($file)) as $t) {
            if ($t !== '' && (int)$t > $now - 3600) $times[] = (int)$t;
        }
    }
    if (count($times) >= $max) return false;
    $times[] = $now;
    @file_put_contents($file, implode("\n", $times), LOCK_EX);
    return true;
}
// Tidy up limit files older than a day.
foreach (glob($dir . '/*') ?: [] as $old) {
    if (@filemtime($old) < time() - 86400) @unlink($old);
}
if (!allowed($dir, 'ip:' . ($_SERVER['REMOTE_ADDR'] ?? ''), 10)) reply(429, 'Too many requests');
if (!allowed($dir, 'email:' . strtolower($email), 3)) reply(429, 'Too many requests');

$subject = 'Your FocusGuard PIN reset code';
$body = "Your FocusGuard code is: $code\r\n\r\n"
    . "Type it on the PC to choose a new parent PIN. It works for 15 minutes.\r\n\r\n"
    . "If you didn't ask for this, someone pressed \"Forgot PIN?\" on the PC. You can ignore this email: your PIN hasn't changed.\r\n";
$headers = "From: FocusGuard <noreply@focusguard.uk>\r\n"
    . "Content-Type: text/plain; charset=UTF-8\r\n";

if (!mail($email, $subject, $body, $headers, '-fnoreply@focusguard.uk')) reply(502, 'Could not send the email');
reply(200, 'Sent');
