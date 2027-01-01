// The app itself in an emulator, against the PC's own code (tools/FakePc) behind a real relay. ios/Tests/pc.sh starts those.
//   node android/Tests/app.mjs <app-debug.apk> <folder of pc.sh> [folder for pictures] [app-release.apk]     Needs adb and playwright-core.
import { execFileSync } from 'node:child_process';
import { sign } from 'node:crypto';
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const { _android } = createRequire(import.meta.url)('playwright-core');
const [apk, pc, pictures, released] = process.argv.slice(2);
const APP = 'uk.focuscollie.app';
const RELAY = 'http://10.0.2.2:8090/api/relay.php';
const adb = (...args) => execFileSync('adb', args, { encoding: 'utf8', maxBuffer: 1e8, timeout: 90_000 });
const shell = command => adb('shell', command);
const sleep = ms => new Promise(done => setTimeout(done, ms));
let bad = 0;
const check = (name, ok, more = '') => { if (!ok) bad++; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : `: ${more}`}`); return ok; };
const until = async (act, seconds = 20) => {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(500)) { const found = await act(); if (found) return found; }
  return null;
};
const picture = async name => {
  if (!pictures) return;
  await sleep(700);
  writeFileSync(join(pictures, `${name}.png`), execFileSync('adb', ['exec-out', 'screencap', '-p'], { maxBuffer: 1e8 }));
};

/** What Android itself shows, such as its own questions and the list of alerts. */
const screen = () => { try { return shell('uiautomator dump /sdcard/ui.xml > /dev/null; cat /sdcard/ui.xml'); } catch { return ''; } };
async function tapOn(words, seconds = 20) {
  return tapNode(n => words.test(/ text="([^"]*)"/.exec(n)?.[1] ?? '') || words.test(/ content-desc="([^"]*)"/.exec(n)?.[1] ?? ''), seconds);
}
async function tapNode(test, seconds = 20, which = 0) {
  const place = await until(() => [...screen().matchAll(/<node [^>]*>/g)].map(m => m[0]).filter(test).map(n => /bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"/.exec(n)?.slice(1).map(Number)).filter(Boolean)[which], seconds);
  if (!place) return false;
  shell(`input tap ${(place[0] + place[2]) >> 1} ${(place[1] + place[3]) >> 1}`);
  return true;
}

const version = Number(shell('getprop ro.build.version.sdk'));
console.log(`Android ${shell('getprop ro.build.version.release').trim()}, ${/versionName=(\S+)/.exec(shell('dumpsys package com.google.android.webview'))?.[1]}`);
adb('install', '-r', apk);
shell('settings put global hide_error_dialogs 1'); // Read when a setting such as dark mode changes.
shell('cmd uimode night yes; cmd uimode night no');
// About a minute after an emulator's first start, Google Play services starts itself again, and Android then closes every app that uses
// a part of it, as this one does for fonts (Android's own page viewer asks for them). So that is waited for.
if (version >= 33) {
  const google = () => shell('pidof com.google.android.gms.persistent || true').trim();
  const first = await until(google, 60);
  const again = await until(() => { const now = google(); return now && now !== first; }, 100);
  console.log(`     Google Play services ${again ? 'started again' : 'didn’t start again'}`);
  await sleep(3000);
}
const start = (more = '') => shell(`am start -W -n ${APP}/.MainActivity --es relay ${RELAY} ${more}`);

let device, page;
async function look() {
  device ??= (await _android.devices())[0];
  // Not the one from before the app was stopped, which can be listed for a moment longer.
  const view = await until(() => device.webViews().find(v => v.pkg() === APP && v.pid() === Number(shell(`pidof ${APP} || true`))), 60);
  if (!view) throw new Error('The app shows no page');
  page = await view.page();
  page.setDefaultTimeout(15_000);
  page.on('pageerror', e => check('No error on the page', false, e.message));
}
const has = async (name, words, seconds = 15) => check(name, await page.getByText(words).first().waitFor({ timeout: seconds * 1000 }).then(() => true, () => false), await page.locator('body').innerText());
const press = name => page.getByRole('button', { name, exact: true }).first().click();
const tab = name => page.click(`[data-key=tab-${name}]`);
/** On a slow computer Android's own home screen can stop answering, and the box that says so would get the Back. */
async function clearBox() {
  const box = /Application Not Responding: (\S+?)[\s}]/.exec(shell('dumpsys window | grep mCurrentFocus || true'))?.[1];
  if (box && box !== APP) { console.log(`     ${box} wasn’t answering, so its box is closed`); await tapOn(/^Wait$/, 5); await sleep(700); }
}
const back = async () => { await clearBox(); shell('input keyevent KEYCODE_BACK'); await sleep(700); };
const inFront = () => shell('dumpsys activity activities').match(/(topResumedActivity|mResumedActivity|ResumedActivity)[:=].*/)?.[0].includes(APP);
async function stopAndStart() {
  shell(`am force-stop ${APP}`);
  await sleep(1000);
  start();
  await look();
}

/** Why Android says it closed the app, and what else it was doing then. */
function why() {
  const said = shell(`dumpsys activity exit-info ${APP} | grep -E 'timestamp|reason|description' | head -n 12; logcat -d -v time ActivityManager:I ActivityTaskManager:I PackageManager:I WebViewUpdater:V WebViewUpdateService:V Process:I lmkd:I Zygote:I DEBUG:V '*:S' | tail -n 45`);
  console.log(said.split('\n').map(line => `     ${line.slice(0, 260)}`).join('\n'));
}

async function lookRound() {
  await has('It says what FocusCollie is', 'Hello, and welcome', 60);
  await picture('1-slide');
  for (const words of ['Your phone and their PC', 'Can I have a bit longer?', 'Let’s start with the PC']) { await press('Next'); await has('The next slide shows', words); }
  await press('Connect to your child’s PC');
  await has('It says how to connect', 'Connect to your child’s PC');
  await picture('1-welcome');
  await press('Look round with a made-up PC');
  await page.fill('[name=a]', '1234');
  await page.fill('[name=b]', '1234');
  await picture('2-pin');
  await press('Save PIN');
  await has('The PC is made up', 'This PC is made up');
  await picture('3-home');
  await tab('requests');
  await has('A request is waiting', 'Sam asked for 30 min of Minecraft');
  await picture('4-request');
  await tab('apps');
  await has('Apps show', 'Audacity');
  await picture('5-apps');
  await page.click('[data-key=app-app7]');
  await back();
  check('Android’s Back closes what is open', !await page.locator('dialog[open]').count() && inFront());
  await back();
  await has('and then goes to Home', 'This PC is made up');
  await back();
  check('and then leaves the app', !inFront());
  start();
  await tab('websites');
  await has('Websites show', 'Wikipedia');
  await picture('6-websites');
  await tab('settings');
  await picture('7-settings');
  await stopAndStart();
  await has('It is locked when it opens again', 'FocusCollie is locked', 60);
  await picture('8-locked');
  await page.fill('#lock input', '1234');
  await press('Unlock');
  await has('The phone PIN opens it', 'This PC is made up');
  await press('Stop looking round');
  await has('Looking round can be stopped', 'Connect to your child’s PC');
}

/** Opens, unlocks, and is still there a moment later. */
async function openAgain() {
  for (let time = 1; time <= 6; time++) {
    await stopAndStart();
    await page.fill('#lock input', '2468');
    await press('Unlock');
    await page.locator('#lock').waitFor({ state: 'detached' });
    await sleep(2500);
    if (!check(`It opens and stays open, time ${time}`, inFront() && !page.isClosed())) { why(); await picture(`closed-${time}`); }
  }
}

/** The same rules on several PCs. The second PC is made up. The page's own code sends them, through the app and the relay. */
async function rules() {
  const said = await page.evaluate(async () => {
    const { loadPcs, poll, savePc, send } = await import('./link.js');
    const { pack } = await import('./rules.js');
    const pc = (await loadPcs())[0], set = 'S'.repeat(22), out = {};
    // The app's own page asks for news as well, and what it was given isn't given again, so this looks at what the app keeps.
    const until = async test => { for (let i = 0; i < 40; i++) { await poll(pc); const { data, v } = (await loadPcs())[0]; Object.assign(pc, { data, v }); if (test()) return true; await new Promise(r => setTimeout(r, 500)); } return false; };
    const told = async command => { const id = await send(pc, command); let result; await until(() => result = pc.data.now.results.find(r => r.id === id)); return result; };
    out.start = await told({ do: 'shareRules', set, pcs: [{ id: 'L'.repeat(22), name: 'LAPTOP' }] });
    out.sent = await until(() => pc.data.rules?.set === set);
    const old = pc.v.rules;
    out.used = await told({ do: 'useRules', set, newRules: await pack({ notice: 20 }), saw: { notice: pc.data.rules.prints.notice } });
    out.newer = await until(() => pc.v.rules > old && pc.data.rules.parts.notice === 20);
    out.long = await told({ do: 'useRules', set, newRules: 'x'.repeat(9000), saw: { notice: '' } }); // The relay takes one this long only for rules.
    pc.queued = { v: pc.v.rules, until: Date.now() + 3600_000, parts: { notice: 15 } };
    await savePc(pc);
    return { ...out, v: pc.v.rules };
  });
  const all = JSON.stringify(said);
  check('A PC can have the same rules as another', said.start?.ok && said.sent, all);
  check('and gets new ones from the phone', said.used?.ok && said.newer, all);
  check('Long rules reach the PC, which refuses what it can’t read', said.long?.ok === false, all);
  await stopAndStart();
  const kept = () => page.evaluate(async () => { const [pc] = await (await import('./link.js')).loadPcs(); return { queued: pc.queued, v: pc.v.rules }; });
  const after = await kept();
  check('Rules waiting for a PC are still there when it opens again', after.queued?.parts.notice === 15 && after.queued.v === said.v && after.v === said.v, JSON.stringify([after, said.v]));
  await page.evaluate(async () => { const link = await import('./link.js'); const [pc] = await link.loadPcs(); delete pc.queued; await link.savePc(pc); });
  check('and can be taken away', !(await kept()).queued);
  await page.fill('#lock input', '2468');
  await press('Unlock');
}

async function camera() {
  await press('Scan the code');
  check('Android asks about the camera', await tapOn(/^(While using the app|Allow only while using the app)$/i));
  check('and the picture from the camera shows', await until(() => page.evaluate(() => document.querySelector('video.camera')?.videoWidth > 0 && !document.querySelector('video.camera').paused)), await page.locator('body').innerText());
  await picture('9-scan');
  await back();
  await has('Back closes the scanner', 'Connect to your child’s PC');
}

async function connect() {
  const code = readFileSync(join(pc, 'code'), 'utf8').trim();
  shell(`am start -W -n ${APP}/.MainActivity -a android.intent.action.VIEW -d 'https://focusguard.uk/app/${code}'`); // As the phone's camera app does.
  await has('A code from the camera app asks for a name', 'Name this phone');
  await page.fill('[name=a]', '2468');
  await page.fill('[name=b]', '2468');
  await picture('10-name');
  await press('Connect');
  await has('It connects to the PC', /Connected to/, 40);
  await picture('11-connected');
  if (await page.getByRole('button', { name: 'Not now' }).count()) await press('Not now');
  await tab('home');
  await page.click('[data-key=homework]');
  await has('Homework mode starts on the PC', 'Homework mode until', 40);
  await picture('12-real-pc');
  await stopAndStart();
  await page.fill('#lock input', '2468');
  await press('Unlock');
  await has('The keys are still there when it opens again', 'Only always-allowed apps work');
  await page.click('[data-key=end]');
  await has('and the PC goes back to its rules', 'Normal rules', 40);
}

/**
 * Asks Google whether it knows this phone's address yet, with an empty alert, which the app ignores. A new emulator's address
 * can take a while to be known everywhere. Until then Google calls it gone, and the PC has to try again (PhoneLink.cs). Only for the log.
 */
async function known(address) {
  const { vapid_private: key, vapid_public: name } = JSON.parse(execFileSync('php', ['-r', 'echo json_encode(require $argv[1]);', join(pc, 'relay/config.php')], { encoding: 'utf8' }));
  const part = value => Buffer.from(JSON.stringify(value)).toString('base64url');
  const note = `${part({ typ: 'JWT', alg: 'ES256' })}.${part({ aud: 'https://fcm.googleapis.com', exp: Math.floor(Date.now() / 1000) + 3600, sub: 'mailto:hello@focusguard.uk' })}`;
  const signed = `${note}.${sign('sha256', Buffer.from(note), { key, dsaEncoding: 'ieee-p1363' }).toString('base64url')}`;
  const began = Date.now();
  const said = [];
  await until(async () => {
    const answer = await fetch(address, { method: 'POST', headers: { TTL: '0', Authorization: `vapid t=${signed}, k=${name}` } });
    said.push(`${Math.round((Date.now() - began) / 1000)}s: ${answer.status}${answer.ok ? '' : ` ${(await answer.text()).replace(/\s+/g, ' ').slice(0, 120)}`}`);
    return answer.ok;
  }, 60);
  console.log(`     Google about the new address: ${said.join(', ')}`);
}

/** Through Google's real push service, from the pretend PC to the emulator. */
async function alerts() {
  await tab('settings');
  await page.click('[data-key=alerts]');
  if (version >= 33) check('Android asks about alerts', await tapOn(/^Allow$/));
  if (!await has('Alerts can be turned on', 'Alerts are on.', 60)) { console.log(adb('logcat', '-d', '-s', 'FocusCollie').slice(-3000)); return; }
  const google = known(await page.evaluate(() => localStorage.endpoint)).catch(e => console.log(`     Google couldn’t be asked: ${e.message}`));
  shell('input keyevent KEYCODE_HOME');
  appendFileSync(join(pc, 'ask'), '{"command":"askForTime","ruleId":"minecraft","minutes":30}\n');
  await google;
  const shown = await until(() => /NotificationRecord\([^\n]*uk\.focuscollie\.app/.test(shell('dumpsys notification --noredact')), 60);
  if (!check('An alert from the PC arrives through Google', shown, 'none in a minute')) { console.log(adb('logcat', '-d', '-s', 'FocusCollie').slice(-3000)); return; }
  shell('cmd statusbar expand-notifications');
  check('and says what the child asked for', await until(() => /Minecraft/.test(screen())), screen().replaceAll(/<node[^>]* text="([^"]*)"[^>]*>/g, '$1 ').slice(0, 800));
  await picture('13-alert');
  await tapOn(/Minecraft/);
  await has('Tapping it opens the request', /asked for 30 min of Minecraft/);
  await picture('14-opened');
}

async function fingerprint() {
  shell('locksettings set-pin 1111');
  shell('am start -a android.settings.FINGERPRINT_ENROLL');
  await sleep(3000);
  if (/PIN/i.test(screen())) { shell('input text 1111'); shell('input keyevent ENTER'); await sleep(2500); }
  for (let i = 0; i < 4 && await tapOn(/^(More|I agree|Agree|Next|Start|Continue)$/i, 5); i++) await sleep(1500);
  for (let i = 0; i < 25 && !/(Fingerprint added|added)/i.test(screen()); i++) { adb('emu', 'finger', 'touch', '1'); await sleep(400); adb('emu', 'finger', 'remove'); await sleep(400); }
  if (!/added/i.test(screen())) { console.log('     This emulator’s fingerprint couldn’t be set up, so that isn’t tried:', screen().replaceAll(/<node[^>]* text="([^"]*)"[^>]*>/g, '$1 ').slice(0, 600)); await picture('no-fingerprint'); return; }
  await tapOn(/^Done$/i, 5);
  await stopAndStart();
  await page.fill('#lock input', '2468');
  await press('Unlock');
  await tab('settings');
  await page.click('[data-key=face]');
  await page.fill('dialog input', '2468');
  await press('Next');
  await has('It says what opens it', 'not the phone’s own PIN or pattern');
  await picture('15-turn-on-fingerprint');
  await press('Turn on');
  await sleep(2500);
  await picture('16-fingerprint');
  adb('emu', 'finger', 'touch', '1'); await sleep(500); adb('emu', 'finger', 'remove');
  check('A fingerprint can be turned on', await until(() => page.evaluate(() => document.querySelector('[data-key=face]')?.getAttribute('aria-checked') === 'true' || /Turned on/.test(document.body.innerText))));
  await stopAndStart();
  await sleep(4000);
  await picture('17-fingerprint-opens');
  adb('emu', 'finger', 'touch', '1'); await sleep(500); adb('emu', 'finger', 'remove');
  check('A fingerprint opens the app', await until(() => page.evaluate(() => !document.getElementById('lock'))), await page.locator('body').innerText());
}

/** What was kept can't be opened, as when the phone's Keystore fails. The app must not take that for a new phone and forget the PIN. */
async function unreadable() {
  const files = shell(`run-as ${APP} ls no_backup/safe`).split(/\s+/).filter(name => name === 'app.lock' || name.startsWith('pc.'));
  check('The PIN and the keys are where this expects them', files.length === 2, files.join(' '));
  for (const file of files) {
    const what = file === 'app.lock' ? 'the phone PIN' : 'a PC’s keys';
    shell(`am force-stop ${APP}`);
    shell(`run-as ${APP} sh -c 'cp no_backup/safe/${file} cache/kept; echo damaged-damaged-damaged > no_backup/safe/${file}'`);
    await stopAndStart();
    await has(`If ${what} can’t be read, it says so`, 'FocusCollie didn’t open', 30);
    check('and offers nothing else', !await page.getByText(/Choose a phone PIN|Connect to your child/).count());
    shell(`am force-stop ${APP}`);
    shell(`run-as ${APP} sh -c 'cp cache/kept no_backup/safe/${file}; rm cache/kept'`);
    await stopAndStart();
    await has('Once it can be read again, the app is as it was', 'FocusCollie is locked', 30);
  }
  await page.fill('#lock input', '2468');
  await press('Unlock');
  await has('and the phone PIN still opens it', 'Sam’s PC');
}

async function disconnect() {
  await tab('settings');
  await page.locator('button', { hasText: 'Disconnect from' }).click();
  await page.locator('dialog button', { hasText: /^Disconnect$/ }).click();
  await has('It can be disconnected', 'Connect to your child’s PC', 40);
  check('and keeps nothing about the PC', !shell(`run-as ${APP} find no_backup -type f`).includes('pcs/') , shell(`run-as ${APP} find no_backup -type f`));
}

/** The app as it goes to Google Play. Its page can't be reached from here, so this uses what is on the screen. */
async function release() {
  adb('uninstall', APP);
  adb('install', released);
  shell(`am start -W -n ${APP}/.MainActivity`);
  check('Release: it opens', await tapOn(/^Skip$/, 60), screen().slice(-1500));
  check('Release: the slides can be skipped', await tapOn(/^Look round with a made-up PC$/, 20), screen().slice(-1500));
  for (const field of [0, 1]) {
    await tapNode(n => n.includes('class="android.widget.EditText"'), 20, field);
    await sleep(1500);
    shell('input text 1234');
    await sleep(1000);
  }
  shell('input keyevent KEYCODE_ENTER');
  await tapOn(/^Just use the PIN$/, 10); // Asked where a fingerprint is set up on the phone, as the part before this does.
  check('Release: a PIN can be chosen, and every part answers', await until(() => /This PC is made up/.test(screen())), screen().replaceAll(/<node[^>]* text="([^"]*)"[^>]*>/g, '$1 ').slice(0, 800));
  await picture('18-release');
  shell(`am force-stop ${APP}`);
  shell(`am start -W -n ${APP}/.MainActivity`);
  check('Release: it is locked when it opens again', await until(() => /FocusCollie is locked/.test(screen()), 60));
}

start();
const old = await until(() => /needs a newer Android System WebView/.test(screen()), version < 33 ? 30 : 1);
if (old) {
  check('A phone that can’t show the page says what to do', true);
  await picture('old-phone');
} else {
  await look();
  for (const part of [lookRound, camera, connect, openAgain, rules, alerts, fingerprint, unreadable, disconnect]) {
    try { await part(); }
    catch (e) {
      check(part.name, false, e.message.slice(0, 1500));
      why();
      await picture(`failed-${part.name}`);
      if (!inFront()) { start(); await look().catch(() => {}); } // So one fault doesn't take the rest with it.
    }
  }
  await device.close();
  if (released) try { await release(); } catch (e) { check('Release', false, e.message.slice(0, 1500)); }
}
const crashes = adb('logcat', '-d', '-b', 'crash');
check('The app never crashed', !crashes.includes(APP), crashes.slice(-3000));
const stuck = adb('logcat', '-d', '-s', 'ActivityManager').match(new RegExp(`ANR in ${APP}.*`))?.[0];
check('and never stopped answering', !stuck, stuck);
process.exit(bad ? 1 : 0);
