// Opens the page inside the iPhone app in Chromium, with a stand-in for the app itself, and looks round with the made-up PC.
//   node ios/Tests/page.mjs [folder for pictures]     Needs playwright.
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
const page = await (await browser.newContext({ viewport: { width: 393, height: 852 }, deviceScaleFactor: 2 })).newPage();
page.setDefaultTimeout(5000);
let bad = 0;
const check = (name, ok, more) => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${JSON.stringify(more)}`}`); };
page.on('pageerror', e => check('No error on the page', false, e.message));
page.on('console', m => { if (m.type() === 'error') check('Nothing in the console', false, m.text()); });
await page.addInitScript(() => {
  window.nativeStart = { alerts: 'default' };
  const kept = JSON.parse(localStorage.kept ?? '{}');
  const face = { can: true, on: false, changed: false };
  window.asked = [];
  window.scanned = null;
  const does = {
    pcs: () => window.pc ? [structuredClone(pc)] : [], alerts: () => [], get: ({ id }) => kept[id], put: ({ item }) => { kept[item.id] = item; localStorage.kept = JSON.stringify(kept); },
    delete: ({ id }) => { delete kept[id]; localStorage.kept = JSON.stringify(kept); },
    face: () => ({ ...face }), faceOn: () => face.on = true, faceOff: () => { face.on = false; }, faceCheck: () => false, scan: () => window.scanned,
    poll: () => ({ changed: window.polled ? {} : { rules: {} }, v: { rules: 7 }, clock: 0, seenAt: 0, lineWorks: false }), keep: ({ queued }) => { pc.queued = queued ?? undefined; },
    askAlerts: () => 'granted', alertAddress: ({ make }) => make ? { endpoint: 'https://api.push.apple.com/3/device/ab', p256dh: 'BAAA', auth: 'AAAA' } : null,
  };
  window.webkit = { messageHandlers: { native: { postMessage: async ({ op, ...args }) => { asked.push(op); return { ok: does[op]?.(args) }; } } } };
});
const picture = async name => { if (pictures) { await page.waitForTimeout(400); await page.screenshot({ path: join(pictures, `${name}.png`) }); } };
const has = async (name, words) => check(name, await page.getByText(words).first().waitFor().then(() => true, () => false), await page.locator('body').innerText());
const press = name => page.getByRole('button', { name, exact: true }).first().click();

await page.goto(`http://localhost:${server.address().port}/`);
await has('It says what FocusCollie is', 'Hello, and welcome');
await picture('slide');
await press('Next');
await has('and that it has two parts', 'Your phone and their PC');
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
await picture('welcome');
await page.evaluate(() => { scanned = 'https://example.com/'; });
await press('Scan the code');
await has('Another code is refused', 'That isn’t a FocusCollie code');
await page.evaluate(() => { scanned = `https://focusguard.uk/app/#2.${'a'.repeat(22)}.b`; });
await press('Scan the code');
await has('A newer code says to update the app', 'This code needs a newer version');
await press('Look round with a made-up PC');
await page.fill('[name=a]', '1234');
await page.fill('[name=b]', '1234');
await press('Save PIN');
await has('Face ID is offered', 'Unlock with Face ID or Touch ID?');
await has('It says that the passcode doesn’t open it', 'not the passcode');
await picture('face');
await press('Just use the PIN');
await has('It says that the PC is made up', 'This PC is made up');
await picture('home');
await page.click('[data-key=homework]');
await has('Homework mode starts', 'Homework mode until');
await page.click('[data-key=end]');
await has('and ends', 'Normal rules');
await page.click('[data-key=free]');
await has('Everything can be allowed', 'Everything allowed');
const until = () => page.locator('.status').innerText();
const before = await until();
await press('Give more time');
await page.click('[data-key=give]');
check('and for longer', await page.waitForFunction(was => { const now = document.querySelector('.status')?.innerText; return now && now !== was && /Everything allowed/.test(now); }, before, { timeout: 5000 }).then(() => true, () => false));
await picture('more');
await page.click('[data-key=end]');
await has('and ends too', 'Normal rules');
await page.click('[data-key=lock-pc]');
await has('The PC locks', 'has been locked since');
await page.click('[data-key=unlock-pc]');
await has('and unlocks', 'Normal rules');
await page.click('nav >> text=Requests');
await has('A request is waiting', 'Sam asked for 30 min of Minecraft');
await picture('requests');
await page.locator('.request .primary').first().click();
await has('It can be answered', /Minecraft allowed until/);
await page.click('nav >> text=Apps');
await page.click('[data-key=app-app7]');
await page.click('dialog >> text=Always allowed');
await has('An app can be moved', 'Audacity: always allowed');
await picture('apps');
await page.click('nav >> text=Websites');
await page.fill('[data-key=find]', 'example.com');
await page.click('[data-key=add-site]');
await page.click('dialog >> text=Blocked');
await has('A website can be added', 'example.com: blocked');
await page.fill('[data-key=find]', '');
await picture('websites');
await page.click('nav >> text=Settings');
await page.click('[data-key=alerts]');
await has('Alerts can be turned on', 'Alerts are on.');
check('through the app', await page.evaluate(() => asked.includes('askAlerts') && asked.includes('alertAddress')));
await has('The privacy page is linked', 'How FocusCollie treats your privacy');
await press('How FocusCollie works');
await has('The slides can be seen again', 'Hello, and welcome');
check('without naming another make of phone', !/android|google play/i.test(await readFile(join(web, 'slides.js'), 'utf8')));
await press('Skip');
await has('and go back to Settings', 'How FocusCollie treats your privacy');
await picture('settings');
await page.click('nav >> text=Home');
await page.click('[data-key=week]');
await has('The week shows', 'Sam’s week');
await page.click('[data-key=back]');
await page.click('[data-key=all]');
await has('Activity shows', 'Discord closed');
await page.evaluate(() => nativeGo('#requests/made-up'));
await has('A tapped alert opens its page', 'No requests right now');

await page.reload();
await has('It is locked when it opens again', 'FocusCollie is locked');
await page.fill('#lock input', '9999');
await page.click('#lock .primary');
await has('A wrong PIN is refused', 'Wrong PIN');
await page.fill('#lock input', '1234');
await page.click('#lock .primary');
await has('The right one opens it', 'This PC is made up');
await page.click('[data-key=real]');
await has('Looking round can be stopped', 'Connect to your child’s PC');
check('with nothing left behind', await page.evaluate(() => !localStorage.madeUp && !JSON.parse(localStorage.kept).lock));

const code = `#1.${'a'.repeat(22)}.${'b'.repeat(22)}.${'c'.repeat(87)}`;
await page.evaluate(go => nativeGo(go), code);
await has('A code opened by the camera app asks for a name', 'Name this phone and choose a PIN');

const news = await page.evaluate(async () => {
  const same = {}; // As from Swift, where every empty dictionary is the same one.
  window.pc = { id: 'x'.repeat(22), phone: 'p', data: same, v: same };
  const link = await import('./link.js');
  const [pc] = await link.loadPcs();
  const changed = await link.poll(pc);
  window.polled = true;
  await link.poll(pc);
  const kept = typeof pc.data.rules === 'object';
  pc.queued = { v: pc.v.rules, until: 5, parts: { notice: 5 } };
  await link.savePc(pc);
  const waiting = (await link.loadPcs())[0].queued;
  delete pc.queued;
  await link.savePc(pc);
  return { changed, kept, v: pc.v, waiting, after: (await link.loadPcs())[0].queued };
});
check('What a PC sent isn’t mixed up with its version', news.kept, news);
check('Rules waiting for a PC that is off are kept, then forgotten', news.changed.join() === 'rules' && news.v.rules === 7 && news.waiting?.v === 7 && news.waiting.parts.notice === 5 && !news.after, news);

await browser.close();
server.close();
process.exit(bad ? 1 : 0);
