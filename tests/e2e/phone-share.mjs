// Gives two PCs the same rules in the phone app, and checks what the parent is shown and what each PC is sent.
// node tests/e2e/phone-share.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { gunzipSync } from 'node:zlib';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };

/** Stands in for two PCs. They do as they are told, and "off" ones aren't heard from. */
const FAKE = `
window.sent = []; window.off = new Set(); window.real = window.real ?? {};
export async function loadAlerts() { return []; }
export async function poll(pc) {
  window.live ??= {}; live[pc.id] = pc;
  pc.seenAt = off.has(pc.id) ? 1 : Date.now();
  if (off.has(pc.id)) return [];
  if (pc.data.now.sharing.set && !pc.data.rules?.parts) { pc.data.rules = { ...pc.data.hidden, set: pc.data.now.sharing.set }; pc.v.rules = 1; return ['now', 'rules']; }
  return ['now'];
}
export async function send(pc, command) {
  sent.push({ pc: pc.id, ...command });
  const id = String(sent.length);
  const now = { ...pc.data.now };
  if (command.do === 'shareRules') now.sharing = { set: command.set, pcs: command.pcs };
  if (command.do === 'stopSharing') { now.sharing = {}; delete pc.data.rules; }
  if (command.do === 'useRules' && !off.has(pc.id)) {
    const zip = new Blob([decode(command.newRules)]).stream().pipeThrough(new DecompressionStream('gzip'));
    pc.data.rules = { ...pc.data.rules, changed: {}, parts: { ...pc.data.rules.parts, ...(await new Response(zip).json()).parts } };
    pc.v.rules++;
  }
  pc.data.now = { ...now, results: [{ id, ok: true }] };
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
const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const page = await (await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, timezoneId: 'Europe/London', serviceWorkers: 'block' })).newPage();
page.setDefaultTimeout(8000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error in the phone app', false, e.message));
const picture = async name => { if (pictures) { await page.waitForTimeout(500); await page.screenshot({ path: join(pictures, `${name}.png`) }); } };

const week = [1, 2, 3, 4, 5], weekend = [6, 0];
const school = [{ days: week, start: '16:00:00', end: '19:30:00' }, { days: weekend, start: '09:00:00', end: '20:00:00' }];
const group = (id, name, more) => ({ id, name, schedule: school, dailyLimitMinutes: null, weekendLimitMinutes: null, alwaysAllowed: false, allowInHomework: null, ...more });
const site = (name, domains, where, more) => ({ id: `web-${domains[0]}`, name, domains, group: where, groupId: null, allowInHomework: null, autoSorted: false, ...more });
const parts = () => ({
  groups: [group('games', 'Games'), group('videos', 'Videos')],
  websites: { on: true, unsorted: 'Blocked', lists: [], edition: 3, otherBrowsersBlocked: true, safeSearch: true, noAiAnswers: false, browserGamesOff: false,
    sites: [site('BBC Bitesize', ['bbc.co.uk/bitesize'], 'Always'), site('YouTube', ['youtube.com', 'youtu.be'], 'Scheduled', { groupId: 'videos' })] },
  siteLimits: [], rewards: null, hours: null, homework: { on: true, schedule: [{ days: week, start: '16:00:00', end: '18:00:00' }] }, holidays: [], notice: 10,
});
const changed = parts();
changed.groups[0] = group('games', 'Games', { dailyLimitMinutes: 90 });
changed.homework = { on: true, schedule: week.map(d => ({ days: [d], start: '16:30:00', end: '18:00:00' })) };
changed.holidays = [{ id: 'x', name: 'Christmas holidays', from: '2026-12-19', to: '2027-01-03' }];
changed.websites.sites[1] = site('YouTube', ['youtube.com', 'youtu.be'], 'Blocked');
changed.websites.sites.push(site('<b>Chess</b>', ['chess.test'], 'Always'));
// The same group with an id of its own on each PC, and one that only the desktop has.
changed.groups.push(group('m1', 'Music'), group('art', 'Art'));
changed.websites.sites.push(site('Spotify', ['spotify.com'], 'Scheduled', { groupId: 'm1' }), site('Canva', ['canva.com'], 'Scheduled', { groupId: 'art' }));
const laptop = parts();
laptop.groups.push(group('m2', 'music '), { ...group('tools', 'Tools'), alwaysAllowed: true });
const prints = name => Object.fromEntries(Object.keys(parts()).map(k => [k, `${name}-${k}`]));
const pc = (id, name, rules) => ({ id, phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: {
  now: { pc: name, child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], requests: [], phones: [{ id: 'b', name: 'Mum', you: true }], groups: [{ id: 'games', name: 'Games' }, { id: 'videos', name: 'Videos' }], defaultGroup: 'Blocked', unlocks: [], sharing: {}, version: '0.10.0' },
  sites: { on: true, defaultGroup: 'Blocked', otherBrowsers: [], otherBrowsersBlocked: true, lists: [], sites: [{ site: 'youtube.com', name: 'YouTube', group: 'Scheduled', groupId: 'videos', rule: 'web-youtube.com' }] },
  hidden: { format: 1, changed: {}, prints: prints(name), parts: rules } } });

const home = `http://localhost:${server.address().port}/app/`;
await page.goto(home);
await page.waitForSelector('text=Connect to your child');
await page.evaluate(async list => {
  await (await import('./lock.js')).setPhonePin('1234');
  const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
  await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); for (const p of list) t.objectStore('pcs').put(p); t.oncomplete = done; });
  db.close();
}, [pc('a', 'DESKTOP', changed), pc('l', 'LAPTOP', laptop)]);
await page.reload();
await page.fill('#lock input', '1234');
await page.click('#lock .primary');
await page.waitForSelector('nav button');

const box = page.locator('dialog[open].sheet');
const words = async () => (await box.innerText()).replace(/\s+/g, ' ');
const pin = async () => { const field = box.locator('input[name=now]'); if (await field.waitFor({ timeout: 1000 }).then(() => true, () => false)) { await field.fill('1234'); await box.locator('.primary').click(); } };
const sent = () => page.evaluate(() => sent);
const open = c => JSON.parse(gunzipSync(Buffer.from(c.newRules, 'base64url'))).parts;

check('Nothing about differences before the PCs are together', await page.locator('[data-key=rules-differ]').count() === 0);
await page.click('[data-key=tab-settings]');
await page.locator('[data-key=share]').scrollIntoViewIfNeeded();
await picture('share-1-settings');
await page.click('[data-key=share]');
await picture('share-2-choose');
await box.locator('.primary').click();
await pin();
await page.waitForSelector('.compare .part');
await picture('share-3-different');
let list = await sent();
check('Each PC is told about the other', list.length === 2 && list.every(c => c.do === 'shareRules' && c.set.length === 22) && list[0].pcs[0].id === 'l' && list[1].pcs[0].id === 'a', list);
let text = await words();
check('Every difference is shown', ['Times for app groups', 'Mon to Fri 16:00 to 19:30, Sat and Sun 09:00 to 20:00, no daily limit', '1 hour 30 minutes a day', 'YouTube Now Videos times (youtube.com, youtu.be) Becomes blocked', '<b>Chess</b> Now not on the list Becomes always allowed (chess.test)',
  'Mon to Fri 16:30 to 18:00', 'Christmas holidays Now not a holiday Becomes 19 December 2026 to 3 January 2027'].every(w => text.includes(w)), text);
check('What is the same isn’t', !/Bitesize|Warning before|Account hours|Safe search/.test(text), text);
await box.locator('[data-part=homework] .chip', { hasText: 'LAPTOP' }).click();
await box.locator('[data-part=groups] .chip', { hasText: 'LAPTOP' }).click();
text = await words();
check('A group that isn’t kept shows what happens to its websites', /Canva Now Art times \(canva.com\) Becomes blocked/.test(text), text);
check('An always allowed group says what it opens', /Tools Now not there Becomes always allowed, so every app in it works at any time/.test(text), text);
await box.locator('[data-part=groups] .chip', { hasText: 'DESKTOP' }).click();
check('Another PC can be chosen for one part', /Mon to Fri 16:30 to 18:00 Becomes Mon to Fri 16:00 to 18:00/.test(await words()), await words());
if (pictures) { await box.locator('[data-part=homework]').scrollIntoViewIfNeeded(); await picture('share-4-each-part'); }
check('Nothing is sent before the parent says so', (await sent()).length === 2);
await box.locator('[data-key=use-rules]').click();
await pin();
await page.waitForFunction(() => sent.length === 4);
list = (await sent()).slice(2);
const to = id => list.find(c => c.pc === id);
check('Each PC gets only what it hasn’t got', Object.keys(open(to('a'))).join() === 'homework' && Object.keys(open(to('l'))).sort().join() === 'groups,holidays,websites', list.map(c => Object.keys(open(c))));
check('with what the parent saw there', to('a').saw.homework === 'DESKTOP-homework' && to('l').saw.groups === 'LAPTOP-groups' && Object.keys(to('l').saw).length === 3, list.map(c => c.saw));
check('and websites go with their groups', open(to('l')).websites.sites.find(s => s.name === 'Spotify').groupId === 'm1' && open(to('l')).groups.some(g => g.id === 'm1'), open(to('l')));
check('for 14 days at most', list.every(c => c.until - Date.now() < 14 * 86_400_000 && c.until - Date.now() > 13 * 86_400_000));
await page.locator('.card', { hasText: 'One set of rules' }).locator('text=Up to date').first().waitFor();
await page.locator('.card', { hasText: 'One set of rules' }).scrollIntoViewIfNeeded();
await page.waitForTimeout(1500);
await picture('share-5-up-to-date');

// Free time on one is free time on both, and so is a website's group. An app isn't.
await page.click('[data-key=tab-home]');
check('No differences are left', await page.locator('[data-key=rules-differ]').count() === 0);
await page.click('[data-key=homework]');
await box.locator('[data-key=go]').click();
await page.waitForFunction(() => sent.length === 6);
list = (await sent()).slice(4);
check('Homework mode starts on both', list.every(c => c.do === 'startOverride' && c.kind === 'HomeworkMode') && new Set(list.map(c => c.pc)).size === 2, list);
await page.locator('#toast', { hasText: 'too.' }).waitFor();
await page.evaluate(() => off.add('l'));
await page.evaluate(() => { live.l.seenAt = 1; });
await page.click('[data-key=homework]');
await box.locator('[data-key=go]').click();
await page.locator('#toast', { hasText: 'Not on Sam’s PC (LAPTOP)' }).waitFor({ timeout: 15000 });
check('and isn’t kept for one that is off', (await sent()).length === 7, await sent());

// A change made at a PC while the other is off.
await page.evaluate(() => { const r = live.a.data.rules; live.a.data.rules = { ...r, changed: { notice: new Date().toISOString() }, parts: { ...r.parts, notice: 5 } }; live.a.v.rules++; });
await page.click('[data-key=tab-home]');
await page.waitForSelector('[data-key=rules-differ]');
await picture('share-6-home');
await page.click('[data-key=rules-differ]');
text = await words();
check('Only the change is shown', /Now 10 minutes Becomes 5 minutes/.test(text) && await box.locator('.part').count() === 1, text);
await box.locator('[data-key=use-rules]').click();
await pin();
await page.locator('#toast', { hasText: 'It gets these rules when it’s next on' }).waitFor({ timeout: 15000 });
await page.click('[data-key=tab-settings]');
check('The PC that is off changes later', await page.locator('text=Waiting, PC is off').count() === 1);
await page.locator('.card', { hasText: 'One set of rules' }).scrollIntoViewIfNeeded();
await picture('share-7-off');

// Something this app doesn't know: it can't be shown, so it can't be used.
await page.evaluate(() => { live.a.data.rules = { ...live.a.data.rules, format: 2 }; });
await page.click('[data-key=tab-home]');
await page.click('[data-key=rules-differ]');
check('Rules it can’t show can’t be used', /Update FocusCollie first/.test(await words()) && await box.locator('[data-key=use-rules]').count() === 0, await words());
await box.locator('.close').click();


// Not to be called up to date when it can't be compared.
const row = name => page.locator('.card', { hasText: 'One set of rules' }).locator('li', { hasText: name }).innerText();
await page.evaluate(() => { live.a.data.rules = { ...live.a.data.rules, format: 1 }; live.l.data.saved = live.l.data.rules; live.l.data.rules = { set: live.l.data.now.sharing.set, format: 1, tooBig: true }; delete live.l.queued; });
await page.click('[data-key=tab-settings]');
check('Too many websites isn’t up to date', /Can’t compare/.test(await row('LAPTOP')) && !/Up to date/.test(await row('DESKTOP')), await row('LAPTOP'));
await page.click('[data-key=compare]');
check('and says why', /too many websites/.test(await words()), await words());
await box.locator('.close').click();
await page.click('[data-key=tab-home]');
check('on Home as well', /can’t compare/.test(await page.locator('[data-key=rules-differ]').innerText()));
await page.evaluate(() => { live.l.data.rules = undefined; });
await page.click('[data-key=tab-settings]');
check('Nor is one that hasn’t sent its rules', /No rules from it yet/.test(await row('LAPTOP')) && !/Up to date/.test(await row('DESKTOP')), await row('LAPTOP'));

// Account hours that would lock every account, and that are still waiting for a PC that is off when something else is sent.
await page.evaluate(() => {
  const own = live.a.data.rules, plain = { ...own.parts, hours: null, notice: 10 };
  live.l.data.rules = { ...live.l.data.saved, format: 1, parts: plain, locks: ['Sam', 'Mum'], changed: {} };
  live.l.queued = { v: live.l.v.rules, until: Date.now() + 1e9, parts: { hours: { on: true, schedule: [{ days: [1], start: '07:00:00', end: '20:00:00' }] } } };
  live.a.data.rules = { ...own, parts: { ...plain, notice: 15, hours: live.l.queued.parts.hours }, changed: { notice: new Date().toISOString() } };
});
await page.click('[data-key=tab-home]');
await page.click('[data-key=rules-differ]');
await box.locator('[data-key=use-rules]').click();
await pin();
await page.locator('dialog[open]', { hasText: 'Sam, Mum' }).waitFor();
check('The parent is asked about locking every account', true);
const before = (await sent()).length;
await page.locator('dialog[open] button', { hasText: 'Turn on' }).click();
await page.waitForFunction(n => sent.length > n, before, { timeout: 15000 });
const last = (await sent()).at(-1);
check('and the PC is told so', last.confirmed === true && Object.keys(open(last)).sort().join() === 'hours,notice', last);

// Groups go where the PC puts them.
const lines = await page.evaluate(async () => {
  const { differences } = await import('./rules.js');
  const g = (id, name, alwaysAllowed = false) => ({ id, name, schedule: [], dailyLimitMinutes: null, weekendLimitMinutes: null, alwaysAllowed, allowInHomework: null });
  const of = (a, b) => differences({ ...live.a.data.rules.parts, groups: a }, { ...live.a.data.rules.parts, groups: b }).find(d => d.key === 'groups')?.lines ?? [];
  return [of([g('a', 'Games'), g('b', 'School')], [g('a', 'School', true)]), of([g('m2', 'music ')], [g('m1', 'Music')]), of([g('a', 'X')], [g('a', 'X')])];
});
check('Each group on the PC has its line', lines[0].length === 2 && lines[0][0].name === 'Games' && /called “School”, always allowed/.test(lines[0][0].becomes) && lines[0][1].name === 'School' && /^always allowed/.test(lines[0][1].becomes), lines[0]);
check('A name with a space is the same name', lines[1].length === 1 && !/not there/.test(lines[1][0].was + lines[1][0].becomes) && lines[2].length === 0, lines[1]);

// Looking at the other PCs from a page with times on it, and staying or going.
await page.evaluate(() => { for (const p of Object.values(live)) { p.data.now.settings = 1; p.data.rules = { ...p.data.rules, format: 1, changed: {} }; } });
await page.click('[data-key=tab-times]');
await page.click('[data-key=group-games]');
await page.click('[data-key=pcs]');
await box.locator('.close').click();
await page.click('[data-key=days-weekend]');
check('The page still works after looking at the PCs', await page.locator('[data-key=days-weekend][aria-pressed=true]').count() === 1);
await page.click('[data-key=from0-more]');
await page.click('[data-key=pcs]');
await box.locator('.pick button:not(.on)').click();
check('Another PC isn’t shown before a change is given up', /Leave without saving/.test(await words()), await words());
await box.locator('.close').click();
await page.click('[data-key=from0-more]');
check('Staying keeps it', /At weekends/.test(await page.locator('.sum').innerText()) && await page.locator('[data-key=save]').count() === 1);
const shown = await page.locator('[data-key=pcs]').innerText();
await page.click('[data-key=pcs]');
await box.locator('.pick button:not(.on)').click();
await box.locator('button', { hasText: 'Leave' }).click();
await page.waitForSelector('[data-key=more-time]');
check('Leaving goes to the other PC', await page.locator('[data-key=pcs]').innerText() !== shown, shown);

await browser.close();
server.close();
console.log(bad ? `${bad} failed` : 'All passed');
process.exit(bad ? 1 : 0);
