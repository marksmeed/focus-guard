<?php
// FocusGuard: what the look-ups found out about programs, for PCs that are waiting for an answer. It is the signed file
// that lookup.php made. A PC that asks also starts a look-up if one is due, for names that came just after the last one.
// Nothing about who asks is read or saved.

require __DIR__ . '/lookups.php';

header('Content-Type: application/json');
header('Cache-Control: no-cache');
$file = programsFolder() . '/answers-signed.json';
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
finishReply();
startLookupIfDue();
