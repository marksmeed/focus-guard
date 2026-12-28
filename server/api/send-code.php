<?php
// FocusCollie: email a PIN-reset code to a parent.
//
// The PC makes the code and keeps only its hash; this script just sends the email and stores nothing about the parent.
// To stop it being used to spam people, it only sends fixed messages (only the 6-digit code changes) and limits how often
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
$about = (string)($_POST['about'] ?? ''); // One of the other fixed messages below, with no code in it.
if (!in_array($about, ['', 'wait', 'phone', 'email', 'account', 'account-code', 'account-set'], true)) reply(400, 'Bad request');
if (in_array($about, ['', 'account-code'], true) && !preg_match('/^[0-9]{6}$/', $code)) reply(400, 'Bad code');

// Rate limits: 3 an hour per email address, 10 an hour per connection. The alerts are counted apart from codes, so
// pressing Forgot PIN again and again can't use up their share.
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
$kind = in_array($about, ['phone', 'email', 'account', 'account-set'], true) ? "$about-" : '';
if (!allowed($dir, "{$kind}ip:" . ($_SERVER['REMOTE_ADDR'] ?? ''), 10)) reply(429, 'Too many requests');
if (!allowed($dir, "{$kind}email:" . strtolower($email), 3)) reply(429, 'Too many requests');

[$subject, $body] = match ($about) {
    // On a PC that has had a phone connected, a code isn't enough by itself until a day after this.
    'wait' => ['Someone pressed Forgot PIN on the PC',
        "Someone pressed \"Forgot PIN?\" in FocusCollie on the PC and said they can't use a connected phone.\r\n\r\n"
        . "If it was you: in 24 hours, press \"Forgot PIN?\" again and a code will be emailed to you. There is a quicker way. Open FocusCollie on your phone, go to Settings and press Change PC PIN.\r\n\r\n"
        . "If it wasn't you: open FocusCollie on your phone and stop it, or open the Parent panel on the PC, go to Settings and press Cancel it. Your PIN hasn't changed.\r\n"],
    // For a parent who has a Windows account of their own on the PC (ParentAccounts in FocusGuard.Core).
    'account' => ['Someone asked for a new Windows password on the PC',
        "Someone at the PC asked FocusCollie for a new password for your own Windows account. They typed your parent PIN and memorable word.\r\n\r\n"
        . "If it was you: in 24 hours, open the same page again and a code will be emailed to you. If you have connected a phone, there is a quicker way. Open FocusCollie on it, go to Settings and choose a new password there.\r\n\r\n"
        . "If it wasn't you: open FocusCollie on your phone and stop it, or open the Parent panel on the PC, go to Settings and stop it there. Then change your PIN and memorable word. Your Windows password hasn't changed.\r\n"],
    'account-code' => ['Your FocusCollie code for a new Windows password',
        "Your FocusCollie code is: $code\r\n\r\n"
        . "Type it on the PC to choose a new password for your own Windows account. It works for 15 minutes.\r\n\r\n"
        . "If you didn't ask for this, someone else knows your parent PIN and memorable word. Don't give anyone this code. Open the Parent panel on the PC and change them both.\r\n"],
    'account-set' => ['A password was set for your Windows account on the PC',
        "Someone with your parent PIN or your phone used FocusCollie to set the password of the parent's Windows account on the PC.\r\n\r\n"
        . "If it wasn't you, check the Phones page in the Parent panel, remove any phone you don't recognise, change your parent PIN, and choose another password for that account on your phone.\r\n"],
    'email' => ['Your email was removed from FocusCollie',
        "Someone with the parent PIN changed or removed the parent email in FocusCollie on the PC. Codes for a forgotten PIN won't come to this address any more.\r\n\r\n"
        . "If it wasn't you, change the parent PIN, then put your email back in Settings in the Parent panel. Check the Phones page and the memorable word there too.\r\n"],
    'phone' => ['Your phone was disconnected from FocusCollie',
        "The last phone connected to FocusCollie on the PC was disconnected, using the phone app.\r\n\r\n"
        . "Until you connect a phone again, FocusCollie can't send you alerts. To connect one, open the Parent panel on the PC, go to Phones and scan the code.\r\n\r\n"
        . "If it wasn't you, someone else may know your phone's passcode.\r\n"],
    default => ['Your FocusCollie PIN reset code',
        "Your FocusCollie code is: $code\r\n\r\n"
        . "Type it on the PC to choose a new parent PIN. It works for 15 minutes.\r\n\r\n"
        . "If you have connected a phone, FocusCollie also asks you to allow the new PIN on it.\r\n\r\n"
        . "If you didn't ask for this, someone pressed \"Forgot PIN?\" on the PC. Your PIN hasn't changed. Don't give anyone this code, and check who else can open your email.\r\n"],
};
$headers = "From: FocusCollie <noreply@focusguard.uk>\r\n"
    . "Content-Type: text/plain; charset=UTF-8\r\n";

if (!mail($email, $subject, $body, $headers, '-fnoreply@focusguard.uk')) reply(502, 'Could not send the email');
reply(200, 'Sent');
