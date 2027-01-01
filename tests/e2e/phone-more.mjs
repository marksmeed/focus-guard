// Gives more time to what is allowed already, in the phone app, and checks when the PC would end it.
// node tests/e2e/phone-more.mjs [folder for pictures]     Needs playwright.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const folder = new URL('../../phone', import.meta.url).pathname;
const pictures = process.argv[2];
const TYPES = { '.js': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };

/** Stands in for the PCs. Like PipeServer.StartOverride, minutes count from now, or from the end of what a waiting request still has open. */
const FAKE = `
window.sent = [];
export async function loadAlerts() { return []; }
export async function poll(pc) { pc.seenAt = Date.now(); pc.clock = window.ahead ?? 0; if (window.quiet) return []; return ['now']; }
export async function send(pc, command) {
  sent.push({ pc: pc.id, ...command });
  const id = String(sent.length), now = { ...pc.data.now, results: [{ id, ok: true }] };
  if (command.do === 'startOverride') {
    const at = Date.now() + (window.ahead ?? 0), open = Date.parse(now.requests.find(r => r.rule === command.rule)?.openUntil ?? 0), midnight = new Date(at).setHours(24, 0, 0, 0);
    const from = open > at && command.minutes <= 240 && at + (command.minutes + 1) * 60000 < midnight ? open : at;
    const until = new Date(from + command.minutes * 60000).toISOString();
    if (command.kind === 'FreeTime') Object.assign(now, { mode: 'FreeTime', until });
    else now.unlocks = [...now.unlocks.filter(u => u.rule !== command.rule), { rule: command.rule, name: now.unlocks.find(u => u.rule === command.rule)?.name ?? command.rule, until }];
    now.requests = now.requests.filter(r => r.rule !== command.rule);
  }
  pc.data.now = now;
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
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
const apps = { apps: [], rules: [{ id: 'mine', name: 'Minecraft', kind: 'App' }, { id: 'steam', name: 'Steam', kind: 'App' }, { id: 'site:video.test', name: 'video.test', kind: 'Site' }] };

/** The phone app at this time of day, with what the PC says. "pcs" is how many PCs have it, with the same rules. */
async function open(clock, now, pcs = 1, ahead = 0) {
  const page = await (await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, timezoneId: 'Europe/London', serviceWorkers: 'block' })).newPage();
  page.setDefaultTimeout(8000);
  page.on('pageerror', e => check('No error in the phone app', false, e.message));
  await page.clock.install({ time: new Date(`2027-01-04T${clock}Z`) });
  const all = [...Array(pcs).keys()].map(i => ({ id: `pc${i}`, phone: 'b', token: 'c', n: 0, have: {}, v: {}, data: { apps, activity: { items: [] }, now: {
    pc: `PC-${i}`, child: 'Sam', enabled: true, mode: 'Normal', maxMinutes: 1440, results: [], requests: [], phones: [], groups: [], closedNow: [], unlocks: [], defaultGroup: 'Blocked',
    ...(pcs > 1 && { sharing: { set: 's', pcs: [] } }), ...now, ...(i && now.other),
  } } }));
  await page.addInitScript(ahead => { window.ahead = ahead; }, ahead);
  await page.goto(`http://localhost:${server.address().port}/app/`);
  await page.waitForSelector('text=Connect to your child');
  await page.evaluate(async all => {
    await (await import('./lock.js')).setPhonePin('1234');
    const db = await new Promise(done => { const r = indexedDB.open('focusguard'); r.onsuccess = () => done(r.result); });
    await new Promise(done => { const t = db.transaction('pcs', 'readwrite'); for (const pc of all) t.objectStore('pcs').put(pc); t.oncomplete = done; });
    db.close();
  }, all);
  await page.reload();
  await page.fill('#lock input', '1234');
  await page.click('#lock .primary');
  await page.waitForSelector('nav button');
  const box = page.locator('dialog[open].sheet'), text = async l => (await l.innerText()).replace(/\s+/g, ' ');
  return {
    page, box, status: async () => `${await text(page.locator('.hero'))} ${await page.locator('.status').count() ? await text(page.locator('.status')) : ''}`.trim(), words: () => text(box), give: () => box.locator('[data-key=give]'),
    press: key => page.click(`[data-key="${key}"]`), sent: () => page.evaluate(() => sent),
    status_says: words => page.locator('.hero, .status', { hasText: words }).first().waitFor().then(() => true, () => false),
    picture: async name => { if (pictures) { await page.waitForTimeout(500); await page.screenshot({ path: join(pictures, `${name}.png`) }); } },
  };
}
const until = clock => `2027-01-04T${clock}Z`;

// One app. The seconds differ, so the minutes have to be worked out to end in the minute that the button says.
for (const [clock, ends] of [['15:36:20', '16:00:50'], ['15:36:50', '16:00:05']]) {
  const p = await open(clock, { unlocks: [{ rule: 'mine', name: 'Minecraft', until: until(ends) }] });
  check('Home says how long is left', /Minecraft allowed until 16:00 .*2[34] min left/.test(await p.status()), await p.status());
  await p.picture('more-home');
  await p.press('more');
  check('It starts at 30 minutes more', /More time for Minecraft.*Allowed until 16:00 now/.test(await p.words()) && await p.give().innerText() === 'Allow until 16:30', await p.words());
  check('Nothing is sent before the button is pressed', (await p.sent()).length === 0);
  await p.picture('more-sheet');
  await p.press('more-60');
  check('The button says the new end', await p.give().innerText() === 'Allow until 17:00', await p.words());
  await p.press('give');
  check('It ends when the button said', await p.status_says('Minecraft allowed until 17:00'), [await p.status(), await p.sent()]);
  const [s] = await p.sent();
  check('The PC gets minutes, as from any phone', s.do === 'startOverride' && s.kind === 'UnlockItem' && s.rule === 'mine' && s.minutes === 84 && !('ends' in s), s);
  await p.page.context().close();
}

// The child asked for more of it as well: the PC adds what is left by itself, so it mustn't be counted twice.
let p = await open('15:36:20', { unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:50') }], requests: [{ rule: 'mine', name: 'Minecraft', minutes: 15, at: until('15:35:00'), openUntil: until('16:00:50') }] });
await p.press('more');
await p.press('give');
check('What is left isn’t added twice when the child asked', await p.status_says('Minecraft allowed until 16:30'), [await p.status(), await p.sent()]);
await p.page.context().close();

// The same on a PC with the same rules, where nobody asked.
p = await open('15:36:20', { unlocks: [{ rule: 'site:video.test', name: 'video.test', until: until('16:00:50') }], requests: [{ rule: 'site:video.test', name: 'video.test', minutes: 15, at: until('15:35:00'), openUntil: until('16:00:50') }], other: { requests: [] } }, 2);
await p.press('more');
await p.press('give');
await p.status_says('video.test allowed until 16:30');
await p.page.waitForFunction(() => sent.length === 2);
check('Each PC gets the minutes that end it at the same time', JSON.stringify((await p.sent()).map(s => s.minutes)) === '[30,54]', await p.sent());
await p.page.context().close();

// Or where it is allowed for longer already: that stays.
for (const [name, here, there] of [['A website', { unlocks: [{ rule: 'site:video.test', name: 'video.test', until: until('16:00:00') }] }, { unlocks: [{ rule: 'site:video.test', name: 'video.test', until: until('18:00:00') }] }],
  ['Everything', { mode: 'FreeTime', until: until('16:00:00') }, { mode: 'FreeTime', until: until('18:00:00') }]]) {
  p = await open('15:36:20', { ...here, other: there }, 2);
  await p.press('more');
  await p.press('give');
  await p.status_says('until 16:30').then(ok => ok || p.status_says('Ends at 16:30'));
  await p.page.locator('#toast', { hasText: 'allowed until 16:30' }).waitFor().catch(() => {});
  const sent = await p.sent(), toast = await p.page.locator('#toast').innerText();
  check(`${name} isn’t made shorter on another PC with the same rules`, sent.length === 1 && sent[0].pc === 'pc0' && !/too/.test(toast), [sent, toast]);
  await p.page.context().close();
}

// The rules keep it open past the new end, and the child asked: the PC adds to that, so as little as possible is sent.
p = await open('15:36:20', { unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:50') }], requests: [{ rule: 'mine', name: 'Minecraft', minutes: 15, at: until('15:35:00'), openUntil: until('17:00:00') }] });
await p.press('more');
await p.press('give');
await p.status_says('Minecraft allowed until 17:01');
check('Nothing much is added to what is open for longer', (await p.sent())[0].minutes === 1, await p.sent());
await p.page.context().close();

// A phone whose clock is 3 minutes fast.
p = await open('15:39:20', { unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:50') }] }, 1, -180_000);
check('The time left goes by the PC’s clock', await p.status_says(/2[45] min left/), await p.status());
await p.press('more');
await p.press('give');
check('And so does the new end', await p.status_says('Minecraft allowed until 16:30') && (await p.sent())[0].minutes === 54, [await p.status(), await p.sent()]);
await p.page.context().close();

// Several, with the account.
p = await open('15:36:00', { pcHours: { rule: '*pc*', allowed: true }, unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:00') }, { rule: '*pc*', name: 'Time on the account', until: until('16:30:00') }] });
check('Each has its own line and button', /2 things have extra time.*Minecraft until 16:00, 24 min left More time Sam’s account until 16:30, 54 min left More time End all now/.test(await p.status()), await p.status());
await p.picture('more-several');
await p.press('more-*pc*');
check('The account can be given more', /^More time on Sam’s account/.test(await p.words()), await p.words());
await p.press('more-15');
await p.press('give');
check('And only that changes', await p.status_says('until 16:45') && /Minecraft until 16:00/.test(await p.status()), await p.status());
await p.page.evaluate(() => { window.quiet = true; });
await p.page.clock.fastForward('05:00');
check('The minutes left go down without news from the PC', await p.status_says('19 min left'), await p.status());
await p.page.context().close();

// From the list of everything that can be unlocked.
p = await open('15:36:00', { unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:00') }] });
await p.press('more-time');
check('Give more time starts with what is allowed already', /For what\? M Minecraft Allowed until 16:00 More time/.test(await p.words()), await p.words());
await p.press('unlock');
check('The list says what is allowed already', /Minecraft Allowed until 16:00 More time/.test(await p.words()), await p.words());
await p.picture('more-list');
await p.box.locator('.pick button', { hasText: 'Minecraft' }).click();
check('And gives it more, not a shorter time', await p.give().innerText() === 'Allow until 16:30', await p.words());
await p.page.context().close();

// Everything. Late enough to pass midnight, which mustn't make it shorter.
p = await open('23:20:00', { mode: 'FreeTime', until: until('23:50:00') });
await p.picture('more-everything');
await p.page.clock.fastForward('10:00'); // So that the PIN wasn't typed just now.
await p.press('free');
check('Allow everything gives more when it is on', /More time for everything.*Until midnight/.test(await p.words()) && await p.give().innerText() === 'Allow until 00:20', await p.words());
await p.press('give');
check('Everything needs the phone PIN', /Allow everything for longer\?.*until 00:20/.test(await p.words()) && (await p.sent()).length === 0, await p.words());
await p.box.locator('input').first().fill('1234');
await p.box.locator('.primary').click();
check('And goes past midnight', await p.status_says('Ends tomorrow at 00:20'), [await p.status(), await p.sent()]);
await p.page.context().close();
p = await open('15:30:00', { unlocks: [{ rule: 'mine', name: 'Minecraft', until: '2027-01-05T00:00:30Z' }] });
await p.press('more');
check('Already until midnight, so that isn’t offered again', !/Until midnight/.test(await p.words()) && await p.give().innerText() === 'Allow until 00:30', await p.words());
await p.page.context().close();

// Nothing to extend.
for (const [name, now] of [['the PC is locked', { parentLock: { on: true, at: until('15:00:00') }, unlocks: [{ rule: 'mine', name: 'Minecraft', until: until('16:00:00') }] }], ['it is homework mode', { mode: 'HomeworkMode', until: until('16:00:00') }], ['blocking is off', { enabled: false }]]) {
  p = await open('15:36:00', now);
  check(`No button while ${name}`, await p.page.locator('[data-key=more]').count() === 0, await p.status());
  await p.page.context().close();
}

await browser.close();
server.close();
process.exitCode = bad ? 1 : 0;
