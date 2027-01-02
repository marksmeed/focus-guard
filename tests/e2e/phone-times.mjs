// Changes a PC's times and limits from the phone app, and reads the PC's own settings file after each one.
// The PC is tools/FakePc (the service's own code), and everything goes through the real relay, sealed.
// RELAY=http://localhost:8080/api/relay.php node tests/e2e/phone-times.mjs [folder for pictures]     Needs playwright, .NET and relay.php with its database.
import { spawn } from 'node:child_process';
import { createServer } from 'node:http';
import { mkdtempSync, readFileSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { extname, join } from 'node:path';
import { createInterface } from 'node:readline';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const root = new URL('../..', import.meta.url).pathname, pictures = process.argv[2];
const RELAY = process.env.RELAY ?? 'http://localhost:8080/api/relay.php';
const TYPES = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json' };
const server = createServer(async (req, res) => {
  const path = new URL(req.url, 'http://x').pathname;
  try {
    if (path === '/api/relay.php') {
      const parts = [];
      for await (const part of req) parts.push(part);
      const answer = await fetch(RELAY, { method: 'POST', headers: { 'Content-Type': 'application/json', ...(req.headers.authorization && { Authorization: req.headers.authorization }) }, body: Buffer.concat(parts) });
      res.writeHead(answer.status, { 'Content-Type': 'application/json' }).end(Buffer.from(await answer.arrayBuffer()));
      return;
    }
    const file = path.replace(/^\/app\//, '') || 'index.html';
    res.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream' }).end(await readFile(join(root, 'phone', file)));
  } catch { res.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, done));
const home = `http://localhost:${server.address().port}/app/`;

const folder = mkdtempSync(join(tmpdir(), 'fake-pc-'));
const fake = spawn('dotnet', ['run', '--project', join(root, 'tools/FakePc'), '--', folder], { env: { ...process.env, FOCUSGUARD_RELAY: RELAY, FOCUSGUARD_APP: home }, stdio: ['pipe', 'pipe', 'ignore'] });
const answers = [];
createInterface({ input: fake.stdout }).on('line', l => { if (l.startsWith('> ')) answers.shift()?.(JSON.parse(l.slice(2))); });
const ask = request => new Promise(done => { answers.push(done); fake.stdin.write(`${JSON.stringify(request)}\n`); });
const config = () => JSON.parse(readFileSync(join(folder, 'config.json'), 'utf8').replace(/^\uFEFF/, ''));

let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const page = await (await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, serviceWorkers: 'block' })).newPage();
page.setDefaultTimeout(20_000);
page.on('pageerror', e => check('No error in the phone app', false, e.message));
page.on('console', m => { if (/Content Security Policy/.test(m.text())) check('Nothing the page’s own rules refuse', false, m.text()); });
const picture = async name => { if (pictures) { await page.waitForTimeout(400); await page.screenshot({ path: join(pictures, `${name}.png`) }); } };
const tap = key => page.click(`[data-key="${key}"]`);
const box = page.locator('dialog[open].sheet');
const pin = async () => { const field = box.locator('input[name=now]'); if (await field.waitFor({ timeout: 700 }).then(() => true, () => false)) { await field.fill('5678'); await box.locator('.primary').click(); } };
const said = words => page.locator('#toast', { hasText: words }).waitFor();
/** The settings file, once it says this. */
async function until(test) {
  for (let i = 0; i < 60; i++) { try { const c = config(); if (test(c)) return c; } catch { /* Half written, or not that far yet. */ } await new Promise(done => setTimeout(done, 250)); }
  return config();
}
const group = (c, id) => c.groups.find(g => g.id === id);

try {
  const { phoneOffer } = await ask({ command: 'pairPhone', pin: '1234' });
  await page.goto(phoneOffer.link);
  await page.fill('input[name=name]', 'Mum’s phone');
  await page.fill('input[name=a]', '5678');
  await page.fill('input[name=b]', '5678');
  await page.click('button.primary');
  for (let i = 0; i < 60 && !await page.locator('[data-key=tab-times]').count(); i++) {
    for (const words of ['Not now', 'Just use the PIN', 'Skip']) if (await page.locator(`text=${words}`).count()) await page.click(`text=${words}`);
    await page.waitForTimeout(300);
  }
  const before = config();

  // A group: later on school days, and a limit.
  await tap('tab-times');
  await tap('group-games');
  await tap('from0-more');
  if (!await page.locator('[data-key=most-more]').count()) await tap('limit');
  await tap('most-more');
  check('It says what the choices come to', /On school days .* can play games from .* at most\./.test(await page.locator('.sum').innerText()), await page.locator('.sum').innerText());
  await picture('times-group');
  check('Nothing changes before it is saved', JSON.stringify(config().groups) === JSON.stringify(before.groups));
  await tap('save');
  await pin();
  await said('Games times saved.');
  let c = await until(c => group(c, 'games').dailyLimitMinutes === 105);
  const was = group(before, 'games'), is = group(c, 'games');
  const monday = g => g.schedule.filter(w => w.days.some(d => d === 1 || d === 'Monday')).map(w => w.start).join();
  check('The PC has the new time and limit', is.dailyLimitMinutes === 105 && monday(is) !== monday(was), [was, is]);
  check('The other groups are as they were', JSON.stringify(c.groups.filter(g => g.id !== 'games')) === JSON.stringify(before.groups.filter(g => g.id !== 'games')));
  await page.waitForSelector('[data-key=group-games]');
  check('The Times page shows it', (await page.locator('[data-key=group-games]').innerText()).includes('1 hour 45 minutes'), await page.locator('[data-key=group-games]').innerText());

  // Leaving with something changed.
  await tap('group-videos');
  await tap('from0-more');
  await tap('tab-home');
  check('Leaving asks first', /Leave without saving/.test(await box.innerText()), await box.innerText());
  await box.locator('.primary, .danger', { hasText: 'Leave' }).first().click();
  await page.waitForSelector('[data-key=more-time]');

  // A group of the parent's own.
  await tap('tab-times');
  await tap('new-group');
  await box.locator('input').fill('Games');
  await box.locator('.primary').click();
  check('Two groups can’t have the same name', /already a group/.test(await box.innerText()));
  await box.locator('input').fill('Drawing');
  await box.locator('.primary').click();
  await tap('save');
  await pin();
  await said('Drawing times saved.');
  c = await until(c => group(c, 'drawing'));
  check('A new group reaches the PC', group(c, 'drawing')?.schedule.length === 2, c.groups);

  // Homework, with something that works during it.
  await tap('homework-times');
  if (await page.locator('[data-key=homework-on][aria-checked=false]').count()) await tap('homework-on');
  await tap('works-drawing');
  await tap('save');
  await pin();
  await said('Homework times saved.');
  c = await until(c => group(c, 'drawing').allowInHomework === true);
  check('Homework times, and what works then', c.homework?.on === true && group(c, 'drawing').allowInHomework === true, [c.homework, group(c, 'drawing')]);

  // Rewards need a website first.
  await tap('rewards');
  await tap('rewards-on');
  await tap('save');
  await said('Choose at least one website');
  await tap('add-revision');
  await box.locator('input[name=site]').fill('https://www.bbc.co.uk/bitesize/');
  await box.locator('.primary').click();
  await tap('save');
  await pin();
  await said('Rewards saved.');
  c = await until(c => c.rewards?.on);
  check('Rewards reach the PC', c.rewards?.sites.join() === 'bbc.co.uk/bitesize' && c.rewards.groupId === 'games', c.rewards);

  // Holidays.
  await tap('holidays');
  await tap('add-holiday');
  const day = ahead => new Date(Date.now() + ahead * 86_400_000).toISOString().slice(0, 10);
  await box.locator('input[type=date]').nth(0).fill(day(10));
  await box.locator('input[type=date]').nth(1).fill(day(14));
  await box.locator('input:not([type=date])').first().fill('Half-term');
  await box.locator('.primary').click();
  await pin();
  c = await until(c => JSON.stringify(c).includes('Half-term'));
  check('A holiday reaches the PC', JSON.stringify(c).includes('Half-term') && JSON.stringify(c).includes(day(14)));
  await page.locator('main', { hasText: 'Half-term' }).waitFor();
  await picture('times-holidays');
  await tap('back');

  // When the PC can be used, and a limit for one website.
  await tap('hours');
  await tap('hours-on');
  await tap('save');
  await pin();
  for (let i = 0; i < 12 && !await page.locator('[data-key=new-group]').count(); i++) { const yes = page.locator('dialog[open] button', { hasText: 'Turn on' }); if (await yes.count()) await yes.click(); await pin(); }
  c = await until(c => c.pcHours?.on);
  check('The times for the PC reach it', c.pcHours?.on === true, c.pcHours);
  await page.waitForSelector('[data-key=limits]');
  await tap('limits');
  await tap('add-limit');
  await box.locator('input[name=site]').fill('youtube.com');
  await box.locator('.primary').click();
  await box.locator('[data-key=w-more]').click();
  await box.locator('[data-key=save-limit]').click();
  await pin();
  c = await until(c => c.siteLimits?.length);
  check('A limit for one website, longer at weekends', c.siteLimits?.[0]?.site === 'youtube.com' && c.siteLimits[0].dailyLimitMinutes === 60 && c.siteLimits[0].weekendLimitMinutes === 75, c.siteLimits);

  // Settings.
  await tap('tab-settings');
  await tap('notice');
  await tap('notice-20');
  await said('20 minutes before');
  c = await until(c => c.closingNotice === 20);
  check('The warning before closing', c.closingNotice === 20, c.closingNotice);
  await tap('unsorted');
  const sorts = config().autoSortApps;
  await tap('auto-sort');
  await pin();
  await box.locator('.primary').click({ timeout: 700 }).catch(() => {});
  check('Sorting new apps can be changed', (await until(c => c.autoSortApps !== sorts)).autoSortApps !== sorts, sorts);
  await tap('back');
  await tap('browsing');
  const safe = config().safeSearchOn;
  await tap('safeSearch');
  await pin();
  await box.locator('.primary').click({ timeout: 700 }).catch(() => {});
  check('Safe search can be changed', (await until(c => c.safeSearchOn !== safe)).safeSearchOn !== safe, safe);

  // A change made at the PC while the phone has the page open: the older copy mustn't replace it.
  await tap('tab-times');
  await page.waitForSelector('[data-key=group-videos]');
  await tap('group-videos');
  await tap('from0-more');
  const videos = { ...(await ask({ command: 'status' })).status.groups.find(g => g.id === 'videos'), dailyLimitMinutes: 33 };
  const saved = await ask({ command: 'saveGroup', pin: '1234', appGroup: videos });
  check('The PC’s own change is made', group(config(), 'videos').dailyLimitMinutes === 33, saved);
  await tap('save');
  await pin();
  await said('were changed on');
  check('A change made at the PC meanwhile isn’t lost', group(config(), 'videos').dailyLimitMinutes === 33, group(config(), 'videos'));
  check('And the page starts again from it', (await page.locator('[data-key=group-videos]').innerText()).includes('33 minutes'), await page.locator('[data-key=group-videos]').innerText());
  await tap('group-videos');
  await tap('from0-more');
  await tap('save');
  await pin();
  await said('Videos times saved.');

  // Time for a whole group.
  await page.click('[data-key=tab-home]');
  await tap('more-time');
  await tap('give-group:videos');
  await picture('times-give');
  await tap('go');
  await said('Videos allowed until');
  const { status } = await ask({ command: 'status' });
  check('All videos can be given time at once', JSON.stringify(status).includes('group:videos'), status.overrides ?? status.unlocks);
} catch (e) {
  check('The checks ran to the end', false, `${e.message}\n${(await page.innerText('body').catch(() => '')).slice(0, 900)}`);
  await picture('times-failed');
}
await browser.close();
server.close();
fake.stdin.end();
console.log(bad ? `${bad} failed` : 'All passed');
setTimeout(() => process.exit(bad ? 1 : 0), 1000);
