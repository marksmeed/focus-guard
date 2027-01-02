// Shows alerts, and opens the app from saved files, so it never waits for a connection.
// A new version is saved as a whole and used from the next opening on, so old and new files are never mixed. Phones only
// notice one when this file changes: give CACHE a new number with every change in this folder, and upload this file last.

const CACHE = 'focusguard-47';
const FILES = ['./', 'opening.js', 'app.js', 'link.js', 'lock.js', 'rules.js', 'times.js', 'words.js', 'words/de.js', 'words/es.js', 'words/fr.js', 'words/it.js', 'words/pl.js', 'words/tr.js', 'style.css', 'manifest.js', 'manifest.webmanifest', 'vendor/inter.woff2', 'vendor/jsQR.js', 'vendor/qrcode.mjs', 'icons/icon-192.png', 'icons/shield.svg'];

self.addEventListener('install', e => e.waitUntil(caches.open(CACHE).then(c => c.addAll(FILES.map(f => new Request(f, { cache: 'reload' }))))));
// Taking over while a page is still loading would give it some old files and some new ones, so the page says when (opening.js).
self.addEventListener('message', e => { if (e.data === 'take over') self.skipWaiting(); });
self.addEventListener('activate', e => e.waitUntil((async () => {
  for (const name of await caches.keys()) if (name.startsWith('focusguard-') && name !== CACHE) await caches.delete(name);
  await self.clients.claim();
})()));

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin || !url.pathname.startsWith(new URL('./', location).pathname)) return;
  e.respondWith((async () => {
    const cache = await caches.open(CACHE);
    // ignoreVary: or a website that sends "Vary: User-Agent" would keep the saved files from being used.
    return await cache.match(e.request.mode === 'navigate' ? './' : e.request, { ignoreVary: true }) ?? fetch(e.request);
  })());
});

// Alerts are kept for as long as Activity goes back, so that the app can show the one that was tapped (loadAlerts in link.js).
// The name mustn't start with "focusguard-", or a new version would delete them.
const ALERTS = 'alerts';
const KEEP_FOR = 7 * 86_400_000, KEEP_MOST = 50;
async function keep(alert) {
  const cache = await caches.open(ALERTS);
  await cache.put(`./alerts/${alert.at}-${Math.random()}`, new Response(JSON.stringify(alert)));
  const saved = (await cache.keys()).map(r => [Number(r.url.match(/alerts\/(\d+)/)?.[1]), r]).sort((a, b) => b[0] - a[0]);
  for (const [i, [at, request]] of saved.entries()) if (i >= KEEP_MOST || alert.at - at > KEEP_FOR) await cache.delete(request);
}

/** News, "Not heard from" and "No word from", open on the alert itself. Older PCs don't say so. */
const opens = alert => /-(news(-[\w-]+)?|quiet|away)$/.test(alert.tag ?? '') ? 'alert' : alert.open;

self.addEventListener('push', e => {
  let alert = {};
  try { alert = e.data.json(); } catch { /* show the general message */ }
  const at = Date.now();
  e.waitUntil(Promise.all([
    keep({ title: alert.title, body: alert.body, pc: alert.pc, tag: alert.tag, english: alert.english, at }).catch(() => {}),
    self.registration.showNotification(alert.title ?? 'FocusCollie', {
      body: alert.body ?? 'Open the app to see what’s new.', tag: alert.tag, renotify: !!alert.tag,
      icon: 'icons/icon-192.png', badge: 'icons/badge-96.png', data: { pc: alert.pc, open: opens(alert), at },
    }),
    self.navigator.setAppBadge?.(alert.waiting || 1).catch(() => {}),
  ]));
});

self.addEventListener('notificationclick', e => {
  e.notification.close();
  const { open: page = 'requests', pc, at } = e.notification.data ?? {};
  const go = `#${page}${pc ? `/${pc}${page === 'alert' ? `/${at}` : ''}` : ''}`;
  e.waitUntil((async () => {
    const [open] = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    if (!open) return self.clients.openWindow('./' + go);
    open.postMessage({ go });
    return open.focus();
  })());
});
