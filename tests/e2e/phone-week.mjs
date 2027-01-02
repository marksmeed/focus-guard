// Looks at the week in the phone app, and turns the weekly summary off.
// node tests/e2e/phone-week.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };

/** Stands in for the PC: always online, and it does what it is told. */
const FAKE = `
window.sent = [];
export async function poll(pc) { pc.seenAt = Date.now(); return ['now']; }
export async function send(pc, command) {
  sent.push(command);
  const id = String(sent.length);
  const phones = command.do === 'setWeekAlerts' ? pc.data.now.phones.map(p => ({ ...p, week: command.on })) : command.do === 'setAwayAlerts' ? pc.data.now.phones.map(p => ({ ...p, away: command.on })) : pc.data.now.phones;
  pc.data.now = { ...pc.data.now, phones, results: [{ id, ok: true }] };
  return id;
}`;
// This phone takes alerts. Where they go is made up.
const ALERTS = () => {
  if (location.protocol === 'about:') return;
  localStorage.endpoint = 'https://push.example/1';
  Object.defineProperty(Notification, 'permission', { get: () => 'granted' });
};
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
page.on('console', m => { if (/Content Security Policy/.test(m.text())) check('Nothing the page’s own rules refuse', false, m.text()); });
const picture = name => pictures && page.screenshot({ path: join(pictures, `${name}.png`), fullPage: true });

const now = {
  pc: 'HOME-PC', child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], unlocks: [], requests: [], defaultGroup: 'Blocked',
  phones: [{ id: 'b', name: 'Mum’s phone', you: true, alerts: true, changes: true, week: true, away: true }],
  groups: [{ id: 'games', name: 'Games', limit: 90, used: 40 }],
  weeks: {
    this: { from: '2027-01-04', to: '2027-01-10', groups: [{ name: 'Games', minutes: 380 }, { name: 'Videos', minutes: 180 }, { name: 'Social', minutes: 45 }], appsClosed: 12, sitesClosed: 3,
      apps: [{ name: 'Roblox', times: 7 }, { name: 'Steam', times: 4 }, { name: '<b>Discord</b>', times: 1 }], asked: 5, allowed: 3, declined: 1 },
    last: { from: '2026-12-28', to: '2027-01-03', timeFrom: '2026-12-31', groups: [{ name: 'Games', minutes: 95 }], appsClosed: 0, sitesClosed: 0, apps: [], asked: 0, allowed: 0, declined: 0 },
  },
};
/** Puts this PC in the phone and opens the app, as if from an alert when there is an address. */
async function open(now, address = '') {
  await page.evaluate(async now => {
    const { setPhonePin } = await import('./lock.js');
    await setPhonePin('1234');
    const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
    await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); t.objectStore('pcs').put({ id: 'a', phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: { now, apps: { rules: [], seen: [] } } }); t.oncomplete = done; });
    db.close();
  }, now);
  await page.goto('about:blank');
  await page.goto(home + address);
  await page.fill('#lock input', '1234');
  await page.click('#lock .primary');
  await page.waitForSelector('nav button');
}
const text = () => page.locator('main').innerText();
const has = async (name, ...words) => { const all = (await text()).replace(/\s+/g, ' '); check(name, words.every(w => all.includes(w)), all); };

await page.addInitScript(ALERTS);
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
await open(now);
await has('Home has the week in a line', 'Sam’s week', 'Games 6h 20m, Videos 3h, Social 45 min. 12 apps closed');
await picture('week-home');
await page.click('[data-key=week]');
await has('The week so far', 'Sam’s week', '4 to 10 January, so far', 'Games 6h 20m', 'Social 45 min', '12 apps and 3 websites', 'Roblox 7 times', 'Discord</b> 1 time', 'Asked 5 times', 'Allowed 3 times', 'Not now 1 time', 'Not answered 1 time');
check('Home stays lit in the menu', await page.locator('nav .on').innerText() === 'Home');
const widths = await page.locator('.bar rect').evaluateAll(all => all.map(r => r.getBoundingClientRect().width / r.closest('.bar').getBoundingClientRect().width));
check('The bars are as long as the time', Math.abs(widths[0] - 1) < 0.01 && Math.abs(widths[1] - 180 / 380) < 0.01, widths);
await picture('week-this');
await page.click('[data-key=last-week]');
await has('Last week', '28 December to 3 January', 'Games 1h 35m', 'Counted since Thursday 31 December.', 'Nothing was closed.', 'Nothing was asked for.');
await picture('week-last');
await page.setViewportSize({ width: 320, height: 700 });
await page.click('[data-key=this-week]');
check('It fits on a small phone', await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
await picture('week-small');
await page.setViewportSize({ width: 390, height: 844 });

await page.click('[data-key=tab-settings]');
await page.click('[data-key=alerts]');
await page.locator('[data-key=week-alerts]').waitFor();
await picture('week-settings');
await page.click('[data-key=week-alerts]');
await page.waitForSelector('[data-key=week-alerts][aria-checked=false]');
check('Turning the summary off is what the PC is told', await page.evaluate(() => sent.some(s => s.do === 'setWeekAlerts' && s.on === false)));

await page.click('[data-key=away-alerts]');
await page.waitForSelector('[data-key=away-alerts][aria-checked=false]');
check('So is turning off the alert for two days without word', await page.evaluate(() => sent.some(s => s.do === 'setAwayAlerts' && s.on === false)));

check('A PC that can’t be asked for updates has no button for it', await page.locator('[data-key=check-updates]').count() === 0);
await open({ ...now, version: '0.9.6.1', update: 'Up to date (checked 19:06)' });
await page.click('[data-key=tab-settings]');
await page.click('[data-key=help]');
await has('Settings says which version the PC has', 'Sam’s PC has FocusCollie 0.9.6.1 (beta). Up to date (checked 19:06)');
await picture('updates-settings');
await page.click('[data-key=check-updates]');
await page.waitForFunction(() => sent.some(s => s.do === 'checkForUpdates'));
check('The PC is asked to look for updates', true);

const lines = [['Can close programs', false], ['Can start programs', true], ['Can change its own files', true], ['Backup service is running', true], ['Icon by the clock is running', true], ['Website rules are in place', true], ['Can reach focusguard.uk', true], ['Can look for updates', true]]
  .map(([name, ok]) => ({ name, ok, said: ok ? 'Yes' : 'No' }));
await open({ ...now, check: { running: false, at: new Date().toISOString(), summary: 'One thing isn’t working.', lines } });
await page.click('[data-key=tab-settings]');
await has('Settings says that something is wrong', 'Something needs a look');
await page.click('[data-key=working]');
await has('How the PC’s check of itself went', 'One thing isn’t working. Checked at', 'Can close programs No', 'Can start programs Yes');
if (pictures) await page.locator('[data-key=self-check]').screenshot({ path: join(pictures, 'self-check.png') });
await page.click('[data-key=check-self]');
await page.waitForFunction(() => sent.some(s => s.do === 'checkSelfNow'));
check('The PC is asked to check itself', true);
await open({ ...now, check: { running: true, summary: 'Everything works.', lines: [] } });
await page.click('[data-key=tab-settings]');
await page.click('[data-key=working]');
check('Not asked again while it checks', await page.locator('[data-key=check-self]').isDisabled());

await open(now, '#lastweek/a');
await has('A late summary opens on last week', '28 December to 3 January');
await open(now, '#week/a');
await has('The summary opens on this week', '4 to 10 January');
const empty = { from: '2027-01-04', to: '2027-01-10', groups: [], appsClosed: 0, sitesClosed: 0, apps: [], asked: 0, allowed: 0, declined: 0 };
await open({ ...now, weeks: { this: { ...empty, timeFrom: '2027-01-06' }, last: { ...empty, from: '2026-12-28', to: '2027-01-03', timeFrom: '2027-01-06' } } }, '#week/a');
await has('A week with nothing in it', 'No time counted.', 'Nothing was closed.');
await page.click('[data-key=last-week]');
await has('A week before counting began', 'FocusCollie wasn’t counting this yet.');
const { weeks, ...old } = now;
await open({ ...old, phones: [{ ...now.phones[0], week: undefined, away: undefined }] });
check('An older PC: nothing about the week', !(await text()).includes('Sam’s week'));
await page.click('[data-key=tab-settings]');
check('An older PC: nothing about its check', await page.locator('[data-key=working]').count() === 0);
await page.click('[data-key=alerts]');
await page.locator('[data-key=change-alerts]').waitFor();
check('An older PC: no switch for the summary', await page.locator('[data-key=week-alerts], [data-key=away-alerts]').count() === 0);
await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
