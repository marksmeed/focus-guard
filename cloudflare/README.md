# "Check now" for PCs

`worker.js` holds an open connection from each PC, so a phone's command arrives in about a second. Without it everything
still works, and PCs ask `relay.php` every 30 seconds instead. [How it fits in](../docs/phone-link.md#how-often-the-pc-connects)

To put it on a Cloudflare account (the free plan is enough):

1. `npx wrangler login`, then `npx wrangler deploy`, in this folder. It prints the address, `https://focusguard-nudge.<account>.workers.dev`.
2. Make a long random secret and give it to the Worker: `npx wrangler secret put NUDGE_SECRET`.
3. Add both to `fg-relay/config.php` on the web server: `'nudge_url' => 'https://…workers.dev', 'nudge_secret' => '…'`.
4. Put the same address (with `wss://`) under `connect-src` in `phone/index.html` and `phone/.htaccess`, or phones can't use it.

To stop using it, take those two lines out again. PCs then go back to asking every 30 seconds.
