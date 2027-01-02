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
const picture = name => pictures && page.screenshot({ path: join(pictures, `${name}.png`), fullPage: false });

const at = minutes => new Date(Date.now() - minutes * 60_000).toISOString();
const several = at(3);
const now = {
  pc: 'HOME-PC', child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], unlocks: [], phones: [], overrides: [], groups: [], activity: [], defaultGroup: 'Blocked',
  requests: [
    { rule: 'minecraft', name: 'Minecraft', minutes: 60, at: at(1) },
    { rule: 'steam', name: 'Steam', minutes: 45, at: several }, { rule: 'cs2', name: 'Counter-Strike 2', minutes: 45, at: several },
    { rule: 'roblox', name: 'Roblox', minutes: 30, at: at(5), openUntil: at(-8) },
    { rule: 'spotify', name: 'Spotify', minutes: 30, at: at(6) },
  ],
};
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
// The logo in the header is a picture file; one that can't be decoded shows as nothing at all.
const logo = await page.locator('.brand img').evaluate(img => img.decode().then(() => img.naturalWidth, () => 0));
check('The logo in the header can be shown', logo > 0, logo);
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
await page.click('[data-key=tab-requests]');

const card = words => page.locator('.request', { hasText: words });
const chosen = c => c.locator('.chip.on').innerText();
const last = () => page.evaluate(() => sent.at(-1));
const gone = c => c.waitFor({ state: 'detached' });

const minecraft = card('of Minecraft');
await minecraft.waitFor();
check('It starts at what was asked for', await chosen(minecraft) === '1 hour' && await minecraft.locator('.primary').innerText() === 'Allow 1h', await minecraft.innerText());
await picture('requests');
await minecraft.locator('.chip', { hasText: '15 min' }).click();
check('Another time can be picked', await chosen(minecraft) === '15 min' && await minecraft.locator('.primary').innerText() === 'Allow 15 min', await minecraft.innerText());
check('Only that request changes', await chosen(card('of Roblox')) === '30 min');
await page.waitForTimeout(2500); // The screen is drawn again with news from the PC.
check('It stays picked when the screen is drawn again', await chosen(minecraft) === '15 min');
await picture('requests-15');
check('Nothing is sent before Allow is pressed', !await last());
/** The message at the bottom, once it says how long this app is allowed. After 5 seconds, whatever it says by then. */
async function toastFor(name) {
  const toast = page.locator('#toast');
  await toast.filter({ hasText: `${name} allowed until` }).waitFor({ state: 'visible', timeout: 5000 }).catch(() => {});
  return toast.innerText();
}
const again = async (...requests) => {
  await page.evaluate(list => { window.askAgain = list; }, requests);
  await page.waitForFunction(() => window.askAgain === null, null, { timeout: 40_000 });
  await page.waitForTimeout(200);
};
await again({ rule: 'minecraft', name: 'Minecraft', minutes: 120, at: at(0), openUntil: at(-8) }); // It has 8 minutes left.
await card('asked for 2h of Minecraft').waitFor();
check('It stays picked when the child asks again for longer', await chosen(minecraft) === '15 min' && await minecraft.locator('.primary').innerText() === 'Allow 15 min', await minecraft.innerText());
await minecraft.locator('.primary').click();
await gone(minecraft);
let s = await last();
const ends = [0, 1].map(late => new Date(Date.now() + (23 - late) * 60_000).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }).replace('00:00', 'midnight'));
const said = await toastFor('Minecraft');
check('The 15 minutes come after the time it has left', ends.some(e => said.includes(`Minecraft allowed until ${e}.`)), { said, ends });
check('15 minutes is what the PC is told', s.do === 'startOverride' && s.minutes === 15 && s.rule === 'minecraft', s);

const group = card('of 2 apps');
check('A time that isn’t on the list has its own button', await chosen(group) === '45 min', await group.innerText());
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
await roblox.locator('.chip', { hasText: 'Until midnight' }).click();
check('Until midnight says until midnight', await roblox.locator('.primary').innerText() === 'Allow until midnight', await roblox.innerText());
const left = (new Date().setHours(24, 0, 0, 0) - Date.now()) / 60_000;
await roblox.locator('.primary').click();
await gone(roblox);
s = await last();
const allDay = await toastFor('Roblox');
check('All day ends at midnight, whatever time it has left', allDay.includes('Roblox allowed until midnight'), allDay);
check('All day lasts until midnight', Math.abs(s.minutes - left) < 2, [s, left]);

const spotify = card('of Spotify');
await spotify.locator('text=Not now').click();
await gone(spotify);
s = await last();
check('Not now still turns it down', s.do === 'declineRequest' && s.rule === 'spotify', s);
await again({ rule: 'minecraft', name: 'Minecraft', minutes: 30, at: at(0) });
await minecraft.waitFor();
check('Once answered, the next request starts at what was asked for', await chosen(minecraft) === '30 min', await minecraft.innerText());

// Extra time for revision: the child starts it, so a yes doesn't say when it ends.
await again({ rule: 'reward:games', name: 'Games for 1 hour of revision', minutes: 20, at: at(1) });
const reward = card('Sam earned 20 min of Games for 1 hour of revision');
await reward.waitFor();
await reward.evaluate(card => card.scrollIntoView({ block: 'center' }));
await picture('reward-request');
await reward.locator('.primary').click();
await gone(reward);
s = await last();
check('A reward is allowed like any other request', s.do === 'startOverride' && s.minutes === 20 && s.rule === 'reward:games', s);
const told = await page.waitForSelector('text=Sam can start their 20 min when they like', { timeout: 5000 }).catch(() => null);
check('It says the child can start it', told !== null, await page.locator('body').innerText());

// Websites with a limit of their own, and the revision done so far, on the first page.
await page.evaluate(async () => {
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  const store = () => db.transaction('pcs', 'readwrite').objectStore('pcs');
  const pc = await new Promise(done => { const r = store().get('a'); r.onsuccess = () => done(r.result); });
  Object.assign(pc.data.now, { requests: [], groups: [{ id: 'games', name: 'Games', limit: 120, used: 40 }], siteLimits: [{ name: 'YouTube', limit: 60, used: 25 }, { name: 'Reddit', limit: 30, used: 31 }],
    reward: { group: 'Games', sites: 'GO 4 Schools and Sparx', done: 35, of: 60, earns: 20, ready: 20 } });
  await new Promise(done => { const r = store().put(pc); r.onsuccess = done; });
  db.close();
});
await page.reload();
await page.fill('#lock input', '1234');
await page.click('#lock .primary');
await page.click('nav button:has-text("Home")');
await page.waitForSelector('text=Revision today');
const home2 = await page.locator('body').innerText();
check('Home shows the time used on limited websites', /YouTube\s+25 min of 1h/.test(home2) && /Reddit\s+30 min of 30 min/.test(home2), home2);
check('Home shows the revision so far', /GO 4 Schools and Sparx\s+35 min of 1h/.test(home2) && home2.includes('1 hour earns 20 minutes of Games. 20 minutes is ready for them to start.'), home2);
await page.locator('h2', { hasText: 'Time used today' }).scrollIntoViewIfNeeded();
await page.evaluate(() => scrollBy(0, 400));
await picture('home-limits-rewards');
await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
