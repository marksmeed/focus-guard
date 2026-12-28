<?php
// FocusGuard: a report of closed programs, sent by a parent from the Activity page of the Windows app.
// The PC sends plain text that the parent has just read (see AppReport.cs), plus a note and an email address if they
// added them. Saved outside public_html and emailed to hello@focusguard.uk, the same as the website's contact form.

header('Content-Type: application/json');
header('Cache-Control: no-store');

function reply(int $status, string $error = ''): void {
    http_response_code($status);
    echo json_encode($status === 200 ? ['ok' => true] : ['ok' => false, 'error' => $error]);
    exit;
}

if ($_SERVER['REQUEST_METHOD'] !== 'POST') reply(405, 'POST only');

$field = fn(string $name): string => is_string($_POST[$name] ?? null) ? $_POST[$name] : '';
$clean = fn(string $s, int $max): string => mb_substr(trim(preg_replace('/[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]/u', '', $s) ?? ''), 0, $max);
if (strlen($field('report')) > 200000) reply(413, 'Too long');
$report = $clean($field('report'), 100000);
$note = $clean($field('note'), 1000);
$email = trim($field('email'));
if (!preg_match('/^Focus(Guard|Collie) \d+(\.\d+)+, /', $report)) reply(400, 'Not a report');
if ($email !== '' && (!filter_var($email, FILTER_VALIDATE_EMAIL) || strlen($email) > 200)) reply(400, 'Bad email address');

$home = dirname(__DIR__, 2);
$now = time();
$rate = $home . '/fg-rate';
if (!is_dir($rate)) @mkdir($rate, 0700, true);
// At most 5 an hour from one connection, and 100 an hour from everyone, so the mailbox can't be flooded.
function allowed(string $file, int $max, int $now): bool {
    $times = [];
    if (is_file($file)) foreach (explode("\n", (string)@file_get_contents($file)) as $t) if ($t !== '' && (int)$t > $now - 3600) $times[] = (int)$t;
    if (count($times) >= $max) return false;
    $times[] = $now;
    @file_put_contents($file, implode("\n", $times), LOCK_EX);
    return true;
}
if (!allowed($rate . '/' . hash('sha256', 'focusguard:report:' . ($_SERVER['REMOTE_ADDR'] ?? '')), 5, $now)) reply(429, 'Too many reports');
if (!allowed($rate . '/' . hash('sha256', 'focusguard:report-all'), 100, $now)) reply(429, 'Too many reports');

$store = $home . '/fg-reports';
if (!is_dir($store)) @mkdir($store, 0700, true);
$record = ['at' => gmdate('c'), 'email' => $email, 'note' => $note, 'report' => $report];
if (@file_put_contents($store . '/reports.jsonl', json_encode($record, JSON_UNESCAPED_UNICODE) . "\n", FILE_APPEND | LOCK_EX) === false)
    reply(500, 'Could not save the report');

$body = ($email === '' ? "No reply address was given.\r\n" : "Reply to: $email\r\n") . "\r\n"
    . ($note === '' ? '' : "What the parent wrote:\r\n$note\r\n\r\n") . preg_replace('/\r?\n/', "\r\n", $report) . "\r\n";
// The address was checked above, so it can't carry extra header lines.
$headers = "From: FocusCollie app <noreply@focusguard.uk>\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n"
    . ($email === '' ? '' : "Reply-To: $email\r\n");
@mail('hello@focusguard.uk', 'FocusCollie report of closed programs', chunk_split(base64_encode($body)), $headers, '-fnoreply@focusguard.uk');
reply(200);
