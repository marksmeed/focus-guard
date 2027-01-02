// Sends the phone app alerts and taps them: each has to be there to read in the app.
// node tests/e2e/phone-alerts.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };
// Stands in for the PC: always online, with nothing new to say.
const FAKE = `
export async function poll(pc) { pc.seenAt = Date.now(); return []; }`;
// Lets the page make alerts arrive and be tapped, inside the app's own service worker.
const HANDS = `
self.addEventListener('message', e => {
  if (!e.data?.test) return;
  e.waitUntil(tests[e.data.test](e.data.with).then(answer => e.ports[0].postMessage({ answer }), error => e.ports[0].postMessage({ error: String(error) })));
});
// The browser used for tests can't show notifications or a number on the icon (it crashes), so they are only noted.
const shown = [];
self.navigator.setAppBadge = async () => {};
self.registration.showNotification = async (title, options) => { shown.push({ title, ...options, close() { shown.splice(shown.indexOf(this), 1); } }); };
async function happens(event) {
  const waits = [];
  event.waitUntil = p => waits.push(p.catch(() => {})); // Only a real tap may bring the app to the front.
  self.dispatchEvent(event);
  await Promise.all(waits);
}
const tests = {
  arrives: alert => happens(new PushEvent('push', { data: JSON.stringify(alert) })),
  async tap({ title, old, closed }) {
    const { openWindow, matchAll } = Object.getPrototypeOf(self.clients);
    let opened = null;
    self.clients.openWindow = async to => { opened = to; };
    if (closed) self.clients.matchAll = async () => [];
    await happens(Object.assign(new Event('notificationclick'), { notification: old ? { data: old, close() {} } : shown.find(n => n.title === title) }));
    self.clients.openWindow = openWindow;
    self.clients.matchAll = matchAll;
    return opened;
  },
  async fill() {
    for (let i = 0; i < 60; i++) await keep({ title: 'n' + i, pc: 'a', tag: 'a-news', at: Date.now() });
    return (await (await caches.open(ALERTS)).keys()).length;
  },
};`;
const server = createServer(async (req, res) => {
  const file = new URL(req.url, 'http://x').pathname.replace(/^\/app\//, '') || 'index.html';
  if (req.url === '/api/relay.php') { res.end('{"ok":true}'); return; }
  try {
    let body = await readFile(join(folder, file));
    if (file === 'link.js') body = String(body).replace('export async function poll(', 'async function realPoll(') + FAKE;
    if (file === 'sw.js') body += HANDS;
    res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream' }).end(body);
  } catch { res.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, done));
const origin = `http://localhost:${server.address().port}`;
const home = `${origin}/app/`;

const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const context = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
await context.grantPermissions(['notifications'], { origin });
const page = await context.newPage();
page.setDefaultTimeout(8000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error in the phone app', false, e.message));
const picture = name => pictures && page.screenshot({ path: join(pictures, `${name}.png`) });
const text = async () => (await page.locator('main').innerText()).replace(/\s+/g, ' ');

await page.addInitScript(() => { navigator.setAppBadge = async () => {}; navigator.clearAppBadge = async () => { window.badgeCleared = true; }; });
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
await page.evaluate(() => navigator.serviceWorker.ready);
await page.evaluate(async () => {
  const { setPhonePin } = await import('./lock.js');
  await setPhonePin('1234');
  const now = { pc: 'HOME-PC', child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], unlocks: [], requests: [], defaultGroup: 'Blocked', phones: [{ id: 'b', name: 'Mum’s phone', you: true, alerts: true }], groups: [], closedNow: [] };
  const items = [{ at: new Date().toISOString(), kind: 'Blocked', name: 'Roblox', detail: 'Not on the list' }];
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  const make = (id, now) => ({ id, phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: { now, activity: { items }, apps: { rules: [], apps: [] } } });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put(make('a', now)); t.objectStore('pcs').put(make('z', { ...now, pc: 'OTHER-PC', child: 'Alex' })); t.oncomplete = done; });
  db.close();
  localStorage.pc = 'a';
});

const worker = (test, data) => page.evaluate(async ([test, data]) => {
  const { active } = await navigator.serviceWorker.ready;
  const { port1, port2 } = new MessageChannel();
  const answered = new Promise((done, fail) => { port1.onmessage = e => e.data.error ? fail(new Error(e.data.error)) : done(e.data.answer); });
  active.postMessage({ test, with: data }, [port2]);
  return answered;
}, [test, data]);
/** An alert arrives. Returns once the phone has shown it. */
const arrives = alert => worker('arrives', alert);
/** Taps the one with this title. Returns the address the app would open at, when it isn't open. */
const tap = (title, { old, closed } = {}) => worker('tap', { title, old, closed });
async function open(address) {
  await page.goto('about:blank');
  await page.goto(home + address);
  await page.fill('#lock input', '1234');
  await page.click('#lock .primary');
  await page.waitForSelector('nav button');
}

const HEALTH = { title: 'FocusGuard on HOME-PC', body: 'FocusGuard’s health check was removed, and couldn’t be put back.', pc: 'a', tag: 'a-news-Ab_3-xYz9012', waiting: 0 };
await arrives(HEALTH);
const address = await tap(HEALTH.title, { closed: true });
check('A tap opens the app at the alert, from a PC that doesn’t say where', /^\.\/#alert\/a\/\d+$/.test(address), address);
await open(address.slice(2));
await page.waitForSelector('[data-key=tapped]');
let all = await text();
check('The alert is there to read', all.includes(HEALTH.title) && all.includes(HEALTH.body) && /Notification from today at \d\d:\d\d/.test(all), all);
check('On the page with everything that happened', all.includes('Everything that happened') && all.includes('Roblox closed'), all);
check('The number on the icon goes, as nothing was asked for', await page.evaluate(() => window.badgeCleared === true));
await picture('alert-tapped');
await page.click('[data-key=back]');
await page.click('[data-key=all]');
check('It goes away when the parent moves on', await page.locator('[data-key=tapped]').count() === 0);

const QUIET = { title: 'Not heard from Sam’s PC', body: 'It stopped answering and didn’t say that it was going to sleep or shutting down.', pc: 'a', tag: 'a-quiet', open: 'home' };
await arrives(QUIET);
await page.click('[data-key=back]');
await tap(QUIET.title);
await page.waitForSelector('[data-key=tapped]');
all = await text();
check('With the app open, a tap shows the alert too', all.includes(QUIET.title) && all.includes(QUIET.body), all);
await page.click('[data-key=back]');
all = await text();
check('A PC that went quiet is in the list, though the PC can’t say so', await page.locator('.timeline .Quiet').count() === 1 && all.includes(QUIET.title), all);
await picture('alert-quiet-home');

const OTHER = { ...HEALTH, title: 'Parent PIN on OTHER-PC', body: 'Several wrong PINs were typed.', pc: 'z', tag: 'z-news', open: 'activity' };
await arrives(OTHER);
await tap(OTHER.title);
await page.waitForSelector('[data-key=tapped]');
all = await text();
check('An alert about another PC opens on that PC', all.includes(OTHER.body) && !all.includes(QUIET.title) && await page.evaluate(() => localStorage.pc) === 'z', all);

const ASK = { title: 'Sam asked for more time', body: 'Roblox, 30 minutes', pc: 'a', tag: 'a-x1y2', waiting: 1 };
await arrives(ASK);
await tap(ASK.title);
await page.waitForSelector('nav .on:has-text("Requests")');
check('A request still opens Requests', (await text()).includes('No requests right now'), await text());
await tap('none', { old: { pc: 'a' } });
check('One that arrived before the update still opens', (await page.locator('nav .on').innerText()).includes('Requests'));

check('Alerts about a PC go when it is disconnected', await page.evaluate(async () => {
  const { leave, loadAlerts } = await import('./link.js');
  const before = (await loadAlerts()).length;
  await leave({ id: 'z', phone: 'b', token: 'c' });
  const after = await loadAlerts();
  return before === 4 && after.length === 3 && after.every(a => a.pc === 'a');
}));
check('No more than 50 are kept', await worker('fill') === 50);
check('And when the PC itself has removed the phone', await page.evaluate(async () => {
  const { forget, loadAlerts } = await import('./link.js');
  await forget({ id: 'a' });
  return (await loadAlerts()).length === 0;
}));
await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
