// Part of phone-lock.ps1: the phone app in Chrome on one side, the PC's pipe on the other.
import net from 'node:net';
import { execSync } from 'node:child_process';
import { chromium } from 'playwright-core';

const PIN = '4821', PHONE_PIN = '5678';
let failed = 0;
const check = (name, ok, more = '') => { console.log(ok ? 'PASS ' : 'FAIL ', name, ok ? '' : more); if (!ok) failed++; };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

/** One request to the PC, as the tray sends it. */
const ask = request => new Promise((resolve, reject) => {
  let text = '';
  const pipe = net.connect('\\\\.\\pipe\\FocusGuard', () => pipe.write(`${JSON.stringify(request)}\n`));
  pipe.setTimeout(10000, () => pipe.destroy(new Error('no answer from the PC')));
  pipe.on('data', d => { text += d; if (text.includes('\n')) { pipe.end(); resolve(JSON.parse(text.slice(0, text.indexOf('\n')))); } });
  pipe.on('error', reject);
});
const status = async () => (await ask({ command: 'status' })).status;
async function until(test, seconds = 25) {
  const end = Date.now() + seconds * 1000;
  for (;;) { const s = await status(); if (test(s) || Date.now() > end) return s; await wait(300); }
}
const locked = async since => (await ask({ command: 'activity', pin: PIN })).activity?.some(a => a.kind === 'Locked' && new Date(a.at) >= since);

const offer = await ask({ command: 'pairPhone', pin: PIN });
check('The PC gives a code for the phone', offer.ok, offer.error);
if (offer.ok && !offer.phoneOffer.link.startsWith('http://localhost:')) { console.log('FAIL  The PC uses the real website, not the one in this test'); process.exit(1); }
const browser = await chromium.launch({ channel: 'chrome' });
const page = await (await browser.newContext({ viewport: { width: 390, height: 844 } })).newPage();
page.setDefaultTimeout(30000);
page.on('pageerror', e => check('No error in the phone app', false, e.message));
const typePin = async () => { await wait(700); const box = page.locator('input[name=now]'); if (await box.count()) { await box.fill(PHONE_PIN); await page.click('form button.primary'); } };
const row = (key, words) => page.click(`button[data-key=${key}]:has-text("${words}")`);
try {
  await page.goto(offer.phoneOffer.link);
  await page.fill('input[name=name]', "Mark's phone");
  await page.fill('input[name=a]', PHONE_PIN);
  await page.fill('input[name=b]', PHONE_PIN);
  await page.click('button.primary');
  // Connecting takes longer on a slow PC, so its questions are answered as they come, until the first page is there.
  for (let i = 0; i < 60 && !await page.locator('button[data-key=lock-pc]').count(); i++) {
    for (const words of ['Not now', 'Just use the PIN', 'Skip']) if (await page.locator(`text=${words}`).count()) await page.click(`text=${words}`);
    await wait(500);
  }

  // Locking
  const before = new Date(Date.now() - 1000);
  await row('lock-pc', 'Lock the PC now');
  let s = await until(s => s.parentLock);
  check('One tap on the phone locks it', !!s.parentLock && !s.pcAllowed);
  for (let i = 0; i < 20 && !await locked(before); i++) await wait(500);
  check('Windows really locked the session', await locked(before));

  // An end time
  await row('end-1h', 'In 1 hour');
  await typePin();
  s = await until(s => s.parentLock?.until);
  const ends = new Date(s.parentLock?.until);
  check('The phone sets when the lock ends', Math.abs(ends - Date.now() - 3600_000) < 90_000 && ends.getSeconds() === 0, s.parentLock?.until);
  check('The PC says when it opens', s.pcOpensAt && new Date(s.pcOpensAt).getTime() === ends.getTime(), s.pcOpensAt);
  // The phone hears of it a moment after the PC does. Until then it still shows the old choice, and pressing that does nothing.
  await page.waitForSelector('button[data-key=end-1h][aria-pressed=true]');
  await row('end-me', 'When I unlock it');
  s = await until(s => !s.parentLock?.until);
  check('The phone takes the end time off, and it stays locked', !!s.parentLock && !s.parentLock.until && !s.pcAllowed);

  // The PIN
  await row('pin-off', 'Turn off the PC PIN');
  await page.click('text=Turn it off');
  s = await until(s => s.pinOff);
  check('The phone turns the PIN off', s.pinOff);
  for (const pin of ['0001', '0002', '0003', '0004', '0005', '0006', PIN]) {
    const answer = await ask({ command: 'verifyPin', pin });
    check(`PIN ${pin === PIN ? 'that is right' : 'that is wrong'} refused`, !answer.ok && /turned off/.test(answer.error), answer.error);
  }
  check('The PIN does not unlock the account', !(await ask({ command: 'setParentLock', enabled: false, pin: PIN })).ok && !!(await status()).parentLock);
  check('The PIN does not pause FocusGuard', !(await ask({ command: 'maintenance', minutes: 5, pin: PIN })).ok && !(await status()).maintenanceUntil);
  check('The PC cannot turn the PIN on by itself', !(await ask({ command: 'setPinAtPc', enabled: true, pin: PIN })).ok && (await status()).pinOff);

  // Undoing both
  await row('unlock-pc', 'Unlock the PC');
  await typePin();
  s = await until(s => !s.parentLock);
  check('The phone unlocks it', !s.parentLock && s.pcAllowed);
  await row('pin-off', 'PC PIN turned off');
  await typePin();
  s = await until(s => !s.pinOff);
  check('The phone turns the PIN back on', !s.pinOff);
  check('The PIN works, and the wrong ones did not count', (await ask({ command: 'verifyPin', pin: PIN })).ok);

  // A pause ends when a parent locks, or turns the PIN off
  for (const [key, words, sure, done] of [['lock-pc', 'Lock the PC now', '', s => s.parentLock], ['pin-off', 'Turn off the PC PIN', 'Turn it off', s => s.pinOff]]) {
    check('Paused', (await ask({ command: 'maintenance', minutes: 5, pin: PIN })).ok && !!(await status()).maintenanceUntil);
    await row(key, words);
    if (sure) await page.click(`text=${sure}`);
    s = await until(done);
    check(`"${words}" ends a pause`, !!done(s) && !s.maintenanceUntil);
    if (key === 'lock-pc') { await row('unlock-pc', 'Unlock the PC'); await typePin(); await until(s => !s.parentLock); }
  }
} catch (e) {
  check('The checks ran to the end', false, `${e.message}\n${(await page.innerText('body').catch(() => '')).slice(0, 600)}`);
}
await browser.close();
try { console.log(execSync('query session').toString()); } catch { /* It says 1 when it works too. */ }
console.log(failed ? `${failed} failed` : 'All phone lock checks passed.');
process.exit(failed ? 1 : 0);
