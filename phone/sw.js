// Shows alerts, and lets the app open without a connection. The newest files are tried first.

const CACHE = 'focusguard-19';
const FILES = ['./', 'opening.js', 'app.js', 'link.js', 'lock.js', 'style.css', 'manifest.js', 'manifest.webmanifest', 'vendor/inter.woff2', 'vendor/jsQR.js', 'vendor/qrcode.mjs', 'icons/icon-192.png', 'icons/shield.svg'];

self.addEventListener('install', e => {
  self.skipWaiting();
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(FILES)));
});
self.addEventListener('activate', e => e.waitUntil((async () => {
  for (const name of await caches.keys()) if (name.startsWith('focusguard-') && name !== CACHE) await caches.delete(name);
  await self.clients.claim();
})()));

// While these wait, the screen is white, so a slow connection gets the saved files instead. The rest of that visit then
// uses saved files too, because a new app.js with an old link.js can't start. A new version still arrives: the browser
// checks sw.js by itself, and installing that saves every file.
const PATIENCE = 2000;
const useSaved = new Set(); // The pages that are using saved files.

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin || !url.pathname.startsWith(new URL('./', location).pathname)) return;
  const opening = e.request.mode === 'navigate';
  const page = opening ? e.resultingClientId : e.clientId;
  e.respondWith((async () => {
    const cache = await caches.open(CACHE);
    const key = opening ? './' : e.request;
    const saved = await cache.match(key);
    if (saved && useSaved.has(page)) return saved;
    if (!saved) return fetch(e.request);
    const patience = new AbortController();
    const timer = setTimeout(() => patience.abort(), PATIENCE);
    const reply = await fetch(e.request, { signal: patience.signal }).then(async reply => {
      if (reply.ok) await cache.put(key, reply.clone()); // Waits for all of it, so half a file is never used.
      return reply;
    }).catch(() => null);
    clearTimeout(timer);
    if (reply?.ok) return reply;
    if (page) useSaved.add(page);
    return saved;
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
