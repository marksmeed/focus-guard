// Opens the page inside the Android app in Chromium, with a stand-in for the app itself.
//   node android/Tests/page.mjs [folder for pictures]     Needs playwright. app.mjs does the rest, in an emulator.
import { execFileSync } from 'node:child_process';
import { mkdtempSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { extname, join } from 'node:path';

const { chromium } = createRequire(import.meta.url)(process.env.CI ? 'playwright-core' : 'playwright');
const pictures = process.argv[2];
const web = mkdtempSync(join(tmpdir(), 'collie-page-'));
execFileSync(process.execPath, [new URL('../build-web.mjs', import.meta.url).pathname, web]);

const TYPES = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2' };
const server = createServer(async (req, res) => {
  const file = new URL(req.url, 'http://x').pathname.slice(1) || 'index.html';
  try { res.writeHead(200, { 'Content-Type': TYPES[extname(file)] }).end(await readFile(join(web, file))); }
  catch { res.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, done));

const browser = await chromium.launch({ channel: process.env.CI ? 'chrome' : undefined });
const page = await (await browser.newContext({ viewport: { width: 412, height: 880 }, deviceScaleFactor: 2 })).newPage();
page.setDefaultTimeout(5000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error on the page', false, e.message));
page.on('console', m => { if (m.type() === 'error') check('Nothing in the console', false, m.text()); });
await page.addInitScript(() => {
  const kept = JSON.parse(localStorage.kept ?? '{}');
  const face = { can: true, on: false, changed: !!localStorage.faceChanged };
  window.asked = [];
  window.alertsAnswer = 'denied';
  const does = {
    pcs: () => window.pc ? [structuredClone(pc)] : [], alerts: () => [], get: ({ id }) => kept[id] ?? null, put: ({ item }) => { kept[item.id] = item; localStorage.kept = JSON.stringify(kept); },
    delete: ({ id }) => { delete kept[id]; localStorage.kept = JSON.stringify(kept); },
    face: () => ({ ...face }), faceOn: () => face.on = true, faceOff: () => { face.on = false; face.changed = false; delete localStorage.faceChanged; }, faceCheck: () => false,
    poll: () => ({ changed: { rules: {} }, v: { rules: 7 }, clock: 0, seenAt: 0, lineWorks: false }), keep: ({ queued }) => { pc.queued = queued ?? undefined; },
    askAlerts: () => alertsAnswer, alertAddress: ({ make }) => make ? { endpoint: 'https://fcm.googleapis.com/fcm/send/ab', p256dh: 'BAAA', auth: 'AAAA' } : null,
  };
  window.android = {
    start: () => JSON.stringify({ alerts: 'default' }),
    ask(id, text) {
      const { op, ...args } = JSON.parse(text);
      asked.push(op);
      setTimeout(() => nativeAnswer(id, { ok: does[op]?.(args) ?? null }));
    },
  };
});
const picture = async name => { if (pictures) { await page.waitForTimeout(400); await page.screenshot({ path: join(pictures, `${name}.png`) }); } };
const has = async (name, words) => check(name, await page.getByText(words).first().waitFor().then(() => true, () => false), await page.locator('body').innerText());
const press = name => page.getByRole('button', { name, exact: true }).first().click();
const back = () => page.evaluate(() => nativeBack());

await page.goto(`http://localhost:${server.address().port}/`);
await has('It says what FocusCollie is', 'Hello, and welcome');
check('Back leaves the app from the first one', !await back());
await press('Next');
await has('and that it has two parts', 'Your phone and their PC');
check('The phone’s Back shows the one before', await back());
await has('which is the first', 'Hello, and welcome');
await press('Next');
await press('Next');
await has('and how requests work', 'Can I have a bit longer?');
await press('Back');
await has('Back shows the one before', 'Your phone and their PC');
await press('Next');
await press('Next');
await has('and where to get the program for the PC', 'Go to focuscollie.uk');
check('The slides ask for nothing', await page.evaluate(() => !asked.some(op => /alert(s|Address)$/i.test(op) && op !== 'alerts')), await page.evaluate(() => asked));
await press('Connect to your child’s PC');
await has('It says how to connect', 'Connect to your child’s PC');
await page.reload();
await has('The slides show once', 'Connect to your child’s PC');
check('Back leaves the app from there', !await back());
await press('Scan the code');
await has('The scanner is the page’s own', 'Use a photo of the code');
check('Back closes it', await back());
await has('and the first page is there again', 'Connect to your child’s PC');
await press('Look round with a made-up PC');
await page.fill('[name=a]', '1234');
await page.fill('[name=b]', '1234');
await press('Save PIN');
await has('A fingerprint is offered', 'Unlock with fingerprint or face?');
await has('It says that the phone’s own PIN doesn’t open it', 'not the phone’s own PIN or pattern');
await picture('fingerprint');
await press('Just use the PIN');
await has('It says that the PC is made up', 'This PC is made up');
check('Back leaves the app from Home', !await back());
await page.click('nav >> text=Apps');
await page.click('[data-key=app-app7]');
check('Back closes what is open', await back() && !await page.locator('dialog[open]').count());
check('then goes to Home', await back());
await has('which shows', 'This PC is made up');
await page.click('[data-key=week]');
check('Back leaves the week', await back());
await has('for Home', 'This PC is made up');
await page.click('nav >> text=Settings');
await page.click('[data-key=alerts]');
await has('It says where alerts are turned on, if they aren’t allowed', 'notifications for FocusCollie in your phone’s settings');
await page.evaluate(() => { alertsAnswer = 'granted'; });
await page.click('[data-key=alerts]');
await has('Alerts can be turned on', 'Alerts are on.');
await page.click('nav >> text=Home');
check('Nothing on any page is about an iPhone', await page.evaluate(async () => {
  for (const tab of ['requests', 'apps', 'websites', 'settings', 'home']) {
    document.querySelector(`[data-key=tab-${tab}]`).click();
    if (/iPhone|Face ID|Safari/.test(document.body.innerText)) return false;
  }
  return true;
}));
await page.evaluate(() => nativeGo('#requests/made-up'));
await has('A tapped alert opens its page', 'Sam asked for 30 min of Minecraft');
await page.locator('.request .primary').first().click();
await page.click('nav >> text=Home');
await press('Give more time');
await has('More time can be given', 'More time for Minecraft');
await picture('more-time');
check('Back closes that too', await back() && !await page.locator('dialog[open]').count());

await page.evaluate(() => { localStorage.faceChanged = 'yes'; });
await page.reload();
await has('It is locked when it opens again', 'FocusCollie is locked');
check('Back leaves the app from there too', !await back());
await page.fill('#lock input', '1234');
await page.click('#lock .primary');
await has('A new fingerprint on the phone is noticed', 'A fingerprint or face was added or removed on this phone');

const news = await page.evaluate(async () => {
  window.pc = { id: 'x'.repeat(22), phone: 'p', data: {}, v: {} };
  const link = await import('./link.js');
  const [pc] = await link.loadPcs();
  const changed = await link.poll(pc);
  pc.queued = { v: pc.v.rules, until: 5, parts: { notice: 5 } };
  await link.savePc(pc);
  const waiting = (await link.loadPcs())[0].queued;
  delete pc.queued;
  await link.savePc(pc);
  return { changed, v: pc.v, waiting, after: (await link.loadPcs())[0].queued };
});
check('Rules waiting for a PC that is off are kept, then forgotten', news.changed.join() === 'rules' && news.v.rules === 7 && news.waiting?.v === 7 && news.waiting.parts.notice === 5 && !news.after, news);

await browser.close();
server.close();
process.exit(bad ? 1 : 0);
