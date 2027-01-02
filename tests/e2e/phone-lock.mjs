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
/** The switch for the PC PIN is in Settings. The rest is on Home. */
const pinSwitch = async () => { await page.click('[data-key=tab-settings]'); await page.click('[data-key=pins]'); await page.click('[data-key=pin-off]'); };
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
  await row('lock-pc', 'Lock the PC');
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
  await pinSwitch();
  await page.click('text=Turn it off');
  s = await until(s => s.pinOff);
  await page.click('[data-key=tab-home]');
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
  await pinSwitch();
  await typePin();
  s = await until(s => !s.pinOff);
  check('The phone turns the PIN back on', !s.pinOff);
  check('The PIN works, and the wrong ones did not count', (await ask({ command: 'verifyPin', pin: PIN })).ok);

  await page.click('[data-key=tab-home]');

  // A pause ends when a parent locks, or turns the PIN off
  for (const [key, words, sure, done] of [['lock-pc', 'Lock the PC', '', s => s.parentLock], ['pin-off', 'Turn off the PC PIN', 'Turn it off', s => s.pinOff]]) {
    check('Paused', (await ask({ command: 'maintenance', minutes: 5, pin: PIN })).ok && !!(await status()).maintenanceUntil);
    if (sure) await pinSwitch(); else await row(key, words);
    if (sure) await page.click(`text=${sure}`);
    s = await until(done);
    check(`"${words}" ends a pause`, !!done(s) && !s.maintenanceUntil);
    if (key === 'lock-pc') { await row('unlock-pc', 'Unlock the PC'); await typePin(); await until(s => !s.parentLock); }
  }

  // Rules from another PC. The phone app's own code sends them, for a second PC that is made up.
  const shared = await page.evaluate(async other => {
    const { loadPcs, poll, send } = await import('./link.js');
    const { pack } = await import('./rules.js');
    const pc = (await loadPcs())[0], out = {};
    const until = async test => { for (let i = 0; i < 40; i++) { await poll(pc); if (test()) return true; await new Promise(r => setTimeout(r, 500)); } return false; };
    const told = async command => { const id = await send(pc, command); let result; await until(() => result = pc.data.now.results.find(r => r.id === id)); return result; };
    const set = 'S'.repeat(22);
    out.start = await told({ do: 'shareRules', set, pcs: [{ id: other, name: 'LAPTOP' }] });
    out.sent = await until(() => pc.data.rules?.set === set);
    const { parts, prints } = pc.data.rules;
    const groups = parts.groups.map(g => g.id === 'games' ? { ...g, dailyLimitMinutes: 45 } : g);
    const use = async (change, saw) => told({ do: 'useRules', set, newRules: await pack(change), saw });
    out.old = await use({ groups, notice: 20 }, { groups: prints.groups, notice: 'old' });
    out.used = await use({ groups, notice: 20 }, { groups: prints.groups, notice: prints.notice });
    return out;
  }, 'L'.repeat(22));
  check('This PC can have the same rules as another', shared.start?.ok && shared.sent, JSON.stringify(shared));
  check('A yes from before a newer change changes nothing', shared.old?.ok === false, JSON.stringify(shared));
  s = await status();
  check('Rules from another PC are used', shared.used?.ok && s.groups.find(g => g.id === 'games')?.dailyLimitMinutes === 45 && s.sharedWith?.[0] === 'LAPTOP', JSON.stringify(shared));
  await pinSwitch(); // The check above left it off.
  await typePin();
  await until(s => !s.pinOff);
  check('Sharing cannot be stopped without the PIN', !(await ask({ command: 'stopSharing' })).ok && (await status()).sharedWith?.length === 1);
  check('The PIN stops it, and the rules stay', (await ask({ command: 'stopSharing', pin: PIN })).ok && !(await status()).sharedWith?.length && (await status()).groups.find(g => g.id === 'games')?.dailyLimitMinutes === 45);
} catch (e) {
  check('The checks ran to the end', false, `${e.message}\n${(await page.innerText('body').catch(() => '')).slice(0, 600)}`);
}
await browser.close();
try { console.log(execSync('query session').toString()); } catch { /* It says 1 when it works too. */ }
console.log(failed ? `${failed} failed` : 'All phone lock checks passed.');
process.exit(failed ? 1 : 0);
