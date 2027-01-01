// Taps things that were closed, in the phone app, and checks what the PC would be told to allow.
// node tests/e2e/phone-allow.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };

/** Stands in for the PC: always online, and it does whatever it is told. */
const FAKE = `
window.sent = [];
window.saved = [];
export async function loadAlerts() { return window.saved; }
export async function poll(pc) { pc.seenAt = Date.now(); return ['now']; }
export async function send(pc, command) {
  sent.push(command);
  const id = String(sent.length);
  pc.data.now = { ...pc.data.now, results: [{ id, ok: true }] };
  return id;
}`;
const server = createServer(async (req, res) => {
  const file = new URL(req.url, 'http://x').pathname.replace(/^\/app\//, '') || 'index.html';
  try {
    let body = await readFile(join(folder, file));
    if (file === 'link.js') body = String(body).replace('export async function poll(', 'async function realPoll(').replace('export function send(', 'function realSend(').replace('export const loadAlerts =', 'const realAlerts =') + FAKE;
    res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream' }).end(body);
  } catch { res.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, done));
const home = `http://localhost:${server.address().port}/app/`;

// Between 21:00 and 22:00 here, whenever it runs: "all day" is short then, and nothing else reaches midnight.
const ahead = (21 - new Date().getUTCHours() + 34) % 24 - 10;
const timezoneId = `Etc/GMT${ahead > 0 ? '-' : '+'}${Math.abs(ahead)}`;
process.env.TZ = timezoneId;
const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const page = await (await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, timezoneId, serviceWorkers: 'block' })).newPage();
page.setDefaultTimeout(8000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error in the phone app', false, e.message));
const picture = async name => { if (pictures) { await page.waitForTimeout(500); await page.screenshot({ path: join(pictures, `${name}.png`), fullPage: false }); } }; // Once the menu has slid in.


const at = minutes => new Date(Date.now() - minutes * 60_000).toISOString();
const STUCK = 'FocusGuard tried to close it but was stopped, so it stayed open. Another program stopped it. (Windows error 5)';
const site = 'Not on the list. It\'s on the Parent panel\'s Websites page';
const items = [
  { at: at(1), kind: 'Blocked', name: 'Steam', detail: 'Not allowed now', rule: 'steam' },
  { at: at(2), kind: 'Blocked', name: 'video.test', detail: site, rule: 'site:video.test' },
  { at: at(3), kind: 'Blocked', name: 'Paint', detail: 'Not on the list', open: true },
  { at: at(3), kind: 'Blocked', name: 'clips.test', detail: site, rule: 'videos', ruleName: 'Videos' },
  { at: at(3), kind: 'Blocked', name: 'Old Game', detail: 'Not on the list', unsure: true },
  { at: at(3), kind: 'Blocked', name: 'Chess', detail: 'Outside the account hours', rule: '*pc*', ruleName: 'Time on the account' },
  { at: at(4), kind: 'Allowed', name: 'Roblox', detail: '30 minutes, from Mum’s phone' },
  { at: at(20), kind: 'Alert', name: 'node', detail: STUCK, rule: '*unlisted*:node.exe' },
  { at: at(20), kind: 'Alert', name: 'Epic Games', detail: STUCK, rule: 'epic' },
  { at: at(20), kind: 'Alert', name: 'Steam', detail: STUCK, rule: 'steam' },
  { at: at(21), kind: 'Alert', name: 'Clock', detail: 'It was changed' },
  // From a PC that only sends the name.
  { at: at(30), kind: 'Blocked', name: 'Old Game', detail: 'Not allowed now' },
  { at: at(31), kind: 'Blocked', name: 'Discord', detail: site },
  { at: at(32), kind: 'Blocked', name: 'Launcher', detail: 'Not allowed now' },
  { at: at(33), kind: 'Blocked', name: 'thing', detail: 'Not on the list' },
  { at: at(34), kind: 'Blocked', name: 'other.test', detail: site },
  { at: at(35), kind: 'Blocked', name: 'mystery', detail: 'Not on the list' },
];
const data = {
  now: { pc: 'HOME-PC', child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], requests: [{ rule: 'steam', name: 'Steam', minutes: 30, at: new Date().toISOString(), openUntil: new Date(Date.now() + 480_000).toISOString() }], phones: [], overrides: [], groups: [], defaultGroup: 'Blocked', unlocks: [{ rule: 'site:video.test', name: 'video.test', until: new Date(Date.now() + 600_000).toISOString() }] },
  activity: { items },
  apps: {
    rules: [{ id: 'steam', name: 'Steam', kind: 'App' }, { id: 'epic', name: 'Epic Games', kind: 'App' }, { id: 'old1', name: 'Old Game', kind: 'App', same: 'o' }, { id: 'old2', name: 'Old Game', kind: 'App', same: 'o' },
      { id: 'discord-app', name: 'Discord', kind: 'App' }, { id: 'discord-site', name: 'Discord', kind: 'Site' }, { id: 'l1', name: 'Launcher', kind: 'App', same: 'x' }, { id: 'l2', name: 'Launcher', kind: 'App', same: 'y' }],
    apps: [{ id: '1', name: 'A Thing', exe: 'Thing.exe', group: 'Blocked', isNew: true }],
  },
};
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
await page.evaluate(async data => {
  const { setPhonePin } = await import('./lock.js');
  await setPhonePin('1234');
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put({ id: 'a', phone: 'b', token: 'c', n: 0, have: {}, v: {}, data }); t.oncomplete = done; });
  db.close();
}, data);
const unlock = async () => {
  await page.fill('#lock input', '1234');
  await page.click('#lock .primary');
  await page.waitForSelector('nav button');
};
await page.reload();
await unlock();

const row = (name, n = 0) => page.locator('.closed', { hasText: name }).nth(n);
const box = page.locator('dialog[open].sheet'), press = () => box.locator('.primary').click();
const words = async () => (await box.innerText()).replace(/\s+/g, ' ');
const count = () => page.evaluate(() => sent.length);
/** The message at the bottom, once it says how long this app is allowed. After 5 seconds, whatever it says by then. */
async function toastFor(name) {
  const toast = page.locator('#toast');
  await toast.filter({ hasText: `${name} allowed until` }).waitFor({ state: 'visible', timeout: 5000 }).catch(() => {});
  return toast.innerText();
}
/** What the PC was told since, once the menu has gone. */
async function told(before) {
  await page.waitForFunction(n => sent.length > n, before);
  await box.waitFor({ state: 'detached' });
  return page.evaluate(() => sent.at(-1));
}

await picture('home');
await row('Steam').click();
check('A tap on Home asks how long to allow it', /Allow Steam\?.*How long to allow/.test(await words()), await words());
check('Nothing is sent by the tap', await count() === 0);
await box.locator('.close').click();
await page.click('[data-key=all]');
await picture('activity');
check('Only what was closed can be tapped', await page.locator('.closed').count() === 15 && await page.locator('.closed', { hasText: /Roblox|Clock/ }).count() === 0, await page.locator('.closed').count());

let n = await count();
await row('Steam').click();
await picture('allow-app');
await box.locator('.chip', { hasText: '1 hour' }).click();
check('The button says for how long', await box.locator('.primary').innerText() === 'Allow for 1h', await words());
await press();
let s = await told(n);
check('An app is allowed for the time picked', s.do === 'startOverride' && s.kind === 'UnlockItem' && s.minutes === 60 && s.rule === 'steam' && !s.rules, s);
const ends = [0, 1].map(late => new Date(Date.now() + (68 - late) * 60_000).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }));
const said = await toastFor('Steam');
check('It says until when, after the 8 minutes it has left', ends.some(e => said.includes(`Steam allowed until ${e}`)), { said, ends });

n = await count();
await row('video.test').click();
check('It says when it is allowed already', /It’s allowed until \d\d:\d\d|It’s allowed until midnight/.test(await words()), await words());
await box.locator('.chip', { hasText: 'Other' }).click();
await box.locator('input[name=minutes]').fill('20');
await press();
await picture('allow-website');
check('Another time can be typed', /Allow video\.test\?/.test(await words()) && await box.locator('.primary').innerText() === 'Allow for 20 min', await words());
await press();
s = await told(n);
check('A website is allowed by itself', s.minutes === 20 && s.rule === 'site:video.test', s);

n = await count();
await row('clips.test').click();
check('It names the rule when that allows more than what was closed', /^Allow Videos\?.*clips\.test goes by the rule “Videos”/.test(await words()), await words());
await picture('allow-rule');
await press();
s = await told(n);
check('And that is what is allowed', s.rule === 'videos', s);
await row('Old Game').click();
check('When the PC isn’t certain, the name isn’t used to guess', /doesn’t say exactly which one/.test(await words()), await words());
await box.locator('.close').click();
await row('Chess').click();
check('Nothing to allow once the account can be used again', /can be used now/.test(await words()) && await box.locator('.primary').count() === 0, await words());
await box.locator('.close').click();

await row('Paint').click();
check('Something that opens by now has nothing to allow', /isn’t blocked on Sam’s PC any more/.test(await words()) && await box.locator('.primary').count() === 0, await words());
await box.locator('.close').click();

// A PC from before 0.9.9 only sends names.
for (const [name, rules, nth = 0] of [['Old Game', 'old1,old2', 1], ['Discord', 'discord-site'], ['thing', '*unlisted*:thing.exe'], ['other.test', 'site:other.test']]) {
  n = await count();
  await page.locator('.closed', { has: page.locator(`b:text-is("${name} closed")`) }).nth(nth).click();
  await press();
  s = await told(n);
  check(`${name}: found by its name`, (s.rules ?? [s.rule]).join() === rules, s);
}
for (const name of ['Launcher', 'mystery']) {
  await row(name).click();
  check(`${name}: not certain, so the parent picks`, /doesn’t say exactly which one/.test(await words()), await words());
  await press();
  check(`${name}: from the whole list`, await box.locator('.pick li').count() > 5, await words());
  await box.locator('.close').click();
}

// An alert about several apps that couldn't be closed.
await page.evaluate(alert => { window.saved.push(alert); }, { at: Date.now() - 19 * 60_000, pc: 'a', tag: 'a-news-x', title: '3 apps stayed open on HOME-PC', body: 'FocusGuard was stopped from closing node, Epic Games and Steam. Another program stopped it.' });
const tapped = async () => {
  await page.evaluate(() => { location.hash = `#alert/a/${window.saved.at(-1).at}`; navigator.serviceWorker?.dispatchEvent(Object.assign(new Event('message'), { data: { go: location.hash } })); });
  await page.waitForSelector('[data-key=tapped-allow]');
};
await tapped();
await picture('alert-several');
await page.click('[data-key=tapped-allow]');
check('Each app has its own tick, and none is ticked', await box.locator('.ticks input').count() === 3 && await box.locator('.ticks input:checked').count() === 0, await words());
n = await count();
await press();
check('Nothing is allowed without a tick', await count() === n && await box.count() === 1);
await box.locator('label', { hasText: 'Steam' }).click();
await box.locator('.chip', { hasText: '2 hours' }).click();
await picture('allow-several');
check('The ticks stay when the time changes', await box.locator('.ticks input:checked').count() === 1);
await press();
s = await told(n);
check('Only the ticked app is allowed', (s.rules ?? [s.rule]).join() === 'steam' && s.minutes === 120, s);

await page.evaluate(alert => { window.saved.push(alert); }, { at: Date.now() - 18 * 60_000, pc: 'a', tag: 'a-news-y', title: 'node on HOME-PC', body: STUCK });
await tapped();
await page.click('[data-key=tapped-allow]');
check('An alert about one app is about that app', /Allow node\?/.test(await words()) && await box.locator('.ticks').count() === 0, await words());

await box.locator('.close').click();

// Outside the account hours only more time on the account helps.
await page.evaluate(async () => {
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  const store = () => db.transaction('pcs', 'readwrite').objectStore('pcs');
  const pc = await new Promise(done => { const r = store().get('a'); r.onsuccess = () => done(r.result); });
  pc.data.now.pcHours = { rule: '*pc*', allowed: false };
  await new Promise(done => { const r = store().put(pc); r.onsuccess = done; });
  db.close();
  history.replaceState(null, '', location.pathname);
});
await page.reload();
await unlock();
await page.click('[data-key=all]');
await row('Chess').click();
check('Outside the account hours it offers time on the account', /^Allow time on the account\?.*Chess was closed because it’s outside the account hours/.test(await words()), await words());
await picture('allow-account');
n = await count();
await press();
s = await told(n);
check('And allows that', s.rule === '*pc*', s);

await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
