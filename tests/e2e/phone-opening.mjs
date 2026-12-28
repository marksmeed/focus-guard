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

/** A later version, whose app.js can't start with the link.js before it. */
const VERSION2 = {
  'sw.js': text => text.replace(/focusguard-\d+/, 'focusguard-9999'),
  'link.js': text => `${text}\nexport const version = 2;`,
  'app.js': text => `import { version } from './link.js';\n${text}\ndocument.documentElement.dataset.version = version;`,
};
/** Each check has its own website. site.trouble says, for a file name: 'hang', a status number, or null when nothing is wrong. */
const website = async site => {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://x').pathname;
    if (path === '/api/relay.php') { res.end(JSON.stringify({ ok: false, error: site.relay ?? 'server' })); return; }
    const file = path.replace(/^\/app\//, '') || 'index.html';
    const wrong = site.trouble?.(file);
    if (wrong === 'hang') return;
    if (wrong) { res.writeHead(wrong).end('busy'); return; }
    const changed = site.version2 && VERSION2[file];
    try { res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream', 'Cache-Control': 'no-cache', Vary: 'User-Agent' }).end(changed ? changed(await readFile(join(folder, file), 'utf8')) : await readFile(join(folder, file))); }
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
const connect = (page, data = {}) => page.evaluate(async data => {
  const { setPhonePin } = await import('./lock.js');
  await setPhonePin('1234');
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put({ id: 'a', phone: 'b', token: 'c', n: 0, have: {}, v: {}, data }); t.oncomplete = done; });
  db.close();
}, data);

let bad = 0;
async function check(name, { before, then, expect, within, connected = true, relay, unlock, never, data }) {
  const site = {};
  const server = await website(site);
  const home = `http://localhost:${server.address().port}/app/`;
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
  let page = await context.newPage();
  await page.goto(home);
  if (!await shows(page, /Connect to your child/, 10)) throw new Error('The app doesn’t open at all.');
  await page.evaluate(() => navigator.serviceWorker.ready);
  await page.waitForFunction(() => navigator.serviceWorker.controller?.state === 'activated');
  if (connected) await connect(page, data);
  await page.close();
  page = await context.newPage();
  if (before) await page.addInitScript(before);
  site.trouble = then;
  site.relay = relay;
  page.goto(home).catch(() => {});
  if (unlock && await shows(page, LOCKED, 5)) { await page.fill('#lock input', '1234'); await page.click('#lock .primary'); }
  let took = await shows(page, never ? new RegExp(`${expect.source}|${never.source}`) : expect, within);
  if (never?.test(await words(page))) took = null;
  if (took === null) bad++;
  console.log(`${took === null ? 'FAIL' : 'ok  '} ${name}: ${took === null ? `after ${within} s it shows ${JSON.stringify((await words(page)).slice(0, 120))}` : `${took.toFixed(1)} s`}`);
  if (pictures) await page.screenshot({ path: join(pictures, `${name.replace(/\W+/g, '-')}.png`), timeout: 5000 }).catch(() => {});
  await context.close();
  server.close();
  server.closeAllConnections();
}

/** A new version arrives while the connection is bad. It must open every time, and end up all new. */
async function newVersion() {
  const site = {};
  const server = await website(site);
  const home = `http://localhost:${server.address().port}/app/`;
  const context = await browser.newContext();
  const visits = [];
  const visit = async () => {
    const page = await context.newPage();
    page.goto(home).catch(() => {});
    const opened = await shows(page, /Connect to your child/, 5) !== null;
    visits.push(opened ? await page.evaluate(() => document.documentElement.dataset.version ?? '1') : 'white');
    await page.waitForTimeout(1500); // Long enough to save a new version.
    await page.close();
  };
  await visit();
  site.version2 = true;
  site.trouble = f => f === 'link.js' ? 'hang' : null;
  await visit();
  site.trouble = null;
  server.closeAllConnections();
  for (let i = 0; i < 3; i++) await visit();
  site.trouble = () => 'hang';
  await visit();
  const ok = !visits.includes('white') && visits.slice(-2).join() === '2,2';
  if (!ok) bad++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} A new version on a bad connection: versions seen ${visits.join(', ')}`);
  await context.close();
  server.close();
  server.closeAllConnections();
}

const LOCKED = /FocusCollie is locked/;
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
  check('An alert is tapped before the lock is read', { before: () => {
    const real = IDBDatabase.prototype.transaction;
    IDBDatabase.prototype.transaction = function (...all) { return all[0] === 'app' ? { objectStore: () => ({ get: () => ({}) }) } : real.apply(this, all); };
    setTimeout(() => { location.hash = '#requests/a'; }, 1000);
  }, expect: STUCK, never: /Choose a phone PIN/, within: 12 }),
  newVersion(),
  check('Removed on the PC, then unlocked', { relay: 'gone', unlock: true, expect: /Connect to your child/, within: 5 }),
  check('Home shows a question about a website when nothing else is waiting', { data: { now: { pc: 'PC', child: 'Sam', enabled: true, mode: 'Normal', defaultGroup: 'Blocked', unlocks: [], requests: [],
    questions: [{ site: 'mathsmill.example', about: 'It looks like a website for learning.' }], groups: [], closedNow: [], phones: [], results: [], pinWays: {} } }, unlock: true, expect: /Allow mathsmill\.example\?/, within: 5 }),
]);
await browser.close();
process.exitCode = bad ? 1 : 0;
