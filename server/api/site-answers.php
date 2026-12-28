<?php
// FocusGuard: what kind of website each code stands for, for PCs that are waiting for an answer (see site-lookups.php). A PC that
// asks also starts a look-up if one is due. Nothing about who asks is read or saved.

require __DIR__ . '/site-lookups.php';

sendSigned('sites-signed.json');
finishReply();
startSiteLookupIfDue();
