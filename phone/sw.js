// Shows alerts, and opens the app from saved files, so it never waits for a connection.
// A new version is saved as a whole and used from the next opening on, so old and new files are never mixed. Phones only
// notice one when this file changes: give CACHE a new number with every change in this folder, and upload this file last.

const CACHE = 'focusguard-21';
const FILES = ['./', 'opening.js', 'app.js', 'link.js', 'lock.js', 'style.css', 'manifest.js', 'manifest.webmanifest', 'vendor/inter.woff2', 'vendor/jsQR.js', 'vendor/qrcode.mjs', 'icons/icon-192.png', 'icons/shield.svg'];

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

self.addEventListener('push', e => {
  let alert = {};
  try { alert = e.data.json(); } catch { /* show the general message */ }
  e.waitUntil(Promise.all([
    self.registration.showNotification(alert.title ?? 'FocusGuard', {
      body: alert.body ?? 'Open the app to see what’s new.', tag: alert.tag, renotify: !!alert.tag,
      icon: 'icons/icon-192.png', badge: 'icons/badge-96.png', data: { pc: alert.pc, open: alert.open },
    }),
    self.navigator.setAppBadge?.(alert.waiting || 1).catch(() => {}),
  ]));
});

self.addEventListener('notificationclick', e => {
  e.notification.close();
  const go = `#${e.notification.data?.open ?? 'requests'}${e.notification.data?.pc ? '/' + e.notification.data.pc : ''}`;
  e.waitUntil((async () => {
    const [open] = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    if (!open) return self.clients.openWindow('./' + go);
    open.postMessage({ go });
    return open.focus();
  })());
});
