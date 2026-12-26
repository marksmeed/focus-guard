<?php
// FocusGuard: what the look-ups found out about programs, for PCs that are waiting for an answer. It is the signed file
// that lookup.php made. A PC that asks also starts a look-up if one is due, for names that came just after the last one.
// Nothing about who asks is read or saved.

require __DIR__ . '/lookups.php';

sendSigned('answers-signed.json');
finishReply();
startLookupIfDue();
