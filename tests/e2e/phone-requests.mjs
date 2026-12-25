// Answers requests for more time in the phone app, and checks what would be sent to the PC.
// node tests/e2e/phone-requests.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.webmanifest': 'application/manifest+json' };

/** Stands in for the PC: always online, and it does whatever it is told. */
const FAKE = `
window.sent = [];
window.askAgain = null; // Requests the child makes again, with a new time of asking.
export async function poll(pc) {
  pc.seenAt = Date.now();
  if (window.askAgain) {
    pc.data.now = { ...pc.data.now, requests: [...pc.data.now.requests.filter(r => !window.askAgain.some(a => a.rule === r.rule)), ...window.askAgain] };
    window.askAgain = null;
  }
  return ['now'];
}
export async function send(pc, command) {
  sent.push(command);
  const id = String(sent.length), rules = [...(command.rules ?? [command.rule]), ...(command.notRules ?? [])];
  pc.data.now = { ...pc.data.now, requests: pc.data.now.requests.filter(r => !rules.includes(r.rule)), results: [{ id, ok: true }] };
  return id;
}`;
const server = createServer(async (req, res) => {
  const file = new URL(req.url, 'http://x').pathname.replace(/^\/app\//, '') || 'index.html';
  try {
    let body = await readFile(join(folder, file));
    if (file === 'link.js') body = String(body).replace('export async function poll(', 'async function realPoll(').replace('export function send(', 'function realSend(') + FAKE;
    res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream' }).end(body);
  } catch { res.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, done));
const home = `http://localhost:${server.address().port}/app/`;

const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const page = await (await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, serviceWorkers: 'block' })).newPage();
page.setDefaultTimeout(8000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error in the phone app', false, e.message));
const picture = name => pictures && page.screenshot({ path: join(pictures, `${name}.png`), fullPage: false });

const at = minutes => new Date(Date.now() - minutes * 60_000).toISOString();
const several = at(3);
const now = {
  pc: 'HOME-PC', child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], unlocks: [], phones: [], overrides: [], groups: [], activity: [], defaultGroup: 'Blocked',
  requests: [
    { rule: 'minecraft', name: 'Minecraft', minutes: 60, at: at(1) },
    { rule: 'steam', name: 'Steam', minutes: 45, at: several }, { rule: 'cs2', name: 'Counter-Strike 2', minutes: 45, at: several },
    { rule: 'roblox', name: 'Roblox', minutes: 30, at: at(5) },
    { rule: 'spotify', name: 'Spotify', minutes: 30, at: at(6) },
  ],
};
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
await page.evaluate(async now => {
  const { setPhonePin } = await import('./lock.js');
  await setPhonePin('1234');
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put({ id: 'a', phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: { now, apps: { rules: [], seen: [] } } }); t.oncomplete = done; });
  db.close();
}, now);
await page.reload();
await page.fill('#lock input', '1234');
await page.click('#lock .primary');
await page.click('nav button:has-text("Requests")');

const card = words => page.locator('.request', { hasText: words });
const chosen = c => c.locator('.chip.on').innerText();
const last = () => page.evaluate(() => sent.at(-1));
const gone = c => c.waitFor({ state: 'detached' });

const minecraft = card('of Minecraft');
await minecraft.waitFor();
check('It starts at what was asked for', await chosen(minecraft) === '1h' && await minecraft.locator('.primary').innerText() === 'Allow 1h', await minecraft.innerText());
await picture('requests');
await minecraft.locator('.chip', { hasText: '15m' }).click();
check('Another time can be picked', await chosen(minecraft) === '15m' && await minecraft.locator('.primary').innerText() === 'Allow 15 min', await minecraft.innerText());
check('Only that request changes', await chosen(card('of Roblox')) === '30m');
await page.waitForTimeout(2500); // The screen is drawn again with news from the PC.
check('It stays picked when the screen is drawn again', await chosen(minecraft) === '15m');
await picture('requests-15');
check('Nothing is sent before Allow is pressed', !await last());
const again = async (...requests) => {
  await page.evaluate(list => { window.askAgain = list; }, requests);
  await page.waitForFunction(() => window.askAgain === null, null, { timeout: 40_000 });
  await page.waitForTimeout(200);
};
await again({ rule: 'minecraft', name: 'Minecraft', minutes: 120, at: at(0) });
await card('asked for 2h of Minecraft').waitFor();
check('It stays picked when the child asks again for longer', await chosen(minecraft) === '15m' && await minecraft.locator('.primary').innerText() === 'Allow 15 min', await minecraft.innerText());
await minecraft.locator('.primary').click();
await gone(minecraft);
let s = await last();
check('15 minutes is what the PC is told', s.do === 'startOverride' && s.minutes === 15 && s.rule === 'minecraft', s);

const group = card('of 2 apps');
check('A time that isn’t on the list has its own button', await chosen(group) === '45m', await group.innerText());
await group.locator('.chip', { hasText: 'Other' }).click();
const box = page.locator('dialog input[name=minutes]');
for (const wrong of ['0', '1.5', 'abc', '1441', '']) {
  await box.fill(wrong);
  await page.click('dialog .primary');
  check(`"${wrong}" minutes is refused`, /Type a number/.test(await page.locator('dialog .error').innerText()));
}
await box.fill('20');
await picture('requests-other');
await page.click('dialog .primary');
check('A typed time is picked', await chosen(group) === '20 min' && await group.locator('.primary').innerText() === 'Allow ticked for 20 min', await group.innerText());
const now2 = at(0);
await again({ rule: 'steam', name: 'Steam', minutes: 60, at: now2 }, { rule: 'cs2', name: 'Counter-Strike 2', minutes: 60, at: now2 });
await card('asked for 1h of 2 apps').waitFor();
check('A typed time stays when the child asks again', await chosen(group) === '20 min', await group.innerText());
await group.locator('label', { hasText: 'Steam' }).click();
await picture('requests-several');
await group.locator('.primary').click();
await gone(group);
s = await last();
check('Several apps: the typed time, for the ticked ones only', s.minutes === 20 && s.rules.join() === 'cs2' && s.notRules.join() === 'steam', s);

const roblox = card('of Roblox');
await roblox.locator('.chip', { hasText: 'All day' }).click();
check('All day says until midnight', await roblox.locator('.primary').innerText() === 'Allow until midnight', await roblox.innerText());
const left = (new Date().setHours(24, 0, 0, 0) - Date.now()) / 60_000;
await roblox.locator('.primary').click();
await gone(roblox);
s = await last();
check('All day lasts until midnight', Math.abs(s.minutes - left) < 2, [s, left]);

const spotify = card('of Spotify');
await spotify.locator('text=Not now').click();
await gone(spotify);
s = await last();
check('Not now still turns it down', s.do === 'declineRequest' && s.rule === 'spotify', s);
await again({ rule: 'minecraft', name: 'Minecraft', minutes: 30, at: at(0) });
await minecraft.waitFor();
check('Once answered, the next request starts at what was asked for', await chosen(minecraft) === '30m', await minecraft.innerText());
await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
