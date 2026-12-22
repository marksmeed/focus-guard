// Shows alerts, and lets the app open without a connection. The newest files are always tried first.

const CACHE = 'focusguard-11';
const FILES = ['./', 'app.js', 'link.js', 'lock.js', 'style.css', 'manifest.js', 'manifest.webmanifest', 'vendor/inter.woff2', 'vendor/jsQR.js', 'vendor/qrcode.mjs', 'icons/icon-192.png', 'icons/shield.svg'];

self.addEventListener('install', e => {
  self.skipWaiting();
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(FILES)));
});
self.addEventListener('activate', e => e.waitUntil((async () => {
  for (const name of await caches.keys()) if (name.startsWith('focusguard-11') && name !== CACHE) await caches.delete(name);
  await self.clients.claim();
})()));

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin || !url.pathname.startsWith(new URL('./', location).pathname)) return;
  e.respondWith((async () => {
    const cache = await caches.open(CACHE);
    const key = e.request.mode === 'navigate' ? './' : e.request;
    try {
      const reply = await fetch(e.request, { signal: AbortSignal.timeout(5000) });
      if (reply.ok) await cache.put(key, reply.clone());
      return reply;
    } catch (error) {
      const saved = await cache.match(key);
      if (saved) return saved;
      throw error;
    }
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
