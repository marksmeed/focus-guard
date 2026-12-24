// Opens the phone app while things go wrong, and checks that there is always something on screen.
// node tests/e2e/phone-opening.mjs [phone folder] [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = process.argv[2] ?? new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[3];
const TYPES = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.webmanifest': 'application/manifest+json' };

/** Each check has its own website. site.trouble says, for a file name: 'hang', a status number, or null when nothing is wrong. */
const website = async site => {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://x').pathname;
    if (path === '/api/relay.php') { res.end(JSON.stringify({ ok: false, error: site.relay ?? 'server' })); return; }
    const file = path.replace(/^\/app\//, '') || 'index.html';
    const wrong = site.trouble?.(file);
    if (wrong === 'hang') return;
    if (wrong) { res.writeHead(wrong).end('busy'); return; }
    try { res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream', 'Cache-Control': 'no-cache' }).end(await readFile(join(folder, file))); }
    catch { res.writeHead(404).end(); }
  });
  await new Promise(done => server.listen(0, done));
  return server;
};
const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });

const words = page => page.evaluate(() => document.body?.innerText.trim() ?? '').catch(() => '');
/** Waits for text on screen. Returns how many seconds it took, or null. */
async function shows(page, pattern, seconds) {
  const from = Date.now();
  while (Date.now() - from < seconds * 1000) {
    if (pattern.test(await words(page))) return (Date.now() - from) / 1000;
    await new Promise(done => setTimeout(done, 100));
  }
  return null;
}
/** Saves a PC and a phone PIN, as if this phone had been connected before. */
const connect = page => page.evaluate(async () => {
  const { setPhonePin } = await import('./lock.js');
  await setPhonePin('1234');
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put({ id: 'a', phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: {} }); t.oncomplete = done; });
  db.close();
});

let bad = 0;
async function check(name, { before, then, expect, within, connected = true, relay, unlock }) {
  const site = {};
  const server = await website(site);
  const home = `http://localhost:${server.address().port}/app/`;
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
  let page = await context.newPage();
  await page.goto(home);
  if (!await shows(page, /Connect to your child/, 10)) throw new Error('The app doesn’t open at all.');
  await page.evaluate(() => navigator.serviceWorker.ready);
  await page.waitForFunction(() => navigator.serviceWorker.controller?.state === 'activated');
  if (connected) await connect(page);
  await page.close();
  page = await context.newPage();
  if (before) await page.addInitScript(before);
  site.trouble = then;
  site.relay = relay;
  page.goto(home).catch(() => {});
  if (unlock && await shows(page, LOCKED, 5)) { await page.fill('#lock input', '1234'); await page.click('#lock .primary'); }
  const took = await shows(page, expect, within);
  if (took === null) bad++;
  console.log(`${took === null ? 'FAIL' : 'ok  '} ${name}: ${took === null ? `after ${within} s it shows ${JSON.stringify((await words(page)).slice(0, 120))}` : `${took.toFixed(1)} s`}`);
  if (pictures) await page.screenshot({ path: join(pictures, `${name.replace(/\W+/g, '-')}.png`), timeout: 5000 }).catch(() => {});
  await context.close();
  server.close();
  server.closeAllConnections();
}

const LOCKED = /FocusGuard is locked/;
const STUCK = /didn’t open[\s\S]*Try again/;
await Promise.all([
  check('Nothing wrong', { expect: LOCKED, within: 3 }),
  check('Disconnected phone', { connected: false, expect: /Connect to your child/, within: 3 }),
  check('Website never answers', { then: () => 'hang', expect: LOCKED, within: 5 }),
  check('One file never answers', { then: f => f === 'lock.js' ? 'hang' : null, expect: LOCKED, within: 5 }),
  check('Website is busy', { then: () => 503, expect: LOCKED, within: 5 }),
  check('Phone never says if it has Face ID', { before: () => { PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable = () => new Promise(() => {}); }, expect: LOCKED, within: 5 }),
  check('Saved data answers the second time', { before: () => {
    const real = IDBFactory.prototype.open;
    let count = 0;
    IDBFactory.prototype.open = function (...all) { return count++ ? real.apply(this, all) : {}; };
}, expect: LOCKED, within: 6 }),
  check('Saved data never answers', { before: () => { IDBFactory.prototype.open = () => ({}); }, expect: STUCK, within: 16 }),
  check('A script is broken', { before: () => Object.defineProperty(window, 'device', { get: () => undefined, set() {} }), expect: STUCK, within: 6 }),
  check('Removed on the PC, then unlocked', { relay: 'gone', unlock: true, expect: /Connect to your child/, within: 5 }),
]);
await browser.close();
process.exitCode = bad ? 1 : 0;
