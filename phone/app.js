// The FocusGuard phone app: screens and actions. Pairing and encryption are in link.js.

import { alertKey, decode, encode, forget, leave, loadAlerts, loadPcs, openLine, pair, poll, randomId, readCode, savePc, send } from './link.js';
import { canUseFace, checkFace, checkPhonePin, clearLock, dropOldFace, faceOn, forgetPinTyped, hasLock, loadLock, pinJustTyped, setPhonePin, stopAskingFace, toldFaceGone, turnOffFace, turnOnFace } from './lock.js';
import { canPack, differences, fit, newest, pack, understood } from './rules.js';
import { edited, forgetDraft, group, holidays, homework, hours, limitSheet, limitsPage, rewards, times as timesPage } from './times.js';
export { busy, certain, child, closeSheet, confirm, drawTabs, h, icon, leaving, line, long, lookOfGroup, lower, notReady, now, openRules, pc, pcName, pcTime, saveRules, sheet, show, subpage, sure, switchRow, tell, tile, title, toast };

const OFFLINE_AFTER = 100_000; // the PC checks in at least every 30 seconds while the app is open
const SETTLE = 6000; // how long the PC gets to answer after the app is opened
const RESULT_WAIT = 45_000;
const PREVIEW_WAIT = 45_000; // the PC opens the website first
const REPORT_WAIT = 180_000; // the PC checks who made each program it closed
const OTHERS_EVERY = 30_000; // how often to check a PC that isn't on screen
const ALL_DAY = -1; // until midnight tonight
const DURATIONS = [[15, '15 min'], [30, '30 min'], [60, '1 hour'], [120, '2 hours'], [ALL_DAY, 'Until midnight']];
const LOCK_AFTER = 60_000; // out of sight for this long
const UNLISTED = '*unlisted*';

const { iPhone, installed, look, colours, iconFile } = window.device; // from manifest.js

let pcs = [];
let pc = null;            // the PC on screen
let screen = 'home';
let minutes = 30;
let filter = 'all';
let search = '';
let siteFilter = 'all';
let siteSearch = '';
let reachable = true;     // false when focusguard.uk can't be reached
let installPrompt = null;
let stopCamera = null;
let locked = false;
let openLock = () => {};
let faceDropped = false;
let faceReady = false;    // this phone has Face ID, Touch ID or a fingerprint reader set up
const waiting = new Map(); // command id -> { target, done, until }
const checkedAt = new Map(); // PC id -> when it was last asked for news

// ---------- Small helpers ----------

/** Makes an element. Text always goes in as text, never as HTML. */
function h(tag, props = {}, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k in el && typeof v !== 'string') el[k] = v;
    else el.setAttribute(k, v === true ? '' : v);
  }
  el.append(...children.flat(Infinity).filter(c => c !== null && c !== undefined && c !== false));
  return el;
}

const ICONS = {
  star: 'M12 3.5l2.6 5.4 5.9.8-4.3 4.1 1 5.9-5.2-2.8-5.2 2.8 1-5.9L3.5 9.7l5.9-.8z',
  shield: 'M12 2.5 4 5.5v6c0 5 3.4 9 8 10 4.6-1 8-5 8-10v-6zM8.8 12l2.3 2.3 4.2-4.4',
  home: 'M4 11 12 4l8 7v8.5a.5.5 0 0 1-.5.5H15v-5.5H9V20H4.5a.5.5 0 0 1-.5-.5z',
  bell: 'M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15zM10 20.5a2 2 0 0 0 4 0',
  apps: 'M4.5 4.5h5v5h-5zM14.5 4.5h5v5h-5zM4.5 14.5h5v5h-5zM14.5 14.5h5v5h-5z',
  settings: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 9a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM9 19a2 2 0 1 0 0-4 2 2 0 0 0 0 4z',
  pc: 'M3.5 5h17v11h-17zM9 20h6M12 16v4',
  unlock: 'M6 11h12v9H6zM8.5 11V7.5a3.5 3.5 0 0 1 6.8-1.2',
  book: 'M12 6.5C10 5 7 4.5 3.5 5v13c3.5-.5 6.5 0 8.5 1.5 2-1.5 5-2 8.5-1.5V5C17 4.5 14 5 12 6.5zM12 6.5v13',
  globe: 'M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17zM3.5 12h17M12 3.5c5 5 5 12 0 17M12 3.5c-5 5-5 12 0 17',
  chevron: 'm9 5 7 7-7 7', check: 'm5 12.5 4.5 4.5L19 7.5', clock: 'M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17zM12 7v5l3.5 2',
  phone: 'M7.5 3h9v18h-9zM11 18h2', close: 'M6 6l12 12M18 6 6 18', chat: 'M4 5h16v11h-9l-4 3.5V16H4zM8.5 10.5h7',
  blocked: 'M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17zM6 6l12 12', share: 'M12 14.5V3.5M8.5 6.5 12 3l3.5 3.5M8 10H5.5v10.5h13V10H16',
  add: 'M4 4h16v16H4zM12 8.5v7M8.5 12h7', camera: 'M3.5 7.5H8L9.5 5h5L16 7.5h4.5v11h-17zM12 16a3.3 3.3 0 1 0 0-6.6 3.3 3.3 0 0 0 0 6.6z',
  person: 'M12 11.5a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4.5 20.5c.6-4 3.5-6 7.5-6s6.9 2 7.5 6',
  back: 'm15 5-7 7 7 7', lock: 'M6 11h12v9H6zM8.5 11V7.5a3.5 3.5 0 0 1 7 0V11',
  game: 'M7 8h10a4 4 0 0 1 4 4v2a3 3 0 0 1-5.5 1.5h-7A3 3 0 0 1 3 14v-2a4 4 0 0 1 4-4zM8 10.5v3M6.5 12h3M16 12h.01', play: 'M4 6h16v12H4zM10.5 9.5v5l4-2.5z',
  cal: 'M4.5 6h15v14h-15zM4.5 10.5h15M8.5 3.5v4M15.5 3.5v4', minus: 'M6 12h12', plus: 'M12 6v12M6 12h12', sun: 'M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 3v1.5M12 19.5V21M3 12h1.5M19.5 12H21M5.6 5.6l1.1 1.1M17.3 17.3l1.1 1.1M5.6 18.4l1.1-1.1M17.3 6.7l1.1-1.1',
  help: 'M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17zM9.7 9.5a2.4 2.4 0 1 1 3.3 2.3c-.7.3-1 .8-1 1.7M12 16.5h.01', music: 'M9 17.5V6l10-2v11.5M9 17.5a2.3 2.3 0 1 1-4.6 0 2.3 2.3 0 0 1 4.6 0zM19 15.5a2.3 2.3 0 1 1-4.6 0 2.3 2.3 0 0 1 4.6 0z',
  tool: 'M14.5 6.5a4 4 0 0 1 5-1l-2.7 2.7 1.5 1.5 2.7-2.7a4 4 0 0 1-5.3 5L9 19.5a2.1 2.1 0 0 1-3-3l7.5-6.7a4 4 0 0 1 1-3.3z', pencil: 'M5 19l1-4L16.5 4.5l3 3L9 18z',
  face: 'M4 8V4h4M16 4h4v4M20 16v4h-4M8 20H4v-4M9 9.5v1M15 9.5v1M12 9.5v3.5h-1M9 15.5c1.8 1.3 4.2 1.3 6 0',
};
function icon(name, cls = '') {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('class', `icon ${cls}`);
  svg.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  path.setAttribute('d', ICONS[name]);
  svg.append(path);
  return svg;
}

/** A coloured square with a picture, or with the first letter of a name. */
const tile = (glyph, colour) => h('span', { class: `tile ${colour}`, 'aria-hidden': 'true' }, ICONS[glyph] ? icon(glyph) : glyph);
const LOOKS = { games: ['game', 'purple'], videos: ['play', 'pink'], social: ['chat', 'orange'], chat: ['chat', 'orange'], utilities: ['tool', 'teal'], tools: ['tool', 'teal'], music: ['music', 'blue'] };
const lookOfGroup = g => LOOKS[g?.name.toLowerCase()] ?? LOOKS[g?.id] ?? ['apps', 'teal'];
/** An app or website: as its group, or its first letter. */
const lookOf = x => { const g = x.group === 'Scheduled' && now()?.groups.find(o => o.id === x.groupId); return g ? lookOfGroup(g) : [(x.name.match(/[\p{L}\p{N}]/u)?.[0] ?? '?').toUpperCase(), x.group === 'Always' ? 'teal' : 'grey']; };
/** FocusCollie's own groups in the middle of a sentence. A parent's own name stays as they wrote it. */
const lower = name => Object.hasOwn(LOOKS, name.toLowerCase()) ? name.toLowerCase() : name;
/** A row in a card that opens something. The small text can be several lines. */
const line = (key, picture, name, words, act, end) => h('button', { class: 'line', 'data-key': key, onclick: act }, picture,
  h('span', { class: 'grow' }, h('b', {}, name), [words ?? []].flat().map(w => h('small', {}, w))), end ?? icon('chevron', 'end'));
const switchRow = (key, label, hint, on, act, picture) => h('div', { class: 'line' }, picture, h('div', { class: 'grow', id: `l-${key}` }, h('b', {}, label), h('small', {}, hint)),
  h('button', { class: 'switch', role: 'switch', 'aria-checked': String(!!on), 'aria-labelledby': `l-${key}`, 'data-key': key, onclick: act }));

const time = d => new Date(d).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
const day = d => {
  const date = new Date(d).toDateString();
  if (date === new Date().toDateString()) return 'Today';
  if (date === new Date(Date.now() - 86_400_000).toDateString()) return 'Yesterday';
  return new Date(d).toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' });
};
const long = m => m === ALL_DAY ? 'the rest of today' : m < 60 ? `${m} minute${m === 1 ? '' : 's'}` : [`${Math.floor(m / 60)} hour${m < 120 ? '' : 's'}`, m % 60 && `${m % 60} minutes`].filter(Boolean).join(' ');
// What works in homework mode: always-allowed apps, plus groups the parent allows for homework (same words as the PC).
const homeworkLine = ({ groups = [], homeworkChoices }) => {
  const list = n => n.length === 1 ? n[0] : `${n.slice(0, -1).join(', ')} and ${n[n.length - 1]}`;
  const allowed = groups.filter(g => g.homework).map(g => g.name);
  const closed = groups.filter(g => g.closedInHomework).map(g => g.name);
  const single = homeworkChoices ? ' You’ve set some apps or websites separately on the PC.' : '';
  if (allowed.length === 0 && closed.length === 0) return single ? `Always-allowed apps work.${single}` : 'Only always-allowed apps work.';
  const line = allowed.length === 0 ? 'Always-allowed apps work' : `Always-allowed apps and ${list(allowed)} work`;
  return (closed.length === 0 ? `${line}.` : `${line}, but not ${list(closed)}.`) + single;
};
// Apps on no list are closed: not while learning, when they stay open whatever the setting says.
const unlistedBlocked = () => now()?.defaultGroup === 'Blocked' && !now()?.learning;
const short = m => m < 60 ? `${m} min` : m % 60 ? `${Math.floor(m / 60)}h ${m % 60}m` : `${m / 60}h`;

const now = () => pc?.data.now;
const child = (p = pc) => p?.data.now?.child ?? null;
const pcName = (p = pc) => {
  const name = p?.data.now?.pc;
  if (!child(p)) return name ?? 'PC';
  const whose = `${child(p)}${/s$/i.test(child(p)) ? '’' : '’s'} PC`;
  return pcs.some(other => other !== p && child(other) === child(p)) ? `${whose} (${name})` : whose; // One child can have two.
};
/** What was asked for in one go belongs together: the PC gives those requests exactly the same time. */
const askGroups = (p = pc) => {
  const groups = new Map();
  for (const r of p?.data.now?.requests ?? []) groups.set(r.at, [...(groups.get(r.at) ?? []), r]);
  return [...groups.values()];
};
/** Websites that were looked up, look fine and are blocked: the PC asks whether to allow them. */
const questions = p => p?.data.now?.questions ?? [];
const asks = p => askGroups(p).length + questions(p).length;
const othersAsking = () => pcs.filter(p => p !== pc && asks(p) > 0);
const online = (p = pc) => Date.now() - (p?.seenAt ?? 0) < OFFLINE_AFTER;

const toast = (...args) => say(...args);
let toastTimer;
function say(message, bad = false, keep = bad ? 7000 : 3500) {
  const el = document.getElementById('toast');
  el.textContent = message;
  el.className = bad ? 'show bad' : 'show';
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.className = ''; }, keep);
}

// ---------- Commands ----------

/** The same, and for what PCs with the same rules have in common, tells those as well. */
/** Whether this PC allows it until then or later already. */
const allowsUntil = ({ data: { now } }, { kind, rule, ends }) => kind === 'FreeTime' ? now?.mode === 'FreeTime' && Date.parse(now.until) >= ends
  : !!now?.unlocks?.some(u => u.rule === rule && Date.parse(u.until) >= ends);

async function tell(command, done, target = pc, toast = say) {
  const others = sharers(target);
  const same = others.length ? forAll(command, target) : null;
  const result = await tellOne(command, done, target, toast);
  if (!result || !same) return result;
  const [on, off] = [[], []];
  await Promise.all(others.map(async p => {
    if (!online(p)) await check(p);
    if (same.ends && online(p) && allowsUntil(p, same)) return; // More time here mustn't make it shorter there.
    // One that is off doesn't get it later: free time for this evening isn't for another one.
    (online(p) && await tellOne(same, null, p, () => {}) ? on : off).push(pcName(p));
  }));
  if (!done) return result;
  const words = typeof done === 'function' ? done(target.data.now) : done;
  toast(`${words}${on.length ? ` ${both(on)} too.` : ''}${off.length ? ` Not on ${both(off)}. Set it there as well if you need it.` : ''}`.trim(), false, off.length ? 7000 : 3500);
  return result;
}

const SHARED = ['setSiteLimit', 'removeSiteLimit', 'setWebsites', 'setOtherBrowsers', 'setSiteGroup', 'removeSite', 'setSiteDefault', 'clearOverrides'];
/** The part of a command that is for every PC with the same rules, or null. Apps are different on each PC. */
function forAll(command, target) {
  if (SHARED.includes(command.do) || (command.do === 'setHomeworkItem' && command.site)) return command;
  if (command.do !== 'startOverride') return null;
  if (command.kind !== 'UnlockItem') return command;
  const sites = new Set(target.data.rules?.parts?.websites.sites.map(s => s.id));
  const rules = (command.rules ?? [command.rule]).filter(id => id === ACCOUNT || id.startsWith('site:') || id.startsWith('group:') || sites.has(id));
  return rules.length ? { ...command, rule: rules[0], rules, notRules: undefined } : null;
}

/** Sends a command and waits for the PC's answer. Returns the result, or null when it didn't work (and says why, with toast). */
async function tellOne(command, done, target = pc, toast = say) {
  for (let tries = 0; tries < 4 && !online(target); tries++) { // It may only be that it hasn't been asked lately.
    if (tries) await new Promise(resolve => setTimeout(resolve, 1000));
    if (!pcs.includes(target)) return null;
    await check(target);
  }
  if (!pcs.includes(target)) return null;
  const wasOnline = online(target);
  if (command.ends) { // Each PC needs its own minutes to end at the same time.
    const { ends, ...rest } = command;
    command = { ...rest, minutes: minutesTo(ends, command.rule, target) };
  }
  let id;
  try {
    id = await send(target, command);
  } catch (e) {
    toast(e.code === 'gone' ? 'This phone was removed from the PC.' : e.code === 'too many' ? 'Too many at once. Wait a moment and try again.'
      : e.code === 'timeout' ? 'focusguard.uk was slow to answer, so that may not have been sent. Check before you try again.' : 'Couldn’t send that. Check your connection and try again.', true);
    return null;
  }
  if (!wasOnline) {
    toast(command.do === 'useRules' && command.set ? `${pcName(target)} is off. It gets these rules when it’s next on.` : `${pcName(target)} is offline. This happens if it comes back in the next 10 minutes.`);
    return null;
  }
  toast('Sending…');
  const slow = setTimeout(() => toast('Still sending. It can take half a minute.', false, RESULT_WAIT), 4000);
  const result = await new Promise(resolve => {
    waiting.set(id, { target, done: resolve, until: Date.now() + RESULT_WAIT });
    wake();
  });
  clearTimeout(slow);
  if (!result) toast(`No answer from ${pcName(target)} yet. Check it’s on and online.`, true);
  else if (!result.ok) toast(result.error ?? 'That didn’t work. Try again.', true);
  else if (done) toast(typeof done === 'function' ? done(target.data.now) : done);
  return result?.ok ? result : null;
}

/** Stops a button being pressed twice while its work runs. */
const busy = work => async e => {
  const button = e.currentTarget;
  if (button.disabled) return;
  button.disabled = true;
  button.setAttribute('aria-busy', 'true');
  try { await work(e); }
  finally { button.disabled = false; button.removeAttribute('aria-busy'); }
};

const start = (kind, mins, rule, done) => tell({ do: 'startOverride', kind, minutes: lengthOf(mins), rule }, done);
/** The minutes to ask for. Worked out when it starts, so that "All day" ends at midnight. Older PCs only take 12 hours. */
const lengthOf = mins => mins === ALL_DAY ? Math.max(1, Math.min(now()?.maxMinutes ?? 720, Math.ceil((new Date().setHours(24, 0, 0, 0) - Date.now()) / 60_000))) : mins;
const dayAndTime = d => `${new Date(d).toLocaleDateString('en-GB', { weekday: 'long' })} ${time(d)}`;
const until = mins => endTime(Date.now() + lengthOf(mins) * 60_000);
/** The same when these were asked for: more time for something still open comes after the time it has left, unless it reaches midnight. */
const untilFor = (mins, asks) => lengthOf(mins) > 240 || Date.now() + (lengthOf(mins) + 1) * 60_000 >= new Date().setHours(24, 0, 0, 0) ? until(mins) : endTime(Math.max(Date.now(), ...asks.map(r => r.openUntil ? Date.parse(r.openUntil) : 0)) + lengthOf(mins) * 60_000);
/** The requests waiting for these. */
const asksFor = ids => (now()?.requests ?? []).filter(r => ids.includes(r.rule));
const endTime = d => time(d) === '00:00' ? 'midnight' : time(d);
/** The time on the PC, which is what its times go by: the phone's own clock can be wrong. */
const pcTime = (target = pc) => Date.now() + (target?.clock ?? 0);
const leftOf = d => `${short(Math.max(1, Math.round((new Date(d) - pcTime()) / 60_000)))} left`;
/**
 * The minutes to send so that the PC ends it in the same minute as this. A PC where the child asked for more of something still
 * open adds them to the time that has left (ClosingNotice.ExtraFrom), so there it's only the minutes after that.
 */
function minutesTo(ends, rule, target) {
  const at = pcTime(target), minute = d => Math.floor(d / 60_000), all = Math.max(1, minute(ends) - minute(at));
  const asked = rule && target.data.now?.requests?.find(r => r.rule === rule)?.openUntil, open = asked ? Date.parse(asked) : 0;
  const more = Math.max(1, minute(ends) - minute(open)); // Open until then anyway: as little as possible.
  return open > at && more <= 240 && at + (more + 1) * 60_000 < new Date(at).setHours(24, 0, 0, 0) ? more : all;
}
// "Ends at 17:30.", "Ends at midnight." or "Ends tomorrow at 09:00."
const endsAt = d => {
  const day = new Date(d), tomorrow = new Date();
  tomorrow.setDate(tomorrow.getDate() + 1);
  if (day.toDateString() === new Date().toDateString() || (time(d) === '00:00' && day.toDateString() === tomorrow.toDateString())) return `Ends at ${endTime(d)}.`;
  return day.toDateString() === tomorrow.toDateString() ? `Ends tomorrow at ${time(d)}.` : `Ends on ${day.toLocaleDateString('en-GB', { weekday: 'long' })} at ${time(d)}.`;
};

// ---------- Keeping up to date ----------

let wake = () => {};
const told = new Set(); // PCs that have something new to fetch.
let shownAt = Date.now();
const settling = () => Date.now() - shownAt < SETTLE && !online();

/** The connections that say when to check, one for each PC. Without them the app just checks more often. */
const lines = new Map();
const lineFails = new Map(); // How often it failed in a row, and when to try again.
function closeLines() {
  for (const line of lines.values()) line.close();
  lines.clear();
}
function useLine(target) {
  const address = target.line;
  if (!address || lines.has(target) || document.hidden || locked || !pcs.includes(target) || Date.now() < (lineFails.get(target)?.until ?? 0)) return;
  delete target.line; // Each address is only good for a while.
  const mine = { open: false };
  lines.set(target, mine);
  const look = () => { told.add(target); wake(); };
  const failed = seconds => {
    if (lines.get(target) === mine) lines.delete(target);
    const count = seconds > 60 ? 0 : (lineFails.get(target)?.count ?? 0) + 1;
    lineFails.set(target, { count, until: Date.now() + Math.min(600_000, count ? 7500 * 2 ** count : 2000) });
  };
  try { mine.close = openLine(address, () => { mine.open = true; look(); }, seconds => { failed(seconds); look(); }); }
  catch (e) { console.warn(e); failed(0); }
}

async function follow() {
  for (;;) {
    const news = new Set(told);
    told.clear();
    if (document.hidden || locked) closeLines();
    for (const [target, line] of lines) if (!pcs.includes(target) || target.lineWorks === false) { line.close(); lines.delete(target); }
    if (!document.hidden && !locked) {
      const expecting = new Set([...waiting.values()].map(w => w.target));
      await Promise.all(pcs.filter(p => p === pc || news.has(p) || expecting.has(p) || Date.now() - (checkedAt.get(p.id) ?? 0) >= OTHERS_EVERY).map(check));
      pcs.forEach(useLine);
    }
    for (const [id, w] of waiting) if (Date.now() > w.until) { waiting.delete(id); w.done(null); }
    await new Promise(resolve => {
      wake = resolve;
      if (told.size) resolve();
      setTimeout(resolve, lines.get(pc)?.open ? (waiting.size ? 5000 : 30_000) : waiting.size || settling() ? 1500 : 10_000);
    });
  }
}

/** Fetches what's new from one PC, hands out the results that commands are waiting for, and updates the screen. */
async function check(target) {
  const look = () => `${online()}${settling()}${reachable}${othersAsking().map(p => p.id + asks(p))}`;
  const before = look();
  let changed = [];
  checkedAt.set(target.id, Date.now());
  try {
    changed = await poll(target, lines.has(target));
    if (target === pc) reachable = true;
  } catch (e) {
    if (e.code === 'gone') { await dropped(target); return; }
    if (target === pc) reachable = false;
  }
  for (const r of target.data.now?.results ?? []) {
    waiting.get(r.id)?.done(r);
    waiting.delete(r.id);
  }
  const report = target.data.report;
  if (report?.id) { waiting.get(`report ${report.id}`)?.done(report); waiting.delete(`report ${report.id}`); }
  const preview = target.data.preview;
  if (preview?.id) { waiting.get(`preview ${preview.id}`)?.done(preview); waiting.delete(`preview ${preview.id}`); }
  if (changed.includes('rules') && target.queued && target.queued.v !== target.v.rules) { delete target.queued; await savePc(target); } // It was on, so it has had them.
  if ((target === pc && changed.length) || (changed.includes('rules') && sharers().includes(target)) || before !== look() || (screen === 'home' && leftShown !== leftNow())) refresh();
  if (changed.includes('now')) { badge(); keepAlerts(target); }
}
let hiddenAt = 0;
document.addEventListener('visibilitychange', () => {
  if (document.hidden) { hiddenAt = Date.now(); closeLines(); return; }
  shownAt = Date.now();
  badge();
  readAlerts();
  if (hiddenAt && Math.abs(Date.now() - hiddenAt) > LOCK_AFTER) lockApp();
  wake();
});

function badge() {
  const count = pcs.reduce((n, p) => n + asks(p), 0);
  (count ? navigator.setAppBadge?.(count) : navigator.clearAppBadge?.())?.catch(() => {});
}

async function dropped(target) {
  if (!pcs.includes(target)) return;
  const name = pcName(target);
  pcs = pcs.filter(p => p !== target);
  await forget(target);
  const words = `This phone is no longer connected to ${name}.`;
  for (const [id, w] of waiting) if (w.target === target) { waiting.delete(id); w.done({ ok: false, error: words }); }
  badge();
  if (target === pc) {
    pc = null;
    if (pcs.length) pick(pcs[0]); else { await clearLock(); openLock(); }
    closeSheet();
    show(pc ? 'home' : 'welcome');
  } else refresh();
  toast(words, true);
}

// ---------- Alerts ----------

let alerts = []; // what this phone was sent lately (sw.js keeps them)
let tapped = 0; // when the alert that opened the app arrived, while Activity shows it
async function readAlerts() {
  const before = JSON.stringify(alerts);
  alerts = await loadAlerts().catch(() => alerts);
  if (JSON.stringify(alerts) !== before) refresh();
}
/** A PC that can't be heard from can't note that itself, so the alert about it goes in the list here. */
const wentQuiet = () => alerts.filter(a => a.pc === pc.id && /-(quiet|away)$/.test(a.tag ?? '')).map(a => ({ at: new Date(a.at).toISOString(), kind: 'Quiet', name: a.title, detail: a.body }));
function activityItems() {
  const items = pc.data.activity?.items, quiet = wentQuiet();
  return quiet.length ? [...items ?? [], ...quiet].sort((a, b) => new Date(b.at) - new Date(a.at)) : items;
}
function tappedAlert() {
  const alert = tapped && alerts.find(a => a.at === tapped && a.pc === pc.id);
  if (!alert) return null;
  const about = closedIn(alert);
  return h('section', { class: 'card warn', 'data-key': 'tapped' }, h('h2', {}, alert.title ?? 'FocusCollie'), alert.body && h('p', {}, alert.body),
    about.length > 0 && h('button', { class: 'secondary', 'data-key': 'tapped-allow', onclick: () => allowClosed(about) }, about.length === 1 ? `Allow ${inLine(toUnlock(about[0])?.name ?? about[0].name)}…` : 'Allow some of these…'),
    h('p', { class: 'small-print' }, `Notification from ${day(alert.at) === 'Today' ? 'today' : day(alert.at)} at ${time(alert.at)}`));
}

const canAlert = () => 'PushManager' in window && 'Notification' in window && 'serviceWorker' in navigator;
const alertsOn = () => canAlert() && Notification.permission === 'granted' && localStorage.alerts !== 'off';

async function subscription(renew) {
  const worker = await navigator.serviceWorker.ready;
  const key = decode(await alertKey());
  let sub = await worker.pushManager.getSubscription();
  if (sub && (renew || encode(sub.options.applicationServerKey ?? new ArrayBuffer(0)) !== encode(key))) { await sub.unsubscribe(); sub = null; }
  sub ??= await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
  return { endpoint: sub.endpoint, p256dh: encode(sub.getKey('p256dh')), auth: encode(sub.getKey('auth')) };
}

async function turnOnAlerts() {
  // Asked first: iPhone only shows the question straight after a tap.
  if (await Notification.requestPermission() !== 'granted') {
    toast(iPhone ? 'Alerts are off for this app. Turn them on in Settings, Notifications, then tap this app’s name.' : 'Alerts are blocked. Allow notifications for this site in your browser’s settings.', true);
    return false;
  }
  localStorage.alerts = 'on';
  try {
    const push = await subscription();
    localStorage.endpoint = push.endpoint;
    for (const p of pcs) await tell({ do: 'setPush', push }, 'Alerts are on.', p);
    return true;
  } catch (e) {
    console.warn(e);
    toast('Couldn’t turn on alerts. Try again in a moment.', true);
    return false;
  }
}

async function turnOffAlerts() {
  localStorage.alerts = 'off';
  for (const p of pcs) await tell({ do: 'setPush' }, 'Alerts are off on this phone.', p);
}

/** Browsers sometimes change where alerts go, or drop them. Puts that right quietly when the app is open. */
const checked = new Set();
let keeping = Promise.resolve();
const keepAlerts = target => keeping = keeping.then(() => putAlertsRight(target)); // One at a time: they share one address.
async function putAlertsRight(target) {
  const me = target.data.now?.phones.find(p => p.you);
  if (!me || !alertsOn() || checked.has(target.id)) return;
  checked.add(target.id);
  try {
    const push = await subscription(!me.alerts && !!localStorage.endpoint);
    if (me.alerts && push.endpoint === localStorage.endpoint) return;
    for (const p of pcs) { checked.add(p.id); await send(p, { do: 'setPush', push }); }
    localStorage.endpoint = push.endpoint;
  } catch (e) { console.warn(e); }
}

// ---------- Frame ----------

const root = document.getElementById('app');
const TABS = [['home', 'Home', 'home'], ['requests', 'Requests', 'bell'], ['times', 'Times', 'clock'], ['apps', 'Apps & sites', 'apps'], ['settings', 'Settings', 'settings']];
const LISTS = { apps: drawApps, websites: drawSites };
const SCREENS = { home, requests, apps, websites, settings, activity, week, times: timesPage, group, homework, rewards, holidays, hours, limits: limitsPage,
  working, unsorted, browsing, alerts: alertsPage, phones, pins, help };
/** The tab that each page under it belongs to. */
const UNDER = { activity: 'home', week: 'home', websites: 'apps', group: 'times', homework: 'times', rewards: 'times', holidays: 'times', hours: 'times', limits: 'times',
  working: 'settings', unsorted: 'settings', browsing: 'settings', alerts: 'settings', phones: 'settings', pins: 'settings', help: 'settings' };
/** Pages that hold what a parent is changing, so news from the PC doesn't draw them again. */
const EDITORS = ['group', 'homework', 'rewards', 'hours'];

/** Goes somewhere else, after asking when that would lose a change. */
async function leaving(go) {
  if (EDITORS.includes(screen) && edited() && !await confirm('Leave without saving?', 'What you changed here isn’t saved yet.', 'Leave')) return;
  forgetDraft();
  go();
}

function show(name, focus = true) {
  stopCamera?.();
  if (SCREENS[name] && !hasLock()) { firstPin(name); return; }
  screen = name;
  if (name !== 'activity') tapped = 0;
  if (SCREENS[name]) {
    draw();
    scrollTo(0, 0);
    if (focus) root.querySelector('h1')?.focus();
  } else if (name === 'welcome') welcome();
}

/** Draws again after new information, unless that would interrupt someone typing. */
function refresh() {
  if (!pc || !SCREENS[screen]) return; // No PC: this phone has just been disconnected.
  forgetAnswered();
  const focused = document.activeElement?.dataset.key;
  if (EDITORS.includes(screen)) { drawTabs(); return; }
  if (LISTS[screen] && document.getElementById('list')) { LISTS[screen](); drawTabs(); root.querySelector('header').replaceWith(header()); }
  else draw();
  if (focused) root.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
}

function header() {
  const asking = othersAsking().length > 0;
  return h('header', { class: screen === 'home' ? `top ${heroColour()}` : 'top' }, screen === 'home' && h('span', { class: 'brand' }, 'FocusCollie'),
    pcs.length > 1 && h('button', { class: asking ? 'which-pc asking' : 'which-pc', 'aria-label': `Showing ${pcName()}. ${asking ? 'Requests are waiting on another PC. ' : ''}Choose a PC`, 'data-key': 'pcs', onclick: choosePc }, icon('pc'), pcName(), icon('chevron')));
}

function draw() {
  root.replaceChildren(
    header(),
    h('main', {}, !reachable && note('warn', 'You’re offline, or focusguard.uk can’t be reached. This may be out of date.'), SCREENS[screen]()),
    h('nav', { id: 'tabs', 'aria-label': 'Main' }));
  document.querySelector('meta[name=theme-color]').content = screen === 'home' ? HERO[heroColour()] : '#F1F7F5';
  drawTabs();
}

function drawTabs() {
  const count = asks(pc);
  document.getElementById('tabs').replaceChildren(...TABS.map(([key, label, glyph]) => {
    const on = key === (UNDER[screen] ?? screen);
    return h('button', { class: on ? 'on' : '', 'aria-current': on ? 'page' : null, 'data-key': `tab-${key}`, onclick: () => leaving(() => { const to = key === 'apps' && appsTab === 'websites' ? 'websites' : key; history.replaceState(null, '', `#${to}`); show(to); }) },
      h('span', { class: 'spot' }, icon(glyph), key === 'requests' && count > 0 && h('span', { class: 'count', 'aria-label': `${count} waiting` }, String(count))), label);
  }));
}

/** Requests from the PCs that aren't on screen. */
const elsewhere = () => othersAsking().map(p => h('button', { class: 'ask', 'data-key': `ask-${p.id}`, onclick: () => { pick(p); show('requests'); wake(); } }, icon('chat'),
  h('span', {}, `${asks(p) === 1 ? '1 request' : `${asks(p)} requests`} from ${pcName(p)}`), icon('chevron', 'end')));

const title = text => h('h1', { tabindex: '-1' }, text);
/** The top of a page under a tab. */
const subpage = (from, name, picture) => [h('button', { class: 'link back', 'data-key': 'back', onclick: () => leaving(() => show(from)) }, icon('back'), { home: 'Home', times: 'Times', settings: 'Settings' }[from]),
  picture ? h('div', { class: 'titled' }, picture, title(name)) : title(name)];
const note = (kind, text) => h('p', { class: `note ${kind}` }, text);

// ---------- Home ----------

/** Outside the hours set for the PC, and nobody has allowed more time. */
const pcLocked = s => s.enabled && s.pcHours?.allowed === false;
const opensAt = d => {
  if (day(d) === 'Today') return endTime(d);
  const tomorrow = new Date();
  tomorrow.setDate(tomorrow.getDate() + 1);
  return `${time(d)} ${new Date(d).toDateString() === tomorrow.toDateString() ? 'tomorrow' : `on ${new Date(d).toLocaleDateString('en-GB', { weekday: 'long' })}`}`;
};

/** Learning is over and nothing else is going on, on a PC new enough to be told from here (it then says "early"). */
const canStart = s => s.enabled && s.learning?.finished && 'early' in s.learning && s.mode === 'Normal' && !s.unlocks.length && !pcLocked(s);

// The same words as Learning.MayClose and Learning.ReadyText on the PC.
const mayClose = (choose, others) => !choose ? '' : choose === 1 ? ` 1 ${others ? 'other' : 'app'} may close until you choose what to do with it.`
  : ` ${choose} ${others ? 'others' : 'apps'} may close until you choose what to do with them.`;

function checkedText({ suggestions = 0, unknown = 0, choose = 0 }) {
  const parts = [suggestions && (suggestions === 1 ? '1 suggestion is ready for you to accept' : `${suggestions} suggestions are ready for you to accept`),
    unknown && (unknown === 1 ? '1 app is still unknown' : `${unknown} apps are still unknown`)].filter(Boolean);
  return `We’ve checked the apps on ${pcName()}. ${parts.length ? `${parts.join(', and ')}.` : 'You can start blocking when you’re ready.'}${
    unknown === 0 ? '' : unknown === 1 ? ' That one stays open until you decide.' : ` Those ${unknown} stay open until you decide.`}${mayClose(choose, suggestions + unknown > 0)}`;
}

/** What a parent can give more time: everything, or each app, website and the account. */
const allowedNow = s => s.mode === 'FreeTime' ? [{ kind: 'FreeTime', name: 'Everything', until: s.until }] : s.mode === 'Normal' ? s.unlocks : [];
/** The minutes left on Home, which go down without any news from the PC. */
const leftNow = () => now()?.enabled ? allowedNow(now()).map(u => leftOf(u.until)).join() : '';
let leftShown = '';
const accountName = () => child() ? `${child()}’s account` : 'Your child’s account';

/** More time for what is allowed already. It comes after the time that is left, and the button says when it then ends. */
function moreTime(u) {
  const target = pc, at = pcTime(), most = at + (now().maxMinutes ?? 720) * 60_000, midnight = new Date(at).setHours(24, 0, 0, 0), everything = u.kind === 'FreeTime';
  const from = Math.max(at, Date.parse(u.until));
  const choices = [[15, '+15 min'], [30, '+30 min'], [60, '+1 hour']].map(([m, label]) => [m, label, `${long(m)} more`, from + m * 60_000])
    .concat(from < midnight ? [[ALL_DAY, 'Until midnight', 'Until midnight', midnight]] : []).filter(([, , , ends]) => ends <= most);
  const name = u.rule === ACCOUNT ? accountName() : u.name;
  const heading = u.rule === ACCOUNT ? `More time on ${child() ? name : 'your child’s account'}` : `More time for ${everything ? 'everything' : name}`;
  const allowed = h('p', {}, `Allowed until ${endTime(u.until)} now, with ${leftOf(u.until)}.`);
  if (!choices.length) return sheet(heading, [allowed, h('p', {}, 'That’s the most this PC can allow in one go. You can give more later.')]);
  let [picked] = choices.find(([m]) => m === 30) ?? choices[0];
  const body = h('div', { class: 'allow' });
  const fill = () => {
    const focused = document.activeElement?.dataset?.key, [, , , ends] = choices.find(([m]) => m === picked);
    body.replaceChildren(allowed,
      h('fieldset', { class: 'chips' }, h('legend', {}, 'How much more'), choices.map(([m, label, words]) =>
        h('button', { class: m === picked ? 'chip on' : 'chip', 'aria-pressed': String(m === picked), 'aria-label': words, 'data-key': `more-${m}`, onclick: () => { picked = m; fill(); } }, label))),
      h('button', { class: 'primary', 'data-key': 'give', onclick: busy(async () => {
        closeSheet();
        if (everything ? !await sure('Allow everything for longer?', `${EVERYTHING(target.data.now)} will work on ${both([target, ...sharers(target)].map(p => pcName(p)))} until ${endTime(ends)}.`, 'Allow everything', false)
          : u.rule === UNLISTED && !await sure('Allow anything not on a list?', `Every unsorted app and website will work on ${pcName(target)} until ${endTime(ends)}.`, 'Allow', false)) return;
        await tell({ do: 'startOverride', kind: everything ? 'FreeTime' : 'UnlockItem', rule: u.rule, ends }, everything ? `Everything is allowed until ${endTime(ends)}.` : `${name} allowed until ${endTime(ends)}.`, target);
      }) }, `Allow until ${endTime(ends)}`));
    if (focused) body.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus();
  };
  fill();
  sheet(heading, body);
}
const EVERYTHING = s => s.seriousBlocked ? 'Every app, and every website except blocked groups such as gambling,' : 'Every app and website';

/** Always says first what will happen. It only makes the rules stricter, so it needs no PIN. */
function startBlocking() {
  const target = pc;
  const { learning, defaultGroup } = now();
  const waiting = learning.suggestions ? `${learning.suggestions === 1 ? '1 suggestion is' : `${learning.suggestions} suggestions are`} still waiting in the Parent panel on the PC. ` : '';
  const closing = learning.choose ? `${mayClose(learning.choose, !!learning.suggestions).trim()} ` : '';
  sheet('Start blocking now?', [h('p', {}, `${waiting}${closing}${pcName()} first checks what is running, and programs it doesn’t know stay open until you sort them. ${defaultGroup === 'Always'
    ? 'Other unsorted programs can still be opened, because that is your setting.' : 'After that, any other unsorted program is closed when it’s opened.'}`),
    h('button', { class: 'primary', onclick: busy(async () => { closeSheet(); await tell({ do: 'endLearning' }, 'Blocking has started.', target); }) }, 'Start blocking')]);
}

const paused = s => !!s.paused && new Date(s.paused.until) > new Date();

// The same mode names and lines as the Now page on the PC.
function statusOf(s) {
  if (s.parentLock?.on && paused(s)) return ['amber', 'lock', 'PC not locked yet', s.paused.updating ? `FocusCollie is updating itself on ${pcName()}. It locks as soon as that’s done, in a minute or two.`
    : `FocusCollie was paused on ${pcName()}, for Setup or to remove it. It locks again at ${time(s.paused.until)}, or now if you press Lock it now.`];
  if (s.parentLock?.on && s.parentLock.until) return ['amber', 'lock', `PC locked until ${opensAt(s.parentLock.opens ?? s.parentLock.until)}`, `Locked since ${day(s.parentLock.at) === 'Today' ? '' : `${day(s.parentLock.at)} `}${time(s.parentLock.at)}. ${s.parentLock.opens && s.parentLock.opens !== s.parentLock.until ? `Your lock ends at ${opensAt(s.parentLock.until)}, and the hours you set start after that. ` : ''}Your child can see this time on the PC.`];
  if (s.parentLock?.on) return ['amber', 'lock', 'PC locked', `${child() ? `${child()}’s account` : 'Your child’s account'} has been locked since ${day(s.parentLock.at) === 'Today' ? '' : `${day(s.parentLock.at)} `}${time(s.parentLock.at)}, and stays locked until you unlock it. Everything open stays open.`];
  if (!s.enabled) return ['grey', 'shield', 'Blocking is off', 'Every app and website works. Turn it back on in the Parent panel on the PC.'];
  if (pcLocked(s)) return ['amber', 'lock', s.pcHours.opens ? `Account locked until ${opensAt(s.pcHours.opens)}` : 'Account locked', 'Outside the hours you set.'];
  if (s.mode === 'FreeTime') return ['amber', 'unlock', 'Everything allowed', `${s.seriousBlocked ? 'Every app works, and every website except blocked groups such as gambling.' : 'Every app and website works.'} ${endsAt(s.until)}${new Date(s.homeworkTimes?.until ?? 0) > new Date(s.until) ? ` Then homework mode until ${endTime(s.homeworkTimes.until)}.` : ''}`];
  if (s.mode === 'HomeworkMode') return ['green', 'book', 'Homework mode', `${homeworkLine(s)}${s.learning ? ' Apps FocusCollie doesn’t know close too, but ones it knows the PC needs stay open.' : ''} ${endsAt(s.until)}`];
  if (s.unlocks.length === 1) return ['amber', 'unlock', `${s.unlocks[0].rule === ACCOUNT ? accountName() : s.unlocks[0].name} allowed until ${endTime(s.unlocks[0].until)}`, `${leftOf(s.unlocks[0].until)}. Normal rules for everything else.`];
  if (s.unlocks.length) return ['amber', 'unlock', `${s.unlocks.length} things have extra time`, 'Normal rules for everything else.'];
  if (s.learning?.early) return ['amber', 'shield', 'Ready to start blocking', checkedText(s.learning)];
  if (s.learning?.finished) return ['amber', 'shield', 'Learning has finished', canStart(s) ? 'Unsorted programs are still open, until you start blocking.' : 'Unsorted programs are still open. Press Start blocking in the Parent panel on the PC.'];
  if (s.learning) return ['blue', 'shield', 'Learning mode', `FocusCollie is learning about this PC until ${new Date(s.learning.until).toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' })}. Until then, apps it doesn’t know stay open, except in homework mode. Apps you have blocked or given set times still follow your rules.`];
  return ['teal', 'shield', 'Normal rules', s.closedNow ? normalLine(s.closedNow) : 'Your rules are in force.'];
}

// "The Games group is closed until 16:00. Always-allowed apps still work."
function normalLine(closed) {
  if (closed.length === 0) return 'All groups are open at the moment. Blocked apps stay closed.';
  const list = n => n.length === 1 ? n[0] : `${n.slice(0, -1).join(', ')} and ${n[n.length - 1]}`;
  const opens = closed.map(c => c.opens).filter(Boolean).sort()[0];
  const when = opens && closed.every(c => c.opens === opens) ? ` until ${endTime(opens)}` : closed.every(c => !c.opens) ? ' for the rest of today' : ' for now';
  return `The ${list(closed.map(c => c.name))} ${closed.length === 1 ? 'group is' : 'groups are'} closed${when}. Always-allowed apps still work.`;
}

// "Next: Games times at 16:00", only under normal rules. Homework mode's next start can be on another day.
const nextLine = s => s.parentLock?.on || !s.enabled || s.mode !== 'Normal' || s.unlocks.length || s.learning || pcLocked(s) ? null
  : s.next && !s.next.homework ? `Next: ${s.next.name} times ${s.next.opens ? 'at' : 'end at'} ${endTime(s.next.at)}`
  : s.homeworkTimes?.next ? `Next: homework mode ${day(s.homeworkTimes.next) === 'Today' ? 'at ' : ''}${opensAt(s.homeworkTimes.next)}` : null;

/** Someone at the PC pressed Forgot PIN: a new PIN waiting for a parent's OK, or the wait for a code without a phone. */
function forgotPin(s) {
  const target = pc;
  const stop = busy(async () => {
    if (!await tell({ do: 'cancelPinReset' }, 'Stopped. The PC PIN hasn’t changed.', target) || !s.pinAsk) return;
    sheet('The PC PIN hasn’t changed', [h('p', {}, 'Whoever it was typed the code from your email, so they can probably read your email.'),
      h('p', {}, 'Check whether it was left open on a computer, tablet or phone, and change its password if you’re not sure.'), h('button', { class: 'primary', onclick: closeSheet }, 'Done')]);
  });
  if (s.pinAsk) return h('section', { class: 'card warn' }, h('h2', {}, 'Allow a new PC PIN?'),
    h('p', {}, `Someone at ${pcName()} typed the code from your email and chose a new PIN at ${time(s.pinAsk.at)}. Only allow it if that was you.`),
    h('button', { class: 'primary', 'data-key': 'allow-pin', onclick: () => pinSheet('Allow the new PC PIN?', `Type your phone PIN, the one that opens this app, to allow the new PIN on ${pcName(target)}.`, null, 'Allow it', async () => {
        closeSheet();
        await tell({ do: 'allowPinReset', ask: s.pinAsk.id }, 'The PC PIN is changed.', target);
      }) }, 'Allow it'),
    h('button', { class: 'secondary', 'data-key': 'refuse-pin', onclick: stop }, 'It wasn’t me'));
  return s.pinResetAt && h('section', { class: 'card warn' }, h('h2', {}, 'Someone pressed Forgot PIN'),
    h('p', {}, `They said they can’t use a phone. They can change the PC PIN with a code from your email ${s.pinResetReady ? 'now' : `from ${dayAndTime(s.pinResetAt)}`}. If that wasn’t you, stop it.`),
    h('button', { class: 'secondary', 'data-key': 'cancel-code', onclick: stop }, 'Stop it'));
}

/** Someone at the PC wants to make a Windows account for the parent, which needs a parent's OK. */
function accountAsk(s) {
  const target = pc, ask = s.accountAsk;
  return ask && h('section', { class: 'card warn' }, h('h2', {}, `Make the Windows account ${ask.name}?`),
    h('p', {}, `At ${time(ask.at)}, someone at ${pcName()} asked for an account that can change everything on the PC, with a password they chose. Only allow it if that was you.`),
    ask.from ? h('p', {}, `This phone is too new to allow it. Use one that has been connected for longer.`)
      : h('button', { class: 'primary', 'data-key': 'allow-account', onclick: () => pinSheet(`Make the Windows account ${ask.name}?`, `Type your phone PIN, the one that opens this app, to allow it on ${pcName(target)}.`, null, 'Allow it', async () => {
        closeSheet();
        await tell({ do: 'allowParentAccount', ask: ask.id }, 'Allowed. The PC carries on by itself.', target);
      }) }, 'Allow it'),
    h('button', { class: 'secondary', 'data-key': 'refuse-account', onclick: busy(() => tell({ do: 'refuseParentAccount' }, 'Stopped. Nothing has changed.', target)) }, 'It wasn’t me'));
}

const HERO = { teal: '#0F766E', blue: '#1D4ED8', amber: '#8A4B08', grey: '#4B5B5B' };
/** Teal while the usual rules count, and another colour while they don't. */
const heroColour = () => { const s = now(); return !s ? 'teal' : !s.enabled ? 'grey' : s.parentLock?.on || pcLocked(s) || s.mode === 'FreeTime' ? 'amber' : s.mode === 'HomeworkMode' ? 'blue' : 'teal'; };
const greeting = () => { const at = new Date().getHours(); return at < 5 || at >= 18 ? 'Good evening' : at < 12 ? 'Good morning' : 'Good afternoon'; };
const sentence = text => text[0].toUpperCase() + text.slice(1);

/** Under the usual rules, what matters most comes first: how much is left today, or when something opens. */
function usualDay(s) {
  const closed = s.closedNow ?? [], limited = s.groups.filter(g => g.limit && !g.always), isClosed = g => closed.some(c => c.name === g.name);
  const spent = limited.filter(g => g.used >= g.limit).map(g => lower(g.name)), open = limited.filter(g => g.used < g.limit && !isClosed(g));
  const first = open.find(g => g.id === 'games') ?? open[0];
  const used = spent.length ? `Today’s time for ${both(spent)} is used up.` : '';
  const next = s.next && !s.next.homework ? `${s.next.name} times ${s.next.opens ? 'start' : 'end'} at ${endTime(s.next.at)}.` : s.homeworkTimes?.next ? `Homework mode starts ${day(s.homeworkTimes.next) === 'Today' ? 'at ' : ''}${opensAt(s.homeworkTimes.next)}.` : '';
  if (first) return [`${sentence(long(first.limit - first.used))} of ${lower(first.name)} left today`, [next, used].filter(Boolean).join(' ')];
  if (!closed.length) return s.closedNow ? ['Everything with set times is open', next] : ['Your rules are on', ''];
  const waiting = closed.filter(c => c.opens).sort((a, b) => a.opens < b.opens ? -1 : 1), soon = waiting.filter(c => c.opens === waiting[0].opens);
  return [soon.length ? `${sentence(both(soon.map(c => lower(c.name))))} closed until ${opensAt(soon[0].opens)}` : `${sentence(both(closed.map(c => lower(c.name))))} closed for today`, [used, 'Always-allowed apps still work.'].filter(Boolean).join(' ')];
}

function hero(s) {
  const usual = s.enabled && s.mode === 'Normal' && !s.unlocks.length && !s.learning && !s.parentLock?.on && !pcLocked(s);
  const [head, sub] = usual ? usualDay(s) : statusOf(s).slice(2);
  const on = online() ? `${pcName()} is on` : settling() && reachable ? `Checking ${pcName()}…` : `${pcName()} is off or offline${pc.seenAt ? `, since ${day(pc.seenAt) === 'Today' ? '' : `${day(pc.seenAt)} `}${time(pc.seenAt)}` : ''}`;
  return h('section', { class: `hero ${heroColour()}` }, h('div', { class: 'split' }, h('div', {}, h('p', { class: 'small' }, usual ? greeting() : 'Right now'), title(head)), h('span', { class: 'face' }, h('img', { src: 'icons/shield.svg', alt: '' }))),
    sub && h('p', {}, sub), nextLine(s) && !usual && h('p', {}, nextLine(s)), h('p', { class: online() ? 'small pc-on' : 'small pc-off' }, on));
}

/** What can be done about the way things are now: more time, or ending it. */
function controls(s) {
  const running = s.enabled && (s.mode !== 'Normal' || s.unlocks.length > 0);
  const allowed = running && !s.parentLock?.on && !pcLocked(s) ? allowedNow(s) : [];
  const parts = [
    canStart(s) && [h('button', { class: 'primary', 'data-key': 'start-blocking', onclick: startBlocking }, 'Start blocking'), h('button', { class: 'secondary', 'data-key': 'see-apps', onclick: () => show('apps') }, 'See the apps first')],
    allowed.length > 1 ? h('ul', { class: 'rows allowed' }, allowed.map(u => {
      const name = u.rule === ACCOUNT ? accountName() : u.name;
      return h('li', {}, h('span', { class: 'grow' }, h('b', {}, name), h('small', {}, `until ${endTime(u.until)}, ${leftOf(u.until)}`)),
        h('button', { class: 'more', 'aria-label': `More time for ${name}`, 'data-key': `more-${u.rule}`, onclick: () => moreTime(u) }, 'More time'));
    })) : allowed.length === 1 && h('button', { class: 'primary', 'data-key': 'more', onclick: () => moreTime(allowed[0]) }, 'Give more time'),
    s.parentLock?.on && s.parentLock.canEnd && !paused(s) && lockEnds(s),
    s.parentLock?.on && paused(s) && !s.paused.updating ? h('button', { class: 'secondary', 'data-key': 'lock-again', onclick: busy(lockPc) }, 'Lock it now')
    : s.parentLock?.on ? h('button', { class: 'secondary', 'data-key': 'unlock-pc', onclick: busy(unlockPc) }, 'Unlock the PC')
    : pcLocked(s) ? h('button', { class: 'primary', 'data-key': 'pc-time', onclick: () => giveTime({ ids: [s.pcHours.rule], name: accountName() }) }, 'Give time on the account')
    : running && h('button', { class: 'secondary', 'data-key': 'end', onclick: busy(() => tell({ do: 'clearOverrides' }, s.mode === 'FreeTime' && s.homeworkTimes?.until ? `Homework mode until ${endTime(s.homeworkTimes.until)}.` : 'Back to normal rules.')) }, allowed.length > 1 ? 'End all now' : 'End now'),
  ].filter(Boolean);
  return parts.length > 0 && h('section', { class: 'card status' }, parts);
}

/** The newest request, answered here with one tap. Anything a parent should look at first opens the Requests page. */
function askedNow() {
  const [g] = askGroups(), count = asks(pc);
  if (!g) return questions(pc)[0] && h('button', { class: 'ask', 'data-key': 'ask', onclick: () => show('requests') }, icon('chat'), h('span', {}, count > 1 ? `${count} requests` : `Allow ${questions(pc)[0].site}?`), icon('chevron', 'end'));
  const [r] = g, one = g.length === 1, rules = pc.data.apps?.rules.find(x => x.id === r.rule);
  const quote = one && !isReward(r) && r.rule !== UNLISTED ? `“Can I have ${long(r.minutes).replace(/ (minute|hour)/, r.openUntil ? ' more $1' : ' $1')}${r.rule === ACCOUNT ? ' on the PC' : ` of ${r.name}`}?”` : askedFor(g);
  return h('section', { class: 'card asked' }, h('div', { class: 'titled' }, tile(...(isReward(r) ? ['star', 'amber'] : r.rule === ACCOUNT ? ['pc', 'teal'] : one && rules?.groupId ? lookOfGroup(now().groups.find(x => x.id === rules.groupId)) : one && isSite(r) ? ['globe', 'blue'] : ['clock', 'teal'])),
    h('div', {}, h('h2', {}, quote), h('p', { class: 'quiet' }, `${child() ?? 'Your child'} asked at ${day(r.at) === 'Today' ? '' : `${day(r.at)} `}${time(r.at)}`))),
    one ? h('div', { class: 'pair' }, h('button', { class: 'primary', 'data-key': `quick-${r.at}`, onclick: allowOne(r, chosenTime(g) ?? r.minutes) }, `Yes, ${(chosenTime(g) ?? r.minutes) === ALL_DAY ? 'until midnight' : short(chosenTime(g) ?? r.minutes)}`),
      h('button', { class: 'secondary', 'data-key': `quick-no-${r.rule}`, onclick: notNow(r) }, 'Not now')) : null,
    h('button', { class: one ? 'link' : 'primary', 'data-key': 'ask', onclick: () => show('requests') }, count > 1 ? (one ? `See all ${count} requests` : `See ${count} requests`) : !one ? 'Choose what to allow' : canPreview(r.rule) ? 'See the website, or choose a different time' : 'Choose a different time'));
}
const allowOne = (r, m) => busy(async () => { if (await sureOf([r.rule], m)) await start('UnlockItem', m, r.rule, isReward(r) ? `${child() ?? 'Your child'} can start their ${m === ALL_DAY ? 'extra time' : short(m)} when they like.` : `${r.rule === UNLISTED ? 'Other apps' : r.name} allowed until ${untilFor(m, [r])}.`); });
const notNow = r => busy(() => tell({ do: 'declineRequest', rule: r.rule }, 'Request turned down.'));

function home() {
  const s = now();
  if (!s) return [h('section', { class: 'hero teal' }, title('Home')), h('div', { class: 'card skeleton', 'aria-label': 'Loading' })];
  leftShown = leftNow();
  const locked = s.parentLock?.on && !paused(s), free = s.enabled && s.mode === 'FreeTime', work = s.enabled && s.mode === 'HomeworkMode';
  const act = (key, glyph, colour, label, on, what) => h('button', { class: on ? 'act on' : 'act', 'aria-pressed': on === null ? null : String(on), 'data-key': key, onclick: what }, tile(glyph, colour), label);
  const limited = [...s.groups.filter(g => g.limit), ...(s.siteLimits ?? [])];
  return [
    hero(s),
    h('div', { class: 'first' },
      forgotPin(s), accountAsk(s), accountReset(s),
      askedNow(),
      elsewhere(),
      rulesDiffer(),
      s.changes?.count > 0 && h('button', { class: 'ask', 'data-key': 'changes', onclick: showChanges }, icon('settings'),
        h('span', {}, s.changes.count === 1 ? 'FocusCollie made a change' : `FocusCollie made ${s.changes.count} changes`), icon('chevron', 'end')),
      controls(s)),
    h('section', {}, h('h2', {}, 'What would you like to do?'), h('div', { class: 'acts' },
      act('more-time', 'clock', 'teal', 'Give more time', null, () => free ? moreTime(allowedNow(s)[0]) : giveTime()),
      act('homework', 'book', 'blue', work ? 'Homework mode is on' : 'Homework mode', work, startHomework),
      s.parentLock && act('lock-pc', 'lock', 'amber', locked ? 'PC locked' : 'Lock the PC', locked, busy(locked ? unlockPc : lockPc)),
      act('free', 'unlock', 'purple', free ? 'Everything is allowed' : 'Allow everything', free, () => free ? moreTime(allowedNow(s)[0]) : allowEverything()))),
    limited.length > 0 && h('section', {}, h('h2', {}, 'Time used today'), h('div', { class: 'card' }, limited.map(g => {
      const [glyph, colour] = g.id ? lookOfGroup(g) : ['globe', 'grey'];
      return h('div', { class: 'used-row' }, tile(glyph, colour), h('div', { class: 'grow' }, h('div', { class: 'split' }, h('b', {}, g.name), h('span', { class: 'quiet' }, `${short(Math.min(g.used, g.limit))} of ${short(g.limit)}${g.used >= g.limit ? ', all used' : ''}`)),
        h('span', { class: `bar ${colour}`, 'aria-hidden': 'true' }, bar(Math.min(1, g.used / g.limit)))));
    }))),
    s.reward && h('section', {}, h('h2', {}, 'Revision today'), h('div', { class: 'card' }, rewardRow(s.reward))),
    h('section', {}, h('h2', {}, 'Earlier today'), h('div', { class: 'card' }, timeline(todayItems().filter(i => i.kind !== 'ScreenLocked' && i.kind !== 'ScreenUnlocked').slice(0, 3), 'Nothing yet today.'))),
    h('section', { class: 'card list' }, s.weeks?.this && weekRow(s.weeks.this),
      line('all', tile('clock', 'grey'), 'Everything that happened', 'The last 7 days', () => { changesOnly = false; show('activity'); })),
  ];
}

// ---------- Giving time ----------

/** Chips for how long, and a button that says what then happens. Redrawn by itself, because it is in a sheet. */
function howLong(mins, pick) {
  const other = !DURATIONS.some(([d]) => d === mins);
  const chip = (on, label, name, key, act) => h('button', { type: 'button', class: on ? 'chip on' : 'chip', 'aria-pressed': String(on), 'aria-label': name, 'data-key': key, onclick: act }, label);
  return h('fieldset', { class: 'chips' }, h('legend', {}, 'How long?'), DURATIONS.map(([d, label]) => chip(d === mins, label, long(d), `m${d}`, () => pick(d))),
    chip(other, other ? short(mins) : 'Other…', other ? `Another time, now ${long(mins)}` : 'Another time', 'm-other', () => pick(null)));
}
/** A sheet that only asks how long. */
function timeSheet(name, words, button, act, extra, mins = minutes) {
  const body = h('div', { class: 'allow' });
  const fill = () => {
    const focused = document.activeElement?.dataset?.key;
    body.replaceChildren(...[words && h('p', {}, words),
      howLong(mins, m => { if (m === null) { askMinutes(mins, v => timeSheet(name, words, button, act, extra, v)); return; } minutes = mins = m; fill(); }),
      h('button', { class: 'primary', 'data-key': 'go', onclick: busy(async () => { closeSheet(); await act(mins); }) }, button(mins)), extra].filter(Boolean));
    if (focused) body.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus();
  };
  fill();
  sheet(name, body);
}
function startHomework() {
  const s = now(), on = s.enabled && s.mode === 'HomeworkMode';
  timeSheet(on ? `Homework mode is on until ${endTime(s.until)}` : 'Start homework mode', on ? 'A new time replaces that.' : homeworkLine(s), m => `Homework mode until ${until(m)}`,
    m => start('HomeworkMode', m, undefined, `Homework mode until ${until(m)}.`),
    on && h('button', { class: 'secondary', 'data-key': 'end-homework', onclick: busy(async () => { closeSheet(); await tell({ do: 'clearOverrides' }, 'Back to normal rules.'); }) }, 'End homework mode now'));
}
function allowEverything() {
  const s = now();
  timeSheet('Allow everything', `${EVERYTHING(s)} will work on ${both([pc, ...sharers()].map(p => pcName(p)))}.`, m => `Allow everything until ${until(m)}`, async m => {
    if (await sure('Allow everything?', `${EVERYTHING(s)} will work on ${both([pc, ...sharers()].map(p => pcName(p)))} until ${until(m)}.`, 'Allow everything', false)) await start('FreeTime', m, undefined, `Everything is allowed until ${until(m)}.`);
  });
}

/** First what it is for, with what the child asked for chosen already, then how long. */
function giveTime(picked = null, mins = minutes) {
  const s = now(), who = child() ?? 'Your child';
  const asked = askGroups().filter(g => g.length === 1 && !isReward(g[0])).map(([r]) => ({ ids: [r.rule], name: r.rule === ACCOUNT ? accountName() : itemName(r), why: `${who} asked for this`, look: lookFor([r.rule], r.name) }));
  const running = allowedNow(s), isRunning = ids => running.some(u => ids.includes(u.rule));
  const whole = s.settings ? s.groups.filter(g => !g.always && !isRunning([`group:${g.id}`])).map(g => ({ ids: [`group:${g.id}`], name: g.name, label: `All ${lower(g.name)}`, look: lookOfGroup(g),
    why: g.limit && g.used >= g.limit ? 'Used up today' : s.closedNow?.find(c => c.name === g.name) ? `Closed${s.closedNow.find(c => c.name === g.name).opens ? ` until ${opensAt(s.closedNow.find(c => c.name === g.name).opens)}` : ''}` : g.limit ? `${short(g.limit - g.used)} left today` : 'Open now' })) : [];
  const offered = [...asked.filter(a => !isRunning(a.ids)), ...whole];
  const same = (a, b) => a.ids.join() === b.ids.join();
  if (picked && !offered.some(o => same(o, picked))) offered.unshift({ look: lookFor(picked.ids, picked.name), ...picked });
  let chosen = offered.find(o => picked && same(o, picked)) ?? offered.find(o => asked.includes(o)) ?? null;
  const body = h('div', { class: 'allow' });
  const fill = () => {
    const focused = document.activeElement?.dataset?.key;
    body.replaceChildren(h('h3', {}, 'For what?'), h('div', { class: 'list' },
      running.map(u => line(`give-more-${u.rule}`, tile(...lookFor([u.rule], u.name)), u.rule === ACCOUNT ? accountName() : u.name, `Allowed until ${endTime(u.until)}`, () => moreTime(u), h('span', { class: 'more' }, 'More time'))),
      offered.map(o => { const on = o === chosen, row = line(`give-${o.ids[0]}`, tile(...o.look), o.label ?? o.name, o.why, () => { chosen = o; fill(); }, on ? icon('check', 'end') : ''); row.setAttribute('aria-pressed', String(on)); return row; }),
      line('unlock', tile('apps', 'grey'), offered.length ? 'Something else' : 'Choose it from the list', offered.length ? 'Choose it from the list' : null, () => chooseUnlock(mins))),
      ...(chosen ? [howLong(mins, m => { if (m === null) { askMinutes(mins, v => giveTime(chosen, v)); return; } minutes = mins = m; fill(); }),
        h('button', { class: 'primary', 'data-key': 'go', onclick: busy(async () => {
          closeSheet();
          if (!await sureOf(chosen.ids, mins)) return;
          const done = `${chosen.name} allowed until ${untilFor(mins, asksFor(chosen.ids))}.`;
          if (chosen.ids.length === 1) await start('UnlockItem', mins, chosen.ids[0], done);
          else await tell({ do: 'startOverride', kind: 'UnlockItem', minutes: lengthOf(mins), rule: chosen.ids[0], rules: chosen.ids }, done);
        }) }, `Allow ${chosen.label ? chosen.label.replace('All ', 'all ') : chosen.name} until ${untilFor(mins, asksFor(chosen.ids))}`)] : []));
    if (focused) body.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus();
  };
  fill();
  sheet('Give more time', body);
}
/** The picture for something that can be unlocked. */
function lookFor(ids, name) {
  if (ids[0] === ACCOUNT) return ['pc', 'teal'];
  const id = ids[0].startsWith('group:') ? ids[0].slice(6) : pc.data.apps?.rules.find(r => ids.includes(r.id))?.groupId;
  const g = id && now().groups.find(o => o.id === id);
  return g ? lookOfGroup(g) : lookOf({ name });
}

/** One tap, because it may be urgent, and it only makes things stricter. Unlocking needs the phone PIN. */
const lockPc = () => tell({ do: 'setParentLock', on: true }, s => paused(s) ? `${pcName()} locks when FocusCollie has updated.` : `${pcName()} is locked.`);
async function unlockPc() {
  const target = pc;
  if (await sure('Unlock the PC?', `${child() ?? 'Your child'} can use ${pcName(target)} again, with your usual rules.`, 'Unlock it', false)) await tell({ do: 'setParentLock', on: false }, `${pcName(target)} is unlocked.`, target);
}
// When the lock ends by itself. Unlocking needs the phone PIN, so setting a time for it does too.
let endPicked = null; // The choice behind the time that is set, to show which one it was.
const nextNine = () => {
  const at = new Date();
  if (at.getHours() >= 9) at.setDate(at.getDate() + 1);
  at.setHours(9, 0, 0, 0);
  return at;
};
function lockEnds(s) {
  const target = pc;
  const nine = nextNine();
  const choices = [['1h', 'In 1 hour', () => 60], ['2h', 'In 2 hours', () => 120],
    ['nine', `${day(nine) === 'Today' ? 'Today' : 'Tomorrow'} at 09:00`, () => Math.max(1, Math.ceil((nextNine() - Date.now()) / 60_000))], ['me', 'When I unlock it', () => 0]];
  const ends = s.parentLock.until;
  const on = !ends ? 'me' : endPicked?.pc === target.id && endPicked.until === ends ? endPicked.key : new Date(ends).getTime() === nine.getTime() ? 'nine' : null;
  const choose = (key, minutes) => busy(async () => {
    if (key === on) return;
    if (key !== 'me' && !await sure('Unlock the PC by itself?', `${child() ?? 'Your child'} can use ${pcName(target)} again ${key === 'nine' ? `at 09:00 ${day(nextNine()) === 'Today' ? 'today' : 'tomorrow'}` : `in ${long(minutes())}`}, with your usual rules.`, 'Set the time', false)) return;
    const done = await tell({ do: 'setParentLock', on: true, endMinutes: minutes() }, key === 'me' ? `${pcName(target)} stays locked until you unlock it.` : 'The end time is set.', target);
    if (!done) return;
    endPicked = { pc: target.id, key, until: target.data.now?.parentLock?.until };
    refresh();
  });
  return h('fieldset', { class: 'chips ends' }, h('legend', {}, 'Unlock by itself'),
    choices.map(([key, label, minutes]) => h('button', { class: key === on ? 'chip on' : 'chip', 'aria-pressed': String(key === on), 'data-key': `end-${key}`, onclick: choose(key, minutes) }, label)));
}
async function pinOff() {
  const target = pc;
  if (await confirm('Turn off the PC PIN?', `Nobody can use the parent PIN on ${pcName(target)}, not even with the right number, until you turn it back on here. Your phone keeps working.`, 'Turn it off'))
    await tell({ do: 'setPinAtPc', on: false }, 'The PC PIN is turned off.', target);
}
async function pinOn() {
  const target = pc;
  if (await sure('Turn the PC PIN back on?', `The parent PIN works on ${pcName(target)} again.`, 'Turn it on', false)) await tell({ do: 'setPinAtPc', on: true }, 'The PC PIN works again.', target);
}

/** How far they are towards the next extra time, and what they have ready. */
const rewardRow = r => [
  !r.all && h('ul', { class: 'rows' }, h('li', {}, h('span', {}, r.sites), usedBar({ name: 'Revision', used: r.done, limit: r.of }), h('span', { class: 'quiet' }, `${short(r.done)} of ${short(r.of)}`))),
  h('p', { class: 'quiet' }, [r.all ? 'All of today’s extra time is earned.' : `${long(r.of)} earns ${long(r.earns)} of ${r.group}.`, r.ready > 0 && `${long(r.ready)} is ready for them to start.`].filter(Boolean).join(' ')),
];
const usedBar = g => h('meter', { min: '0', max: String(g.limit), value: String(Math.min(g.used, g.limit)), 'aria-label': `${g.name} time used` });
const todayItems = () => (activityItems() ?? []).filter(i => day(i.at) === 'Today');
const itemName = r => r.rule === UNLISTED ? 'other apps' : r.name;
const isSite = r => r.rule.startsWith('site:');
/** The PC's own wording starts with a capital, which is wrong in the middle of a sentence. */
const inLine = name => name === 'Time on the account' ? 'time on the account' : name;
const whatFor = g => g.length === 1 ? inLine(itemName(g[0])) : `${g.length} ${g.every(isSite) ? 'websites' : g.some(isSite) ? 'apps and websites' : 'apps'}`;
/** Extra time for revision, which the child starts once a parent has said yes. */
const isReward = r => r.rule.startsWith('reward:');
const askedFor = g => g.length === 1 && isReward(g[0]) ? `${child() ?? 'Your child'} earned ${short(g[0].minutes)} of ${g[0].name}` : `${child() ?? 'Your child'} asked for ${short(g[0].minutes)} of ${whatFor(g)}`;

const WHAT = {
  Blocked: ['blocked', i => `${i.name} closed`], Asked: ['chat', i => `Asked for ${inLine(i.name)}`], Allowed: ['check', i => i.name === 'Homework mode' ? 'Homework mode started' : `${i.name} allowed`],
  Phone: ['phone', i => i.name], Protected: ['shield', i => i.name], Alert: ['shield', i => `Check this: ${i.name}`], Setting: ['settings', i => i.name],
  Locked: ['lock', i => `${i.name} locked`],
  SignedIn: ['person', i => `${i.name} signed in`], SignedOut: ['person', i => `${i.name} signed out`],
  ScreenLocked: ['lock', i => `${i.name}’s screen locked`], ScreenUnlocked: ['unlock', i => `${i.name}’s screen unlocked`],
  Declined: ['close', i => `${i.name}: not now`], LimitReached: ['clock', i => `${i.name} time used up`], Sorted: ['apps', i => `${i.name} sorted`],
  Changed: ['settings', i => i.name], Quiet: ['pc', i => i.name],
};
/** Whether what was asked for is still waiting for an answer. */
const isWaiting = i => i.kind === 'Asked' && now()?.requests.some(r => r.name === i.name && Math.abs(new Date(r.at) - new Date(i.at)) < 5000);

function timeline(items, empty, review) {
  if (!items.length) return h('p', { class: 'quiet' }, empty);
  return h('ol', { class: 'timeline' }, items.map(i => {
    const [glyph, words] = WHAT[i.kind] ?? ['clock', () => i.name];
    const said = [h('b', {}, words(i)), h('time', {}, time(i.at)), i.detail && h('span', {}, i.detail)];
    // Anything that was closed opens the choice to allow it.
    if (wasClosed(i)) return h('li', { class: i.kind }, icon(glyph), h('button', { class: 'closed', 'data-key': `closed-${i.at}-${i.name}`, 'aria-haspopup': 'dialog', onclick: () => allowClosed([i]) }, said, icon('chevron', 'end')));
    return h('li', { class: i.kind }, icon(glyph), h('div', {}, said,
      review && isWaiting(i) && h('button', { class: 'review', 'data-key': `review-${i.at}`, onclick: () => show('requests') }, 'Review request', icon('chevron', 'end')),
      review && i.undo && h('button', { class: 'review', 'data-key': `undo-${i.undo}`, 'aria-label': i.notThis ? `${i.name}: ${i.notThis}` : `Undo: ${i.name}`, onclick: busy(() => undo(i)) }, i.notThis ?? 'Undo')));
  }));
}

// ---------- What FocusGuard changed by itself ----------

let changesOnly = false; // the Activity screen shows only those
const isChange = i => i.kind === 'Sorted' || i.kind === 'Changed';
const seenSent = new Map(); // PC id -> the newest change it was told that a parent has seen

function showChanges() {
  changesOnly = true;
  show('activity');
}

/** Once the changes are on screen, tells the PC, so that it stops counting them. */
function noteSeen(items) {
  const target = pc;
  const upTo = now()?.changes?.upTo;
  if (!upTo || document.hidden || locked || seenSent.get(target.id) === upTo || !items.some(i => isChange(i) && new Date(i.at) >= new Date(upTo))) return;
  seenSent.set(target.id, upTo);
  tell({ do: 'changesSeen', seenUpTo: upTo }, null, target, () => {}).then(ok => { if (!ok && seenSent.get(target.id) === upTo) setTimeout(() => seenSent.delete(target.id), 60_000); });
}

/** Undoing can let an app work that was limited, so it needs the PIN. */
async function undo(item) {
  if (item.notThis) {
    if (await sure(`Allow ${item.name}?`, `${item.notThis}? Then it’s always allowed on ${pcName()}, and we look at it again if you said yes to looking up websites.`, 'Allow it', false))
      await tell({ do: 'undoChange', rule: item.undo }, `${item.name} is always allowed. You can change that on the Websites page.`);
    return;
  }
  if (await sure(`Undo this for ${item.name}?`, `${item.name} leaves the group FocusCollie put it in, and won’t be put back. You can choose its place on the Apps page.`, 'Undo', false))
    await tell({ do: 'undoChange', rule: item.undo }, `Undone. ${item.name} is on the Apps page if you want to move it.`);
}

function activity() {
  const all = activityItems();
  const canFilter = !!now()?.changes; // An older PC doesn't say.
  const only = changesOnly && canFilter;
  const items = only ? all?.filter(isChange) : all;
  if (only && items) noteSeen(items);
  const choice = (key, label, on) => h('button', { class: on ? 'chip on' : 'chip', 'aria-pressed': String(on), 'data-key': key, onclick: () => { changesOnly = key === 'only-changes'; refresh(); } }, label);
  const days = Map.groupBy ? Map.groupBy(items ?? [], i => day(i.at)) : (items ?? []).reduce((m, i) => m.set(day(i.at), [...(m.get(day(i.at)) ?? []), i]), new Map());
  return [
    subpage('home', 'Everything that happened'),
    now() && [forgotPin(now()), accountAsk(now()), accountReset(now())], // An alert about it opens this page.
    tappedAlert(),
    canFilter && h('div', { class: 'filters' }, choice('everything', 'All', !only), choice('only-changes', 'Changed by FocusCollie', only)),
    !items ? h('p', { class: 'quiet' }, 'Waiting for the PC…') : days.size === 0 ? h('p', { class: 'quiet' }, only ? 'FocusCollie hasn’t changed anything by itself in the last 7 days.' : 'Nothing in the last 7 days. Closed apps, requests, what you allowed and who signed in or locked the screen show here.')
      : [...days].map(([name, list]) => h('section', {}, h('h2', {}, name), h('div', { class: 'card' }, timeline(list, null, true)))),
    reportCard(),
  ];
}

// ---------- The week ----------

let lastWeek = false; // the Week screen shows the week before this one

/** The PC sends days without a time, as 2027-01-04. */
const dayOf = d => new Date(`${d}T12:00:00`);
const dates = w => {
  const from = dayOf(w.from), to = dayOf(w.to);
  const words = (d, withMonth) => d.toLocaleDateString('en-GB', withMonth ? { day: 'numeric', month: 'long' } : { day: 'numeric' });
  return `${words(from, from.getMonth() !== to.getMonth())} to ${words(to, true)}`;
};
const times = (n, what) => `${n} ${what}${n === 1 ? '' : 's'}`;

function weekRow(w) {
  const words = [w.groups.slice(0, 3).map(g => `${g.name} ${short(g.minutes)}`).join(', '), w.appsClosed > 0 && `${times(w.appsClosed, 'app')} closed`].filter(Boolean).join('. ');
  return line('week', tile('cal', 'teal'), `${child() ? `${child()}${/s$/i.test(child()) ? '’' : '’s'}` : 'Your child’s'} week`, words || 'Nothing yet this week', () => { lastWeek = false; show('week'); });
}

function week() {
  const weeks = now()?.weeks;
  const w = lastWeek ? weeks?.last : weeks?.this;
  const choice = (label, last) => h('button', { class: last === lastWeek ? 'chip on' : 'chip', 'aria-pressed': String(last === lastWeek), 'data-key': last ? 'last-week' : 'this-week', onclick: () => { lastWeek = last; refresh(); } }, label);
  const top = [
    subpage('home', child() ? `${child()}${/s$/i.test(child()) ? '’' : '’s'} week` : 'The week'),
  ];
  if (!w) return [...top, h('p', { class: 'quiet' }, weeks || !now() ? 'Waiting for the PC…' : `${pcName()} needs a newer FocusCollie to show this. It updates by itself.`)];
  const most = Math.max(...w.groups.map(g => g.minutes), 1);
  const notCounted = w.timeFrom > w.to; // Both are written so that the later one is the larger.
  const unanswered = w.asked - w.allowed - w.declined;
  return [
    ...top,
    h('div', { class: 'filters' }, choice('This week', false), choice('Last week', true)),
    h('p', { class: 'quiet' }, `${dates(w)}${lastWeek ? '' : ', so far'}`),
    h('section', { class: 'card' }, h('h2', {}, 'Time in each group'),
      w.groups.length ? h('ul', { class: 'rows week' }, w.groups.map(g => h('li', {}, h('span', { class: 'grow' }, g.name), h('b', {}, short(g.minutes)), h('span', { class: 'bar', 'aria-hidden': 'true' }, bar(g.minutes / most)))))
        : h('p', { class: 'quiet' }, notCounted ? 'FocusCollie wasn’t counting this yet.' : 'No time counted.'),
      !notCounted && h('p', { class: 'quiet small-print' }, `How long an app or website from each group was open, including extra time you allowed. Groups that are always allowed aren’t counted.${w.timeFrom ? ` Counted since ${dayOf(w.timeFrom).toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' })}.` : ''}`)),
    h('section', { class: 'card' }, h('h2', {}, 'Closed by FocusCollie'),
      !w.appsClosed && !w.sitesClosed ? h('p', { class: 'quiet' }, 'Nothing was closed.') : [
        h('p', {}, [w.appsClosed && times(w.appsClosed, 'app'), w.sitesClosed && times(w.sitesClosed, 'website')].filter(Boolean).join(' and ')),
        w.apps.length > 0 && h('ul', { class: 'rows' }, w.apps.map(a => h('li', {}, h('span', { class: 'grow' }, a.name), h('span', { class: 'quiet' }, times(a.times, 'time')))))]),
    h('section', { class: 'card' }, h('h2', {}, 'Asked for more time'),
      !w.asked ? h('p', { class: 'quiet' }, 'Nothing was asked for.') : h('ul', { class: 'rows' },
        [['Asked', w.asked], ['Allowed', w.allowed], ['Not now', w.declined], ['Not answered', unanswered]].filter(([, n], i) => i < 2 || n > 0).map(([label, n]) => h('li', {}, h('span', { class: 'grow' }, label), h('b', {}, times(n, 'time')))))),
  ];
}

/** A bar as long as this part of the whole. Drawn, because the page's rules don't allow styles in the text. */
function bar(part) {
  const make = (tag, props) => { const el = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(props)) el.setAttribute(k, v); return el; };
  const svg = make('svg', { width: '100%', height: '8' });
  svg.append(make('rect', { width: `${Math.max(2, Math.round(part * 100))}%`, height: '8', rx: '4' }));
  return svg;
}

// ---------- Allowing something that was closed ----------

const ACCOUNT = '*pc*';
const COULD_NOT_CLOSE = /^Focus(?:Guard|Collie) tried to close it but was stopped/;
const wasClosed = i => i.kind === 'Blocked' || (i.kind === 'Alert' && COULD_NOT_CLOSE.test(i.detail ?? ''));

/** What the tapped alert says couldn't be closed. The PC sends those lines just before the alert. */
function closedIn(alert) {
  const single = i => alert.title?.startsWith(`${i.name} on `) && COULD_NOT_CLOSE.test(alert.body ?? '');
  const several = i => / apps stayed open on /.test(alert.title ?? '') && Math.abs(alert.at - new Date(i.at)) < 15 * 60_000;
  const found = (pc.data.activity?.items ?? []).filter(i => i.kind === 'Alert' && wasClosed(i) && (single(i) || several(i)));
  return found.filter((i, at) => found.findIndex(o => o.name === i.name) === at);
}

/**
 * What to unlock for something that was closed, or null when that isn't certain. It must never be a guess that opens something
 * else. The name is what gets allowed, "why" says so when that isn't what was closed, and "nothing" why there's nothing to do.
 */
function toUnlock(i) {
  if (i.open || now()?.enabled === false) return { name: i.name, nothing: `${i.name} isn’t blocked on ${pcName()} any more, so there’s nothing to allow.` };
  if (i.rule === ACCOUNT || i.detail === 'Outside the account hours') {
    const whose = child() ? `${child()}’s account` : 'Your child’s account';
    if (now()?.parentLock?.on) return { name: i.name, nothing: `${whose} is locked. You can unlock it on Home.` };
    if (now()?.pcHours?.allowed !== false) return { name: i.name, nothing: `${i.name} was closed because it was outside the account hours. ${whose} can be used now.` };
    return { name: 'Time on the account', ids: [ACCOUNT], why: `${i.name} was closed because it’s outside the account hours, so only more time on the account helps.` };
  }
  if (i.unsure) return null;
  if (i.rule) return i.ruleName ? { name: i.ruleName, ids: [i.rule], why: `${i.name} goes by the rule “${i.ruleName}”, so this allows everything in it.` } : { name: i.name, ids: [i.rule] };
  // A PC before 0.9.9 only sends the name.
  const site = /Websites page$/.test(i.detail ?? ''), name = i.name.toLowerCase();
  const rules = (pc.data.apps?.rules ?? []).filter(r => (r.kind === 'Site') === site && r.name.toLowerCase() === name);
  if (rules.length) return rules.length === 1 || (rules[0].same && rules.every(r => r.same === rules[0].same)) ? { name: i.name, ids: rules.map(r => r.id) } : null;
  if (site) return /^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(name) ? { name: i.name, ids: [`site:${name}`] } : null;
  const files = new Set((pc.data.apps?.apps ?? []).filter(a => a.isNew).map(a => a.exe.toLowerCase()).filter(exe => exe.replace(/\.exe$/, '') === name));
  return files.size === 1 ? { name: i.name, ids: [`${UNLISTED}:${[...files][0]}`] } : null;
}

/** Asks how long to allow what was closed. Several each have a tick of their own, and none is ticked for the parent. */
function allowClosed(items, mins = minutes, ticked = new Set()) {
  const found = items.map(toUnlock).filter(Boolean), closed = found.filter((f, at) => !f.nothing && found.findIndex(o => o.name === f.name && o.ids?.join() === f.ids.join()) === at);
  const name = items.length > 1 ? 'these apps' : inLine(closed[0]?.name ?? items[0].name);
  if (!closed.length) {
    if (found.length) return sheet(`Allow ${name}?`, [...new Set(found.map(f => f.nothing))].map(words => h('p', {}, words)));
    return sheet(`Allow ${name}?`, [h('p', {}, `${pcName()} doesn’t say exactly which one this was. You can pick it from the list.`),
      h('button', { class: 'primary', onclick: () => chooseUnlock() }, 'Choose from the list')]);
  }
  const several = items.length > 1, chosen = () => several ? closed.filter(f => ticked.has(f.ids.join())) : closed;
  const body = h('div', { class: 'allow' });
  const allow = busy(async () => {
    const yes = chosen(), ids = yes.flatMap(f => f.ids);
    if (!yes.length) return toast('Tick at least one.', true);
    closeSheet();
    const done = `${yes.length === 1 ? yes[0].name : `${yes.length} of ${closed.length}`} allowed until ${untilFor(mins, asksFor(ids))}.`;
    if (ids.length === 1) await start('UnlockItem', mins, ids[0], done);
    else await tell({ do: 'startOverride', kind: 'UnlockItem', minutes: lengthOf(mins), rule: ids[0], rules: ids }, done);
  });
  const chip = (on, label, name, key, onclick) => h('button', { class: on ? 'chip on' : 'chip', 'aria-pressed': String(on), 'aria-label': name, 'data-key': key, onclick }, label);
  const fill = () => {
    const other = !DURATIONS.some(([d]) => d === mins), focused = document.activeElement?.dataset?.key;
    const already = !several && now()?.unlocks?.find(u => closed[0].ids.includes(u.rule) || u.name === closed[0].name);
    body.replaceChildren(...[
      !several && closed[0].why && h('p', {}, closed[0].why),
      already && h('p', {}, `It’s allowed until ${endTime(already.until)}. A new time replaces that.`),
      several && h('ul', { class: 'ticks', 'aria-label': 'Allow these' }, closed.map(f => {
        const key = f.ids.join();
        return h('li', {}, h('label', {}, h('input', { type: 'checkbox', checked: ticked.has(key), 'data-key': `allow-tick-${key}`, onchange: e => { if (e.target.checked) ticked.add(key); else ticked.delete(key); } }),
          h('span', {}, f.name, f.why && h('small', {}, f.why))));
      })),
      several && found.length < items.length && h('p', { class: 'quiet' }, 'The others are under “Give more time” on Home, if they’re still blocked.'),
      h('fieldset', { class: 'chips' }, h('legend', {}, 'How long to allow'),
        DURATIONS.map(([d, label]) => chip(d === mins, label, long(d), `allow-${d}`, () => { mins = d; fill(); })),
        chip(other, other ? short(mins) : 'Other…', other ? `Another time, now ${long(mins)}` : 'Another time', 'allow-other', () => askMinutes(mins, value => allowClosed(items, value, ticked)))),
      h('button', { class: 'primary', 'data-key': 'allow-closed', onclick: allow }, `Allow ${several ? 'ticked ' : ''}${mins === ALL_DAY ? 'until midnight' : `for ${short(mins)}`}`),
    ].filter(Boolean));
    if (focused) body.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus();
  };
  fill();
  sheet(`Allow ${name}?`, [items.length === 1 && h('p', { class: 'quiet' }, `On ${pcName()}`), body]);
}

/** The PC only lists websites while its website rules are on. */
const sitesToo = () => !!pc.data.apps?.rules.some(r => r.kind === 'Site');

function chooseUnlock(mins = minutes) {
  const rules = pc.data.apps?.rules;
  let query = '';
  const list = h('ul', { class: 'pick' });
  // One line per app: the PC says which rules are copies or helpers of the same app, and they are unlocked together.
  const lines = [];
  for (const r of rules ?? []) {
    const key = `${r.name.toLowerCase()}\n${r.same ?? `rule:${r.id}`}`;
    const line = lines.find(l => l.key === key);
    if (line) line.ids.push(r.id); else lines.push({ key, name: r.name, ids: [r.id] });
  }
  const fill = () => {
    const found = lines.filter(r => r.name.toLowerCase().includes(query)).sort((a, b) => a.name.localeCompare(b.name));
    list.replaceChildren(...[...found, ...(query ? [] : [{ ids: [UNLISTED], name: 'Anything not on a list' }])].map(r => {
      const has = now().unlocks.find(u => r.ids.includes(u.rule));
      return h('li', {}, h('button', { onclick: () => has ? moreTime({ ...has, name: r.name }) : giveTime({ ids: r.ids, name: r.name }, mins) },
        has ? [h('span', { class: 'grow' }, r.name, h('small', {}, `Allowed until ${endTime(has.until)}`)), h('span', { class: 'more' }, 'More time')] : r.name));
    }));
    if (!list.children.length) list.append(h('li', { class: 'quiet' }, 'Nothing matches that.'));
  };
  fill();
  sheet(sitesToo() ? 'Choose an app or website' : 'Choose an app', rules
    ? [rules.length > 8 && h('label', { class: 'field' }, sitesToo() ? 'Find an app or website' : 'Find an app', h('input', { type: 'search', oninput: e => { query = e.target.value.trim().toLowerCase(); fill(); } })), list]
    : h('p', {}, 'Waiting for the list of apps from the PC. Try again in a moment.'));
}

// ---------- Requests ----------

/** What the parent left out of the waiting requests, as "PC rule". It stays out until it is answered, even if the child asks again. */
const unticked = new Set();
const tickKey = r => `${pc.id} ${r.rule}`;
function forgetAnswered() {
  if (!now()) return;
  const waiting = new Set(now().requests.map(tickKey));
  for (const key of unticked) if (key.startsWith(`${pc.id} `) && !waiting.has(key)) unticked.delete(key);
  for (const key of chosenTimes.keys()) if (key.startsWith(`${pc.id} `) && !waiting.has(key)) chosenTimes.delete(key);
}

/** The time the parent picked for each waiting request, by "PC rule". Like the ticks, it stays until that is answered, even if the child asks again. */
const chosenTimes = new Map();
/** Requests that had their own times and are now asked for together get the shortest of them. */
const chosenTime = g => g.map(r => chosenTimes.get(tickKey(r))).filter(m => m !== undefined).sort((a, b) => lengthOf(a) - lengthOf(b))[0];

/** How long to allow, starting at what was asked for, and the button that allows it. */
function answerTime(g, allowed, allow) {
  const asked = g[0].minutes, m = chosenTime(g) ?? asked;
  const pick = value => { for (const r of g) chosenTimes.set(tickKey(r), value); refresh(); };
  const times = DURATIONS.some(([d]) => d === asked) ? DURATIONS : [...DURATIONS, [asked, short(asked)]].sort(([a], [b]) => (a === ALL_DAY) - (b === ALL_DAY) || a - b);
  const other = !times.some(([d]) => d === m);
  const chip = (on, label, name, id, onclick) => h('button', { class: on ? 'chip on' : 'chip', 'aria-pressed': String(on), 'aria-label': name, 'data-key': `${id}-${g[0].at}`, onclick }, label);
  return [
    h('fieldset', { class: 'chips' }, h('legend', {}, 'How long to allow'),
      times.map(([d, label]) => chip(d === m, label, long(d), `time${d}`, () => pick(d))),
      chip(other, other ? short(m) : 'Other…', other ? `Another time, now ${long(m)}` : 'Another time', 'time-other', () => askMinutes(m, pick))),
    h('button', { class: 'primary', 'data-key': `allow-${g[0].at}`, onclick: allow(m) }, m === ALL_DAY ? `${allowed} until midnight` : `${allowed} ${allowed === 'Allow' ? '' : 'for '}${short(m)}`),
  ];
}

function askMinutes(current, done) {
  const most = now()?.maxMinutes ?? 720;
  const error = h('p', { class: 'error', role: 'alert' });
  sheet('How long to allow', h('form', { novalidate: true, onsubmit: e => {
    e.preventDefault();
    const typed = e.target.elements.minutes.value.trim(), value = Number(typed);
    if (!/^\d+$/.test(typed) || value < 1 || value > most) { error.textContent = `Type a number of minutes from 1 to ${most}.`; return; }
    closeSheet();
    done(value);
  } }, h('label', { class: 'field' }, 'Minutes', h('input', { name: 'minutes', inputmode: 'numeric', maxlength: '4', autocomplete: 'off', value: current === ALL_DAY ? '' : String(current) })),
    error, h('button', { class: 'primary' }, 'Use this time')));
}

/** Pictures of websites' front pages, by PC and item. Kept only while the app is open. */
const previews = new Map();
const PREVIEW_AGAIN = 10 * 60_000;

let lastPreview = Promise.resolve(); // The PC keeps one picture for a phone at a time, so the next is asked for when this one is here.

/** Asks the PC for a picture of a website, and draws it where the page has room for it. */
async function loadPreview(target, rule) {
  const key = `${target.id} ${rule}`;
  const mine = { at: Date.now() };
  previews.set(key, mine);
  const before = lastPreview;
  let done;
  lastPreview = new Promise(resolve => { done = resolve; });
  await before;
  const asked = await tell({ do: 'previewSite', rule }, null, target, () => {}).catch(() => null);
  let got = null;
  if (asked) {
    const id = asked.id;
    got = target.data.preview?.id === id ? target.data.preview : await new Promise(resolve => {
      waiting.set(`preview ${id}`, { target, done: resolve, until: Date.now() + PREVIEW_WAIT });
      wake();
    });
  }
  Object.assign(mine, got ? { site: got.site, picture: got.picture, problem: got.problem, blurred: !!got.blurred, about: got.about } : { problem: 'the PC didn’t send one' });
  done();
  document.querySelectorAll('.preview').forEach(box => { if (box.dataset.for === key) box.replaceWith(previewBox(target, rule)); });
}

function previewBox(target, rule) {
  const key = `${target.id} ${rule}`;
  const old = previews.get(key);
  if (!old || Date.now() - old.at > PREVIEW_AGAIN) loadPreview(target, rule);
  const p = previews.get(key);
  // A question says it above the picture already.
  const about = p.about && !questions(target).some(q => rule === `site:${q.site}`) && h('p', { class: 'about' }, p.about);
  const box = (...content) => h('div', { class: 'preview', 'data-for': key }, [about, ...content].filter(Boolean));
  if (!p.picture && !p.problem) return box(h('p', { class: 'no-picture', role: 'status' }, 'Opening its front page on the PC…'));
  const site = p.site || rule.replace(/^site:/, '');
  const open = /^[a-z0-9.-]+\.[a-z0-9-]+$/i.test(site.split('/')[0]) && h('a', { class: 'open-here', href: `https://${site}`, target: '_blank', rel: 'noopener noreferrer', 'data-key': `open-${rule}` }, 'Open it on this phone');
  if (!p.picture) return box(h('p', { class: 'no-picture' }, `There’s no picture of this one, because ${p.problem}.`), open);
  const picture = h('img', { src: `data:image/jpeg;base64,${p.picture}`, alt: p.blurred ? '' : `The front page of ${site}`, class: p.blurred ? 'blurred' : '' });
  return box(h('div', { class: 'picture' }, h('p', { class: 'address' }, site), h('div', { class: 'inside' }, picture,
    p.blurred && h('button', { class: 'reveal', 'data-key': `reveal-${rule}`, onclick: () => { p.blurred = false; document.querySelectorAll('.preview').forEach(b => { if (b.dataset.for === key) b.replaceWith(previewBox(target, rule)); }); } }, 'Tap to show'))),
    h('p', { class: 'quiet' }, 'Its front page today, seen from the PC and signed out.'), open);
}

/** One website, not a group of them. PCs from before pictures don't say they can take them. */
const canPreview = rule => !!now()?.previews && (rule.startsWith('site:') || !!pc.data.sites?.sites.find(s => s.rule === rule));

/** Several apps asked for in one go: every one is named, with a tick, so none is allowed unseen. */
function askCard(g) {
  const allow = m => busy(async () => {
    const yes = g.filter(r => !unticked.has(tickKey(r)));
    if (!yes.length) return toast('Tick at least one, or press Not now.', true);
    if (!await sureOf(yes.map(r => r.rule), m)) return;
    await tell({ do: 'startOverride', kind: 'UnlockItem', minutes: lengthOf(m), rules: yes.map(r => r.rule), notRules: g.filter(r => !yes.includes(r)).map(r => r.rule) },
      `${yes.length === 1 ? itemName(yes[0]) : `${yes.length} of ${g.length}`} allowed until ${untilFor(m, yes)}.`);
  });
  return h('section', { class: 'card request' },
    h('div', { class: 'glyph' }, icon('apps')),
    h('h2', {}, askedFor(g)), h('p', { class: 'quiet' }, `${pcName()} · ${day(g[0].at)} at ${time(g[0].at)}`),
    h('ul', { class: 'ticks', 'aria-label': 'Allow these' }, g.map(r => h('li', {}, h('label', {},
      h('input', { type: 'checkbox', checked: !unticked.has(tickKey(r)), 'data-key': `tick-${tickKey(r)}`, onchange: e => e.target.checked ? unticked.delete(tickKey(r)) : unticked.add(tickKey(r)) }),
      h('span', {}, itemName(r)))))),
    answerTime(g, 'Allow ticked', allow),
    h('button', { class: 'secondary', 'data-key': `no-${g[0].at}`, onclick: busy(() => tell({ do: 'declineRequest', rules: g.map(r => r.rule) }, 'Request turned down.')) }, 'Not now'));
}

function questionCard(q, i) {
  const rule = `site:${q.site}`;
  // The PC sends one picture at a time, so only the first is asked for by itself.
  const picture = i === 0 && !askGroups().length || previews.has(`${pc.id} ${rule}`);
  return h('section', { class: 'card request' },
    h('div', { class: 'glyph' }, icon('globe')),
    h('h2', {}, `Allow ${q.site}?`), h('p', { class: 'quiet' }, `${q.about} It’s blocked on ${pcName()} until you choose.`),
    canPreview(rule) && (picture ? previewBox(pc, rule) : h('button', { class: 'link', 'data-key': `see-${q.site}`, onclick: () => { loadPreview(pc, rule); refresh(); } }, 'See its front page')),
    h('button', { class: 'primary', 'data-key': `yes-${q.site}`, onclick: busy(() => tell({ do: 'setSiteGroup', site: q.site, group: q.groupId ? 'Scheduled' : 'Always', groupId: q.groupId ?? undefined },
      q.groupId ? `${q.site} can be opened at ${q.group} times.` : `${q.site} is always allowed.`)) }, q.groupId ? `Allow at ${q.group} times` : 'Allow'),
    !q.groupId && h('button', { class: 'secondary', 'data-key': `group-${q.site}`, onclick: () => chooseSite({ site: q.site, name: q.site, group: 'Blocked' }) }, 'Put it in a group with times'),
    h('button', { class: 'secondary', 'data-key': `keep-${q.site}`, onclick: busy(() => tell({ do: 'dismissSite', site: q.site }, `${q.site} stays blocked.`)) }, 'Keep it blocked'));
}

function requests() {
  const s = now();
  const list = askGroups();
  return [
    title(asks(pc) === 1 ? 'Request' : 'Requests'),
    elsewhere(),
    s.pinAsk && forgotPin(s), // An alert opens this page.
    accountAsk(s),
    asks(pc) === 0 && h('div', { class: 'empty' }, icon('bell'), h('p', {}, `No requests right now. When ${child() ?? 'your child'} asks for more time, it shows here.`),
      canAlert() && !alertsOn() && h('button', { class: 'primary', onclick: busy(async () => { if (await turnOnAlerts()) refresh(); }) }, 'Turn on alerts')),
    list.map(g => {
      if (g.length > 1) return askCard(g);
      const [r] = g;
      const groupId = pc.data.apps?.rules.find(x => x.id === r.rule)?.groupId;
      const group = groupId && s.groups.find(g => g.id === groupId);
      return h('section', { class: 'card request' },
        h('div', { class: 'glyph' }, icon(isReward(r) ? 'star' : 'clock')),
        h('h2', {}, askedFor(g)), h('p', { class: 'quiet' }, `${pcName()} · ${day(r.at)} at ${time(r.at)}`),
        group?.limit && h('div', { class: 'used' }, h('p', {}, h('b', {}, `${group.name} today: `), `${short(group.used)} of ${short(group.limit)}`), usedBar(group)),
        canPreview(r.rule) && previewBox(pc, r.rule),
        answerTime(g, 'Allow', m => allowOne(r, m)),
        h('button', { class: 'secondary', 'data-key': `no-${r.rule}`, onclick: notNow(r) }, 'Not now'));
    }),
    questions(pc).map(questionCard),
  ];
}

// ---------- Apps ----------

const FILTERS = [['all', 'All', () => true], ['new', 'To sort', a => a.isNew], ['Always', 'Allowed', a => a.group === 'Always' || (a.group === 'Scheduled' && alwaysGroup(a.groupId))], ['Scheduled', 'Timed', a => a.group === 'Scheduled' && !alwaysGroup(a.groupId)], ['Blocked', 'Blocked', a => a.group === 'Blocked' && !a.isNew]];
const groupName = id => now()?.groups.find(g => g.id === id)?.name;
/** A group such as Utilities, whose apps are allowed at any time. */
const alwaysGroup = id => !!now()?.groups.find(g => g.id === id)?.always;
function pill(a) {
  if (a.isNew) return h('span', { class: 'pill new' }, a.group === 'Always' ? 'Allowed (no list)' : 'To sort');
  if (a.group === 'Always') return h('span', { class: 'pill always' }, 'Always');
  const g = a.group === 'Scheduled' && now()?.groups.find(o => o.id === a.groupId);
  if (g?.always) return h('span', { class: 'pill always' }, g.name);
  if (a.group === 'Scheduled') return h('span', { class: `pill ${g ? lookOfGroup(g)[1] : 'amber'}` }, g ? `${g.name} times` : 'At set times');
  return h('span', { class: 'pill blocked' }, 'Blocked');
}

let appsTab = 'apps'; // which of the two lists the tab opens
const appsTop = which => {
  appsTab = which;
  const part = (key, label) => h('button', { class: key === which ? 'on' : '', 'aria-pressed': String(key === which), 'data-key': `list-${key}`, onclick: () => { history.replaceState(null, '', `#${key}`); show(key); } }, label);
  return [title('Apps and websites'), h('div', { class: 'seg', role: 'group', 'aria-label': 'Which list' }, part('apps', 'Apps'), part('websites', 'Websites'))];
};

/** A search box, filters and a list, which are filled in by drawList. */
const listParts = (label, value, oninput, extra) => [
  h('label', { class: 'field find' }, h('span', {}, label), h('input', { type: 'search', value, placeholder: label, 'data-key': 'find', enterkeyhint: 'search', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false', oninput: e => oninput(e.target.value), ...extra })),
  h('div', { id: 'filters', class: 'filters', role: 'group', 'aria-label': 'Show' }),
  h('div', { id: 'to-sort' }),
  h('ul', { id: 'list', class: 'card list apps' }),
];

/** Draws the list again without touching the search box, so nobody is interrupted while typing. */
function drawList({ all, waiting, filters, filter, setFilter, found, row, extra, empty, toSort }) {
  const list = document.getElementById('list');
  if (!list) return;
  const focused = document.activeElement?.dataset.key;
  if (!all) { list.replaceChildren(h('li', { class: 'quiet' }, waiting ?? (online() ? 'Waiting for the list from the PC…' : `${pcName()} is offline. The list shows once it’s back.`))); return; }
  const fresh = all.filter(x => x.isNew);
  document.getElementById('filters').replaceChildren(...filters.filter(([key]) => key !== 'new' || filter === 'new' || (fresh.length && !toSort)).map(([key, label]) =>
    h('button', { class: key === filter ? 'chip on' : 'chip', 'aria-pressed': String(key === filter), 'data-key': `f-${key}`, onclick: () => setFilter(key) }, label)));
  document.getElementById('to-sort').replaceChildren(...(fresh.length && filter !== 'new' && toSort ? [h('button', { class: 'card to-sort', 'data-key': 'to-sort', onclick: () => setFilter('new') }, tile('help', 'amber'),
    h('span', { class: 'grow' }, h('b', {}, `${fresh.length} new ${fresh.length === 1 ? 'app' : 'apps'} to sort`), h('small', {}, fresh.length === 1 ? `${fresh[0].name} is ${fresh[0].group === 'Always' ? 'open' : 'closed'} until you choose.` : `${both(fresh.slice(0, 2).map(x => x.name).concat(fresh.length > 2 ? [`${fresh.length - 2} more`] : []))}`)), icon('chevron', 'end'))] : []));
  const test = filters.find(f => f[0] === filter)[2];
  const shown = all.filter(x => test(x) && found(x)).sort((a, b) => !!b.isList - !!a.isList || a.name.localeCompare(b.name));
  list.replaceChildren(...(extra ? [extra] : []), ...shown.map(x => h('li', {}, row(x))));
  if (!list.children.length) list.append(h('li', { class: 'quiet' }, empty));
  if (focused) root.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
}

function apps() {
  setTimeout(drawApps);
  return [appsTop('apps'), listParts('Find an app', search, text => { search = text; drawApps(); })];
}

function drawApps() {
  const query = search.trim().toLowerCase();
  drawList({
    all: pc.data.apps?.apps, filters: FILTERS, filter, setFilter: key => { filter = key; drawApps(); },
    found: a => `${a.name} ${a.exe}`.toLowerCase().includes(query),
    row: a => h('button', { 'data-key': `app-${a.id}`, onclick: () => chooseGroup(a, { do: 'setAppGroup', app: a.id }) },
      tile(...lookOf(a)), h('span', { class: 'name' }, a.name), pill(a), icon('chevron', 'end')),
    toSort: true,
    empty: query ? 'No apps match that.' : 'No apps here.',
  });
}

/** Asks which group an app or website goes in, then sends the command with the answer. */
function chooseGroup(item, command, more) {
  const sorted = !item.isNew && !item.list; // It has a choice of its own to show.
  const option = (label, hint, on, group, groupId) => h('li', {}, h('button', { class: on ? 'on' : '', 'aria-pressed': String(on), onclick: busy(async () => {
    closeSheet();
    await tell({ ...command, group, groupId }, `${item.name}: ${label.toLowerCase()}.`);
  }) }, h('span', {}, label, h('small', {}, hint)), on && icon('check', 'end')));
  sheet(item.name, [item.exe && h('p', { class: 'quiet' }, item.exe), h('ul', { class: 'pick' },
    option('Always allowed', 'Works at any time, and in homework mode unless you turn that off.', sorted && item.group === 'Always', 'Always'),
    (now()?.groups ?? []).map(g => option(g.always ? g.name : `${g.name} times`, g.always ? 'Works at any time, like the rest of this group.' : `Works when ${g.name} is allowed on the Times page.`, sorted && item.group === 'Scheduled' && item.groupId === g.id, 'Scheduled', g.id)),
    option('Blocked', 'Only works when you allow it.', sorted && item.group === 'Blocked', 'Blocked')), worksInHomework(item, command), more]);
}
/** The same choice as on the Homework page on the PC, for one app, website or ready-made group. */
function worksInHomework(item, { app, site }) {
  if (!now()?.settings || item.isNew || (item.serious && !item.homework)) return null;
  return h('div', { class: 'list in-sheet' }, switchRow('item-homework', 'Works during homework', item.homework ? 'Also while homework mode is on.' : 'Closed while homework mode is on.', item.homework, busy(async () => {
    closeSheet();
    if (!item.homework && !await sure(`Allow ${item.name} during homework?`, 'It then works while homework mode is on.', 'Allow it', false)) return;
    await tell({ do: 'setHomeworkItem', app, site, on: !item.homework }, item.homework ? `${item.name} is closed during homework.` : `${item.name} works during homework.`);
  })));
}

// ---------- Websites ----------

const SITE_FILTERS = [...FILTERS, ['lists', 'Lists', s => s.isList]];

function websites() {
  setTimeout(drawSites);
  return [appsTop('websites'), h('div', { id: 'site-rules' }),
    listParts('Find or add a website', siteSearch, text => { siteSearch = text; drawSites(); }, {
      inputmode: 'url', autocorrect: 'off', placeholder: 'example.com', enterkeyhint: 'done', onkeydown: e => {
        if (e.key !== 'Enter') return;
        e.preventDefault(); // Or the same key press closes the sheet that this opens.
        document.querySelector('[data-key=add-site]')?.click();
      },
    })];
}

/** The website in what was typed or pasted: "youtube.com" from "https://www.youtube.com/watch?v=1". Null for ordinary words. */
function siteIn(text) {
  const host = text.trim().toLowerCase().replace(/^https?:\/\//, '').split(/[/?#]/)[0].replace(/:\d+$/, '').replace(/^www\./, '').replace(/\.$/, '');
  return /^[^\s.]+(\.[^\s.]+)*\.[^\s.\d][^\s.]+$/.test(host) ? host : null;
}

function drawSites() {
  const data = pc.data.sites;
  const card = document.getElementById('site-rules');
  if (!card) return;
  card.replaceChildren(...(data && !data.on ? [h('section', { class: 'card warn' }, h('h2', {}, 'The website rules are off'), h('p', {}, 'Every website works, whatever this list says.'), h('button', { class: 'secondary', 'data-key': 'to-browsing', onclick: () => show('browsing') }, 'Turn them on in Settings'))] : []));
  const typed = siteIn(siteSearch);
  const query = typed ?? siteSearch.trim().toLowerCase();
  const all = data && [
    ...data.lists.map(l => ({ ...l, isList: true, small: l.count ? `Group of ${l.count.toLocaleString('en-GB')} websites` : 'Ready-made group' })),
    ...data.sites.map(s => ({ ...s, isNew: !s.rule && !s.list, small: s.list ? `In the group ${s.list}` : s.domains })),
  ];
  const listed = all?.some(s => s.site === typed || s.domains?.split(', ').includes(typed));
  drawList({
    // PCs from before websites were in this app don't send how long extra time can be either.
    all, waiting: now() && !now().maxMinutes ? `Update FocusCollie on ${pcName()} to see its websites here.` : null,
    filters: SITE_FILTERS, filter: siteFilter, setFilter: key => { siteFilter = key; drawSites(); },
    found: s => `${s.name} ${s.site} ${s.domains ?? ''}`.toLowerCase().includes(query),
    row: s => h('button', { 'data-key': `site-${s.site}`, onclick: () => chooseSite(s) },
      tile(...(s.isList ? ['globe', 'blue'] : lookOf(s))), h('span', { class: 'name' }, s.name, s.small && s.small !== s.name && h('small', {}, s.small)), pill(s), icon('chevron', 'end')),
    extra: typed && !listed && h('li', {}, h('button', { 'data-key': 'add-site', onclick: () => chooseSite({ site: typed, name: typed, isNew: true }) },
      icon('add'), h('span', { class: 'name' }, `Add ${typed}`), icon('chevron', 'end'))),
    empty: query ? 'No websites match that. To add one, type its whole address, such as example.com.' : 'No websites here.',
  });
}

const chooseSite = s => chooseGroup(s, { do: 'setSiteGroup', site: s.site }, [
  now()?.settings && !s.isList && !s.isNew && h('button', { class: 'link', 'data-key': 'site-limit', onclick: () => {
    const limits = openRules()?.now.siteLimits ?? [], own = limits.find(l => l.site === s.site || s.domains?.split(', ').includes(l.site));
    limitSheet(s.site, s.name, own);
  } }, 'Set a daily limit'),
  s.rule && h('button', { class: 'link danger', onclick: busy(async () => {
    closeSheet();
    await tell({ do: 'removeSite', rule: s.rule }, `${s.name} is off the list.`);
  }) }, 'Take off the list')]);

function siteRules(data) {
  const blocked = data.defaultGroup === 'Blocked';
  const listed = data.otherBrowsers.join(' and ');
  const canBlock = data.otherBrowsersBlocked !== undefined; // PCs before 0.7.8 always block other browsers while the rules are on.
  const othersOpen = data.otherBrowsersBlocked === false && !unlistedBlocked();
  const others = canBlock ? '' : listed ? ` You’ve allowed ${listed}, where the rules don’t work.` : ' Other browsers are blocked.';
  const [such, named] = data.firefox ? ['Opera', 'Chrome, Edge, Brave and Firefox'] : ['Firefox', 'Chrome, Edge and Brave'];
  const all = data.firefox ? 'Opera and others' : 'Firefox, Opera and others';
  const hint = !data.on ? 'Off. Every website works.' : !now()?.enabled ? 'On, but blocking is off, so nothing is blocked.' : data.problem ?? `On, in ${named}.${others}`;
  return h('section', { class: 'card list' },
    toggle('site-switch', 'Website rules', hint, data.on, busy(async () => {
      const words = data.on ? `Every website will work on ${pcName()} until you turn them back on.` : [
        blocked && 'Every website that isn’t on the list will be blocked, so check that the ones needed for homework are allowed.',
        listed ? `You have allowed ${listed}, where website rules don’t work.` : othersOpen && `Other browsers, such as ${such}, are allowed, and website rules don’t work in them.`].filter(Boolean).join(' ');
      const [name, yes] = [`Turn website rules ${data.on ? 'off' : 'on'}?`, `Turn website rules ${data.on ? 'off' : 'on'}`];
      if (words && !await (data.on ? certain(name, words, yes) : confirm(name, words, yes, false))) return;
      await tell({ do: 'setWebsites', on: !data.on }, `Website rules are ${data.on ? 'off' : 'on'}.`);
    })),
    canBlock && toggle('other-browsers', 'Block other browsers', [data.otherBrowsersBlocked ? 'On.' : 'Off.',
      !now()?.enabled ? 'Blocking is off, so they open for now.' : othersOpen ? `${all} open, and website rules don’t work in them.`
        : data.otherBrowsersBlocked ? `Website rules don’t work in ${all}.${data.firefox ? ' Firefox is blocked until you allow it.' : ''}` : 'They’re still blocked, because unsorted apps are.',
      listed && !othersOpen && `You’ve allowed ${listed}.`].filter(Boolean).join(' '), data.otherBrowsersBlocked, busy(async () => {
      const off = data.otherBrowsersBlocked;
      if (off && !await certain('Stop blocking other browsers?', `Website rules don’t work in ${all}, so any website can be opened there.${unlistedBlocked() ? ' They stay blocked while unsorted apps are.' : ''}`, 'Stop blocking them')) return;
      await tell({ do: 'setOtherBrowsers', on: !off }, !off ? 'Other browsers are blocked.' : unlistedBlocked() ? 'Turned off. They’re still blocked, because unsorted apps are.' : 'Other browsers now open.');
    })));
}

function chooseSiteDefault(data) {
  const option = (group, label, hint) => h('li', {}, h('button', { class: data.defaultGroup === group ? 'on' : '', 'aria-pressed': String(data.defaultGroup === group), onclick: busy(async () => {
    closeSheet();
    if (group === 'Always' && data.defaultGroup !== group && !await sure('Allow unsorted websites?', 'Every website you haven’t blocked or set times for will work.', 'Allow them')) return;
    await tell({ do: 'setSiteDefault', group }, `Unsorted websites are now ${label.toLowerCase()}.`);
  }) }, h('span', {}, label, h('small', {}, hint)), data.defaultGroup === group && icon('check', 'end')));
  sheet('New websites', h('ul', { class: 'pick' },
    option('Blocked', 'Stricter. Only websites on the list work.'), option('Always', 'Allowed', 'Only websites and groups you block or set times for are limited.')));
}

// ---------- Settings ----------

const toggle = (key, label, hint, on, act) => switchRow(key, label, hint, on, act);

/** How the PC's last check of itself went. PCs before this send nothing about it. */
function selfCheck(check) {
  if (!check) return null;
  const wrong = check.lines?.some(l => !l.ok);
  return h('section', { class: 'card', 'data-key': 'self-check' }, h('h2', {}, 'Is FocusCollie working?'),
    h('p', { class: wrong ? 'error' : 'quiet' }, `${check.summary}${check.at ? ` Checked ${day(check.at) === 'Today' ? '' : `${day(check.at)} `}at ${time(check.at)}.` : ''}`),
    check.lines?.length > 0 && h('ul', { class: 'rows' }, check.lines.map(l => h('li', {}, h('span', { class: 'grow' }, l.name), h('span', { class: l.ok ? 'quiet' : 'error' }, l.said)))),
    h('button', { class: 'secondary', 'data-key': 'check-self', disabled: check.running, onclick: busy(() => tell({ do: 'checkSelfNow' }, `${pcName()} is checking. It takes a few seconds.`)) }, check.running ? 'Checking…' : 'Check now'));
}

/** Only betas have a fourth number. */
const versionName = version => /^\d+\.\d+\.\d+\.[1-9]/.test(version) ? `${version} (beta)` : version;

function settings() {
  const s = now();
  if (!s) return [title('Settings'), h('p', { class: 'quiet' }, 'Waiting for the PC…')];
  const wrong = s.check?.lines?.some(l => !l.ok), mine = s.phones.find(p => p.you), rules = openRules()?.now;
  const go = name => () => show(name);
  const browsing = !pc.data.sites ? null : !pc.data.sites.on ? 'Website rules are off' : rules ? `Safe search ${rules.websites.safeSearch ? 'on' : 'off'}, AI answers ${rules.websites.noAiAnswers ? 'off' : 'on'}` : 'Website rules are on';
  return [
    title('Settings'),
    s.check && h('section', { class: 'card list' }, line('working', tile(wrong ? 'help' : 'shield', wrong ? 'red' : 'teal'), wrong ? 'Something needs a look' : s.check.lines?.length ? 'Everything is working' : 'Is FocusCollie working?', s.check.at ? `Checked ${day(s.check.at) === 'Today' ? '' : `${day(s.check.at)} `}at ${time(s.check.at)} on ${pcName()}` : s.check.summary, go('working'))),
    h('section', { class: 'card list' },
      switchRow('blocking', 'Blocking', s.enabled ? 'On. Your rules apply.' : 'Off. Every app works.', s.enabled, busy(async () => {
        if (s.enabled && !await certain('Turn blocking off?', `Every app will work on ${pcName()} until you turn it back on.`, 'Turn blocking off')) return;
        await tell({ do: 'setEnabled', on: !s.enabled }, s.enabled ? 'Blocking is off.' : 'Blocking is on.');
      }), tile('shield', 'teal')),
      line('unsorted', tile('apps', 'purple'), 'New apps and websites', s.defaultGroup === 'Blocked' ? 'Closed until you sort them' : 'Open unless you block them', go('unsorted')),
      line('browsing', tile('globe', 'blue'), 'Safer browsing', browsing, go('browsing')),
      rules && line('notice', tile('clock', 'amber'), 'Warning before closing', `${rules.notice} minutes`, chooseNotice)),
    shareCard(),
    h('section', { class: 'card list' },
      line('alerts', tile('bell', 'pink'), 'Alerts on this phone', !canAlert() ? 'Not on this phone yet' : alertsOn() && mine?.alerts ? `Requests${mine.week ? ' and the weekly summary' : ''}` : 'Off', go('alerts')),
      line('phones', tile('phone', 'orange'), 'Phones', s.phones.length === 1 ? 'Only this one' : `${s.phones.length} can control ${pcName()}`, go('phones')),
      line('pins', tile('lock', 'grey'), 'PINs', s.pinOff ? 'The PC PIN is turned off' : s.parentAccount ? 'And the password of your Windows account' : 'For this phone and for the PC', go('pins'))),
    h('section', { class: 'card list' }, line('help', tile('help', 'grey'), 'Help and updates', s.update ?? `FocusCollie ${versionName(s.version)}`, go('help'))),
    h('section', { class: 'card' }, h('h2', {}, 'This phone'),
      h('button', { class: 'secondary', 'data-key': 'another', onclick: () => scan() }, 'Connect another PC'),
      h('button', { class: 'link danger', 'data-key': 'leave', onclick: busy(async () => {
        if (!await confirm(`Disconnect from ${pcName()}?`, 'To connect again you’ll need the code from the PC.', 'Disconnect')) return;
        const target = pc;
        try { await leave(target); } catch { toast('Couldn’t reach focusguard.uk. Try again when you’re online.', true); return; }
        pcs = pcs.filter(p => p !== target);
        pc = pcs[0] ?? null;
        if (!pc) await clearLock();
        badge();
        show(pc ? 'home' : 'welcome');
      }) }, `Disconnect from ${pcName()}`)),
    h('p', { class: 'quiet small-print' }, `FocusCollie ${s.version} on ${s.pc}. Messages between this phone and the PC are encrypted, so focusguard.uk can’t read them.`),
  ];
}

const waitingPage = (from, name) => [subpage(from, name), h('p', { class: 'quiet' }, 'Waiting for the PC…')];

function working() {
  const s = now();
  if (!s) return waitingPage('settings', 'Is FocusCollie working?');
  return [subpage('settings', 'Is FocusCollie working?', tile('shield', 'teal')), selfCheck(s.check), reportCard()];
}

function unsorted() {
  const s = now(), data = pc.data.sites;
  if (!s) return waitingPage('settings', 'New apps and websites');
  const radio = (value, label, hint) => h('label', { class: 'radio' }, h('input', { type: 'radio', name: 'unlisted', value, checked: s.defaultGroup === value, 'data-key': `d-${value}`,
    onchange: async () => { if ((value === 'Always' && !await sure('Allow unsorted apps?', 'Every app you haven’t blocked or set times for will work.', 'Allow them')) || !await tell({ do: 'setDefaultGroup', group: value }, value === 'Always' ? 'Unsorted apps are now allowed.' : 'Unsorted apps are now blocked.')) refresh(); } }), h('span', {}, h('b', {}, label), h('small', {}, hint)));
  return [subpage('settings', 'New apps and websites', tile('apps', 'purple')),
    h('fieldset', { class: 'card' }, h('legend', {}, 'Apps that aren’t on any list'), radio('Blocked', 'Blocked', 'Stricter. New apps wait for you to sort them.'), radio('Always', 'Allowed', 'Only apps you block or set times for are limited.')),
    data && h('section', { class: 'card list' }, line('site-default', null, 'Websites that aren’t on any list', data.defaultGroup === 'Blocked' ? 'Blocked' : 'Allowed', () => chooseSiteDefault(data))),
    s.autoSort !== undefined && h('section', { class: 'card list' }, switchRow('auto-sort', 'Sort new apps for me', s.autoSort ? 'Games, videos and other apps FocusCollie knows go in their group by themselves.' : 'Every new app waits for you.', s.autoSort, busy(async () => {
      if (s.autoSort || await sure('Sort new apps for you?', 'Apps FocusCollie knows then work at the times of their group, without asking you first.', 'Turn it on', false)) await tell({ do: 'setAutoSort', on: !s.autoSort }, s.autoSort ? 'New apps now wait for you.' : 'New apps are sorted for you.');
    })))];
}

function browsing() {
  const data = pc.data.sites;
  if (!data) return waitingPage('settings', 'Safer browsing');
  const base = openRules(), w = base?.now.websites;
  /** Turning protection off needs the phone PIN. */
  const choice = (key, label, hint, on, off, done) => switchRow(key, label, hint, on, busy(async () => {
    if (on && !await sure(off[0], off[1], 'Turn it off')) return;
    await saveRules(base, { websites: { ...w, [key]: !on } }, done(!on));
  }));
  return [subpage('settings', 'Safer browsing', tile('globe', 'blue')), siteRules(data),
    w ? h('section', { class: 'card list' },
      choice('safeSearch', 'Safe search', 'Google, Bing and YouTube leave out adult results.', w.safeSearch, ['Turn safe search off?', 'Searches can then show adult results.'], on => `Safe search is ${on ? 'on' : 'off'}.`),
      choice('noAiAnswers', 'Google without AI answers', 'Searches show websites, not a ready-made answer.', w.noAiAnswers, ['Show AI answers again?', 'Google can then answer homework questions by itself.'], on => on ? 'Google shows no AI answers.' : 'Google can show AI answers.'),
      choice('browserGamesOff', 'Block the browsers’ own games', 'Such as the dinosaur in Chrome and surfing in Edge.', w.browserGamesOff, ['Allow the browsers’ own games?', 'They work without a connection, at any time.'], on => `The browsers’ own games are ${on ? 'blocked' : 'allowed'}.`)) : notReady(),
    w && !data.on && h('p', { class: 'quiet' }, 'These only count while the website rules are on.')];
}

function chooseNotice() {
  const base = openRules();
  sheet('Warning before closing', [h('p', { class: 'quiet' }, `How long before something closes ${child() ?? 'your child'} is first told.`), h('ul', { class: 'pick' }, [5, 10, 15, 20].map(m => h('li', {}, h('button', { class: m === base.now.notice ? 'on' : '', 'aria-pressed': String(m === base.now.notice), 'data-key': `notice-${m}`, onclick: busy(async () => {
    closeSheet();
    if (m !== base.now.notice) await saveRules(base, { notice: m }, `The warning is ${m} minutes before.`);
  }) }, `${m} minutes`, m === base.now.notice && icon('check', 'end')))))]);
}

function alertsPage() {
  const s = now(), mine = s?.phones.find(p => p.you);
  if (!s) return waitingPage('settings', 'Alerts on this phone');
  return [subpage('settings', 'Alerts on this phone', tile('bell', 'pink')),
    h('section', { class: 'card list' },
      canAlert()
        ? toggle('alerts', 'Alerts on this phone', `When ${child() ?? 'your child'} asks for more time.`, alertsOn() && mine?.alerts, busy(async () => {
          if (!(alertsOn() && mine?.alerts)) await turnOnAlerts();
          else if (await sure('Turn alerts off?', 'This phone won’t be told about requests, or if something happens to FocusCollie on the PC.', 'Turn alerts off')) await turnOffAlerts();
          refresh();
        }))
        : h('div', { class: 'line' }, h('div', { class: 'grow' }, h('b', {}, 'Alerts on this phone'), h('small', {}, iPhone ? 'Add FocusCollie to your Home Screen to get alerts. This needs iOS 16.4 or later.' : 'This browser can’t show alerts. Try Chrome.'))),
      alertsOn() && mine?.alerts && mine.changes !== undefined && toggle('change-alerts', 'Tell me what FocusCollie changes', 'At most one a day, when it sorts an app or updates by itself.', mine.changes, busy(async () => {
        if (mine.changes && !await sure('Turn these off?', 'You can still see what changed in Activity.', 'Turn off')) return;
        await tell({ do: 'setChangeAlerts', on: !mine.changes }, mine.changes ? 'You won’t be told about changes.' : 'You’ll be told about changes, at most once a day.');
      })),
      alertsOn() && mine?.alerts && mine.week !== undefined && toggle('week-alerts', 'Weekly summary', 'On Sunday evening: time used, what was closed and what was asked for.', mine.week, busy(async () => {
        await tell({ do: 'setWeekAlerts', on: !mine.week }, mine.week ? 'You won’t get the weekly summary. You can still see the week on Home.' : 'You’ll get the weekly summary on Sunday evenings.');
      })),
      alertsOn() && mine?.alerts && mine.away !== undefined && toggle('away-alerts', 'PC off for 2 days', 'In case it was used while something kept FocusCollie offline. Turn this off for holidays.', mine.away, busy(async () => {
        await tell({ do: 'setAwayAlerts', on: !mine.away }, mine.away ? 'You won’t be told when the PC is off for 2 days.' : 'You’ll be told when the PC hasn’t been heard from for 2 days.');
      })))];
}

function phones() {
  const s = now();
  if (!s) return waitingPage('settings', 'Phones');
  return [subpage('settings', 'Phones', tile('phone', 'orange')),
    h('section', { class: 'card' },
      h('ul', { class: 'rows' }, s.phones.map(p => h('li', {}, icon('phone'), h('span', { class: 'grow' }, p.name, p.you && h('span', { class: 'pill you' }, 'This phone')),
        !p.you && h('button', { class: 'link danger', 'data-key': `rm-${p.id}`, 'aria-label': `Remove ${p.name}`, onclick: busy(async () => {
          if (await certain(`Remove ${p.name}?`, `It won’t be able to control ${pcName()} any more.`, 'Remove phone')) await tell({ do: 'removePhone', phone: p.id }, `${p.name} removed.`);
        }) }, 'Remove')))),
      h('button', { class: 'secondary', 'data-key': 'invite', onclick: askInvite }, 'Add another parent’s phone')),
  ];
}

function pins() {
  const s = now();
  if (!s) return waitingPage('settings', 'PINs');
  return [subpage('settings', 'PINs', tile('lock', 'grey')),
    s.parentLock && h('section', { class: 'card list' }, switchRow('pin-off', 'PC PIN works', s.pinOff ? 'Turned off. Nobody can use it at the PC, not even with the right number.' : `It opens the Parent panel on ${pcName()}.`, !s.pinOff, busy(s.pinOff ? pinOn : pinOff))),
    h('section', { class: 'card' }, h('h2', {}, 'Change a PIN'),
      h('p', { class: 'quiet' }, `The PC PIN opens the Parent panel on ${pcName()}. The phone PIN opens this app.`),
      pinWays(),
      h('button', { class: 'secondary', 'data-key': 'pc-pin', onclick: changePcPin }, 'Change PC PIN'),
      h('button', { class: 'secondary', 'data-key': 'phone-pin', onclick: changePhonePin }, 'Change phone PIN'),
      (faceReady || faceOn()) && toggle('face', `Unlock with ${FACE}`, FACE_NOTE, faceOn(), faceOn() ? async () => { await turnOffFace(); refresh(); } : askFacePin)),
    s.parentAccount && h('section', { class: 'card' }, h('h2', {}, 'Your Windows account'),
      h('p', { class: 'quiet' }, `${s.parentAccount.name} is your account on ${pcName()}, and ${both(s.parentAccount.children)} ${s.parentAccount.children.length > 1 ? 'have ordinary accounts' : 'has an ordinary one'}.${s.parentAccount.from ? ` This phone can set its password from ${dayAndTime(s.parentAccount.from)}, a week after it was connected.` : ''}`),
      !s.parentAccount.from && h('button', { class: 'secondary', 'data-key': 'account-password', onclick: changeAccountPassword }, `New password for ${s.parentAccount.name}`)),
  ];
}

function help() {
  const s = now();
  if (!s) return waitingPage('settings', 'Help and updates');
  return [subpage('settings', 'Help and updates', tile('help', 'grey')),
    // PCs before this could be asked send no "update".
    s.update !== undefined && h('section', { class: 'card' }, h('h2', {}, 'Updates'),
      h('p', { class: 'quiet' }, `${pcName()} has FocusCollie ${versionName(s.version)}. ${s.update}`),
      h('button', { class: 'secondary', 'data-key': 'check-updates', onclick: busy(() => tell({ do: 'checkForUpdates' }, `${pcName()} is looking for updates. If there is one, it installs by itself.`)) }, 'Check for updates')),
    reportCard(),
    h('section', { class: 'card' }, h('h2', {}, 'Questions'), h('p', { class: 'quiet' }, h('a', { href: 'https://focuscollie.uk/', target: '_blank', rel: 'noopener' }, 'focuscollie.uk'), ' explains everything, and has a way to write to us.')),
  ];
}

// ---------- Changing the PC's rules ----------

/** The rules of the PC on screen as they are now, to change a copy of. Null when this app can't read them. */
function openRules() {
  const rules = pc.data.rules;
  return now()?.settings && understood(rules) && canPack() ? { pc, now: structuredClone(rulesOf(pc)), actual: rules.parts, prints: rules.prints, v: pc.v.rules } : null;
}
/** Why the times can't be set here, or null. */
function notReady() {
  const rules = pc.data.rules, say = (head, words) => h('section', { class: 'card warn', 'data-key': 'not-ready' }, h('h2', {}, head), h('p', {}, words));
  if (!now()) return h('p', { class: 'quiet' }, 'Waiting for the PC…');
  if (!canPack()) return say('This phone is too old', 'Setting times needs a newer version of this phone’s browser. On an iPhone that is iOS 16.4 or later.');
  if (!now().settings) return say(`${pcName()} needs an update first`, 'With the next version of FocusCollie there, you can set the times here. It updates by itself, or you can look for it under Settings, Help and updates. Until then you set them on the PC.');
  if (rules?.tooBig) return say('Too many websites', 'This PC’s list of websites is too long for this phone. Change the times in the Parent panel on the PC, or remove some websites there.');
  if (!rules?.parts) return h('p', { class: 'quiet' }, online() ? 'Waiting for the times from the PC…' : `${pcName()} is offline. The times show once it’s back.`);
  return understood(rules) ? null : say('Update FocusCollie first', 'The PC and this phone have different versions. Look for updates under Settings, Help and updates. Then close this app and open it again.');
}

/**
 * Puts these parts in place of the PC's own, if nobody changed them there meanwhile. PCs with the same rules get them too,
 * unless theirs were different already: then the parent is asked about that first, as always. True once the PC has them.
 */
async function saveRules(base, parts, done) {
  const target = base.pc, keys = Object.keys(parts);
  if (!keys.length) return true;
  const others = sharers(target).filter(p => understood(p.data.rules) && keys.every(key => JSON.stringify(rulesOf(p)[key]) === JSON.stringify(base.now[key])));
  const set = [target, ...others], shown = new Map(set.map(p => [p, p === target ? base : { now: rulesOf(p), actual: p.data.rules.parts, prints: p.data.rules.prints, v: p.v.rules }]));
  const locked = parts.hours?.on ? set.filter(p => p.data.rules.locks?.length) : [];
  for (const p of locked) if (!await certain('Lock every account?', lockWords(p), 'Turn on')) return false;
  return useRules(set, shown, parts, locked, done);
}
const lockWords = p => `FocusCollie limits every account on ${pcName(p)} (${p.data.rules.locks.join(', ')}), so outside these times they will all lock, including yours if you use one of them. You can still get in by typing your PIN after signing in, or from a connected phone.`;

// ---------- One set of rules for several PCs ----------

/** The other PCs that have the same rules as this one, as far as this phone is connected to them. */
const sharers = (p = pc) => { const set = p?.data.now?.sharing?.set; return set ? pcs.filter(o => o !== p && o.data.now?.sharing?.set === set) : []; };
/** A PC's rules, or as they will be once it is on and has had what is waiting for it. */
const rulesOf = p => ({ ...p.data.rules.parts, ...(p.queued && Date.now() < p.queued.until ? p.queued.parts : null) });
/** What the ready-made groups of websites are called. */
const listNames = () => Object.fromEntries(pcs.flatMap(p => p.data.sites?.lists ?? []).map(l => [l.site.replace(/^group:/, ''), l.name]));
const readable = set => set.every(p => understood(p.data.rules));
/** The parts that aren't the same on all of them. */
function unlike(set) {
  const names = listNames();
  const keys = new Set(set.slice(1).flatMap(p => differences(rulesOf(set[0]), rulesOf(p), names)).map(d => d.key));
  return [...keys];
}

function rulesDiffer() {
  const set = [pc, ...sharers()];
  if (set.length < 2) return null;
  const big = set.some(p => p.data.rules?.tooBig);
  if (!big && (!set.every(p => p.data.rules?.parts) || (readable(set) && !unlike(set).length))) return null;
  return h('button', { class: 'ask', 'data-key': 'rules-differ', onclick: compareRules }, icon('settings'), h('span', {}, `${big ? 'This phone can’t compare the rules on' : 'The rules aren’t the same on'} ${both(set.map(p => pcName(p)))}`), icon('chevron', 'end'));
}

/** Shows everything that is different, and uses what the parent chooses for each part. */
function compareRules(from) {
  const set = pcs.filter(p => p === pc || sharers().includes(p));
  const big = set.filter(p => p.data.rules?.tooBig);
  if (big.length) {
    sheet('Too many websites', h('p', {}, `${both(big.map(p => pcName(p)))} ${big.length > 1 ? 'have' : 'has'} too many websites on its list for this phone to compare. Remove some there under Rules for websites, then try again.`));
    return;
  }
  const quiet = set.filter(p => !p.data.rules?.parts);
  if (quiet.length) { toast(`No rules from ${both(quiet.map(p => pcName(p)))} yet. Look here again in a minute, with every PC on.`, true); return; }
  if (!readable(set)) {
    sheet('Update FocusCollie first', h('p', {}, 'These PCs and this phone have different versions of FocusCollie, so this phone can’t show you everything that’s different. Open Settings and tap Check for updates on each PC. Then close this app and open it again.'));
    return;
  }
  const names = listNames();
  const chosen = new Map(unlike(set).map(key => [key, (set.includes(from) ? from : newest(key, set)) ?? pc]));
  if (!chosen.size) { toast('The rules are the same on all of them.'); return; }
  const shown = new Map(set.map(p => [p, { print: JSON.stringify(p.data.rules.parts), now: rulesOf(p), actual: p.data.rules.parts, prints: p.data.rules.prints, v: p.v.rules }]));
  /** What every PC would have, for the parts that are different. The websites and the extra time go with the groups that were chosen. */
  const wanted = () => {
    const groups = shown.get(chosen.get('groups') ?? pc).now.groups;
    return Object.fromEntries([...chosen].map(([key, source]) => [key, fit(key, shown.get(source).now[key], shown.get(source).now.groups, groups)]));
  };
  const body = h('div', { class: 'compare' });
  const titles = new Map(set.flatMap(p => set.flatMap(o => differences(shown.get(p).now, shown.get(o).now, names))).map(d => [d.key, d.name]));
  const draw = () => body.replaceChildren(...[...chosen].flatMap(([key, source]) => {
    // Also the PC they come from: a group that isn't kept changes the websites there.
    const all = wanted();
    const parts = set.map(p => [p, differences(shown.get(p).now, { ...shown.get(p).now, ...all }, names).find(d => d.key === key)]).filter(([, d]) => d);
    const title = titles.get(key);
    return !title ? [] : [h('section', { class: 'part', 'data-part': key }, h('h3', {}, title),
      h('fieldset', { class: 'chips' }, h('legend', {}, 'Use the ones from'), set.map(p => h('button', { type: 'button', class: p === source ? 'chip on' : 'chip', 'aria-pressed': String(p === source), 'data-key': `from-${key}-${p.id}`,
        onclick: () => { chosen.set(key, p); draw(); } }, p.data.now.pc))),
      parts.map(([p, d]) => [h('p', { class: 'quiet' }, `${d.lines.length} ${d.lines.length === 1 ? 'change' : 'changes'} on ${pcName(p)}`),
        h('ul', { class: 'changes' }, d.lines.map(l => h('li', {}, h('b', {}, l.name), h('small', {}, `Now ${l.was}`), h('small', {}, `Becomes ${l.becomes}`))))]))];
  }));
  draw();
  sheet('What’s different', [h('p', { class: 'quiet' }, 'Nothing changes until you say so. Choose which PC’s rules to use, then check what changes on the others.'), body,
    h('button', { class: 'primary', 'data-key': 'use-rules', onclick: busy(async () => {
      closeSheet();
      if (!await sure('Use these rules?', `${both(set.map(p => pcName(p)))} will have the same rules.`, 'Use these rules', false)) return;
      const all = wanted();
      // The PC asks this too when account hours are set there.
      const locked = set.filter(p => p.data.rules.locks?.length && toSend(shown.get(p), all).hours?.on);
      for (const p of locked) {
        if (!await certain('Turn account hours on?', lockWords(p), 'Turn on')) return;
      }
      await useRules(set, shown, all, locked);
    }) }, 'Use these rules')]);
}

/** The relay takes 60,000 characters, once this is sealed. */
const MOST_RULES = 44_000;
/** The parts that a PC hasn't got yet, with what was already waiting for it. */
function toSend({ actual, now }, wanted) {
  const all = { ...now, ...wanted };
  return Object.fromEntries(Object.keys(actual).filter(key => JSON.stringify(all[key]) !== JSON.stringify(actual[key])).map(key => [key, all[key]]));
}
/** Sends each PC the parts that it hasn't got yet. True once the first one has them. */
async function useRules(set, shown, wanted, locked, done = null) {
  const words = [], has = [];
  let failed = false;
  await Promise.all(set.map(async p => {
    const { prints, v } = shown.get(p), shared = p.data.now.sharing?.set;
    const parts = toSend(shown.get(p), wanted);
    if (!Object.keys(parts).length) { has.push(p); return; }
    const newRules = await pack(parts);
    if (newRules.length > MOST_RULES) { failed = true; words.push(`${pcName(p)} can’t get that many websites at once, so nothing changed there.`); return; }
    const until = shared && Math.round(Date.now() + (p.clock ?? 0)) + 14 * 86_400_000 - 60_000;
    let problem = null;
    const result = await tellOne({ do: 'useRules', set: shared, newRules, confirmed: locked.includes(p) || undefined, saw: Object.fromEntries(Object.keys(parts).map(key => [key, prints[key]])), until }, null, p, (text, bad) => { problem = [text, bad]; if (done && p === set[0] && !bad) toast(text, false, RESULT_WAIT); });
    if (result) {
      // Its rules come straight after its answer. What is shown next has to have them.
      for (const end = Date.now() + 6000; p.v.rules === v && Date.now() < end;) { await new Promise(r => setTimeout(r, 400)); await check(p); }
      has.push(p);
      if (!done) words.push(`${pcName(p)} has the new rules.`);
      return;
    }
    // Refused because it was changed there: the page can only start again from what it is now.
    if (done && problem?.[1]) for (const end = Date.now() + 4000; p.v.rules === v && Date.now() < end;) { await new Promise(r => setTimeout(r, 400)); await check(p); }
    if (shared && problem && !problem[1]) { p.queued = { v, until, parts }; await savePc(p); } // It is off.
    else failed = true;
    words.push(problem?.[0] ?? `No answer from ${pcName(p)} yet.`);
  }));
  if (done && has.length) words.unshift(`${done}${has.length > 1 || words.length ? ` On ${both(has.map(p => pcName(p)))}.` : ''}`);
  toast(words.join(' '), failed, 7000);
  refresh();
  return has.includes(set[0]) || !!set[0].queued;
}

function shareCard() {
  const able = pcs.filter(p => p.data.now?.sharing);
  const sharing = now()?.sharing;
  if (!sharing || (able.length < 2 && !sharing.set)) return null;
  const set = [pc, ...sharers()];
  const missing = (sharing.pcs ?? []).filter(o => !pcs.some(p => p.id === o.id)).map(o => o.name);
  if (!sharing.set) return h('section', { class: 'card' }, h('h2', {}, 'One set of rules'),
    h('p', { class: 'quiet' }, 'If your child uses more than one of your PCs, they can all have the same times, homework mode, websites and holidays. You only set them once.'),
    h('button', { class: 'secondary', 'data-key': 'share', onclick: chooseSharing }, 'Share rules between PCs'));
  const all = set.every(p => p.data.rules?.parts);
  const differ = set.length > 1 && (set.some(p => p.data.rules?.tooBig) || (all && (!readable(set) || unlike(set).length > 0)));
  const how = p => p.queued ? 'Waiting, PC is off' : p.data.rules?.tooBig ? 'Can’t compare' : !p.data.rules?.parts ? 'No rules from it yet' : differ || !all ? '' : 'Up to date';
  return h('section', { class: 'card' }, h('h2', {}, 'One set of rules'),
    h('ul', { class: 'rows' }, set.map(p => h('li', {}, icon('pc'), h('span', { class: 'grow' }, pcName(p)), h('span', { class: 'quiet' }, how(p))))),
    missing.length > 0 && h('p', { class: 'quiet' }, `${both(missing)} ${missing.length > 1 ? 'aren’t' : 'isn’t'} connected to this phone, so it can’t compare the rules there.`),
    h('p', { class: 'quiet' }, 'Changes you make at a PC wait here for your yes. Each PC keeps its own list of apps, and counts daily limits and revision by itself.'),
    differ && h('button', { class: 'primary', 'data-key': 'compare', onclick: compareRules }, 'See what’s different'),
    able.length > 1 && h('button', { class: 'secondary', 'data-key': 'share', onclick: chooseSharing }, 'Choose the PCs'),
    h('button', { class: 'link danger', 'data-key': 'unshare', onclick: busy(async () => {
      if (!await certain('Stop sharing rules?', 'Each PC keeps the rules it has now. From then on you set them on each PC.', 'Stop sharing')) return;
      const failed = [];
      for (const p of set) if (!await tellOne({ do: 'stopSharing' }, null, p, () => {})) failed.push(pcName(p));
      if (failed.length) toast(`${both(failed)} didn’t answer. Try again when it’s on.`, true); else toast('Each PC has rules of its own now.');
      refresh();
    }) }, 'Stop sharing'));
}

function chooseSharing() {
  const able = pcs.filter(p => p.data.now?.sharing);
  const old = pcs.filter(p => !p.data.now?.sharing);
  const set = now().sharing.set;
  const error = h('p', { class: 'error', role: 'alert' });
  if (!canPack()) { sheet('This phone is too old', h('p', {}, 'Sharing rules needs a newer version of this phone’s browser. On an iPhone that is iOS 16.4 or later.')); return; }
  sheet('Share rules between PCs', h('form', { onsubmit: async e => {
    e.preventDefault();
    const chosen = able.filter(p => e.target.elements[`pc-${p.id}`].checked);
    const from = able.find(p => p.id === new FormData(e.target).get('from'));
    if (chosen.length < 2) { error.textContent = 'Choose at least two PCs.'; return; }
    if (!chosen.includes(from)) { error.textContent = 'Start with the rules from one of the PCs you chose.'; return; }
    closeSheet();
    if (!await sure('Share these rules?', `You’ll see what changes on each PC first.`, 'Go on', false)) return;
    await startSharing(chosen, from, set ?? randomId());
  } },
    h('fieldset', { class: 'plain' }, h('legend', {}, 'PCs your child uses'), able.map(p => h('label', { class: 'radio' }, h('input', { type: 'checkbox', name: `pc-${p.id}`, checked: set ? p.data.now.sharing.set === set : child(p) === child() }), h('span', {}, h('b', {}, pcName(p)), h('small', {}, p.data.now.sharing.set && p.data.now.sharing.set !== set ? `Has the same rules as ${both(p.data.now.sharing.pcs.map(o => o.name))} now, which ends` : p.data.now.pc))))),
    h('fieldset', { class: 'plain' }, h('legend', {}, 'Start with the rules from'), able.map(p => h('label', { class: 'radio' }, h('input', { type: 'radio', name: 'from', value: p.id, checked: p === pc }), h('span', {}, h('b', {}, pcName(p)), h('small', {}, p.data.now.pc))))),
    old.length > 0 && h('p', { class: 'quiet' }, `${both(old.map(p => pcName(p)))} can join once FocusCollie is updated there.`),
    h('p', { class: 'quiet' }, 'The PCs need to be on. If you share account hours, they apply to every account FocusCollie limits on each PC.'),
    error, h('button', { class: 'primary' }, 'Next')));
}

async function startSharing(chosen, from, set) {
  toast('Asking the PCs…', false, RESULT_WAIT);
  for (const p of sharers(from).filter(o => !chosen.includes(o))) await tellOne({ do: 'stopSharing' }, null, p, () => {});
  for (const p of chosen) {
    const others = chosen.filter(o => o !== p).map(o => ({ id: o.id, name: o.data.now.pc }));
    let problem = '';
    if (await tellOne({ do: 'shareRules', set, pcs: others }, null, p, (text, bad) => { if (bad) problem = text; })) continue;
    toast(problem || `${pcName(p)} is off. Turn it on, then try again.`, true);
    return;
  }
  // Each PC sends its rules straight after it says yes.
  for (const end = Date.now() + 20_000; Date.now() < end && !chosen.every(p => p.data.rules?.set === set);) {
    await Promise.all(chosen.map(check));
    await new Promise(r => setTimeout(r, 1000));
  }
  if (!chosen.every(p => p.data.rules?.set === set)) { toast('The PCs haven’t sent their rules yet. Look here again in a minute.', true); return; }
  if (!chosen.includes(pc)) pick(from);
  refresh();
  compareRules(from);
}

// ---------- Reports ----------

const reportCard = () => h('section', { class: 'card' }, h('h2', {}, 'Something not working?'),
  h('p', { class: 'quiet' }, 'If FocusCollie closed something the PC needs, send us a report so it can be fixed.'),
  h('button', { class: 'secondary', 'data-key': 'report', onclick: askReport }, 'Send a report'));

function askReport() {
  if (pcs.length === 1) { makeReport(pc); return; }
  sheet('Which PC is it about?', h('ul', { class: 'pick' }, pcs.map(p => h('li', {}, h('button', { onclick: () => makeReport(p) }, h('span', {}, pcName(p), h('small', {}, p.data.now?.pc ?? '')))))));
}

/** The PC makes the report, because only it knows what was closed. The parent reads it here before anything is sent. */
async function makeReport(target) {
  let closed = false;
  let id = null;
  const status = h('p', { role: 'status' }, `Checking that ${pcName(target)} is on…`);
  const body = h('div', { 'aria-busy': 'true' }, status, h('progress', { 'aria-label': 'Making the report' }));
  sheet('Send a report', body, () => { closed = true; waiting.delete(`report ${id}`); });
  const show = (...content) => { body.removeAttribute('aria-busy'); body.replaceChildren(...content.filter(Boolean)); };
  const failed = words => show(h('p', { class: 'error', role: 'alert' }, words), h('button', { class: 'primary', onclick: () => makeReport(target) }, 'Try again'),
    h('p', { class: 'quiet' }, 'You can also ', h('a', { href: 'https://focuscollie.uk/contact.html', target: '_blank', rel: 'noopener' }, 'write to us'), '.'));

  await check(target);
  for (let tries = 0; tries < 3 && !online(target) && !closed; tries++) {
    await new Promise(resolve => setTimeout(resolve, 1000));
    await check(target);
  }
  if (closed) return;
  if (!online(target)) { failed(`${pcName(target)} is off or offline. The PC makes the report, so turn it on and try again.`); return; }

  status.textContent = 'Checking each program that was closed. This can take a minute.';
  let problem = '';
  const asked = await tell({ do: 'makeReport' }, null, target, (words, bad) => { if (bad) problem = words; });
  if (closed) return;
  if (!asked) { failed(problem || 'The report couldn’t be made. Try again.'); return; }
  id = asked.id;
  const report = target.data.report?.id === id ? target.data.report : await new Promise(resolve => {
    waiting.set(`report ${id}`, { target, done: resolve, until: Date.now() + REPORT_WAIT });
    wake();
  });
  if (closed) return;
  if (!report?.text) { failed(report?.error ?? `No report from ${pcName(target)} yet. Check it’s on and online.`); return; }

  const error = h('p', { class: 'error', role: 'alert' });
  const send = h('button', { class: 'primary' }, 'Send report');
  show(h('form', { onsubmit: async e => {
    e.preventDefault();
    if (send.disabled) return;
    const { note, email } = Object.fromEntries(new FormData(e.target));
    error.textContent = '';
    send.disabled = true;
    send.setAttribute('aria-busy', 'true');
    send.textContent = 'Sending…';
    const sent = await tell({ do: 'sendReport', report: id, note: note.trim(), email: email.trim() }, null, target, (words, bad) => { if (bad) error.textContent = words; });
    if (closed) { if (sent) toast('Report sent. Thank you.'); return; }
    if (sent) { show(h('p', { role: 'status' }, icon('check', 'inline'), ' Report sent. Thank you.'), h('button', { class: 'primary', onclick: closeSheet }, 'Done')); return; }
    send.disabled = false;
    send.removeAttribute('aria-busy');
    send.textContent = 'Send report';
    error.textContent ||= 'The report couldn’t be sent. Try again.';
  } }, h('p', {}, 'It can include games you haven’t sorted yet. It leaves out websites, Windows account names, and apps you’ve blocked or given times. This is everything that will be sent, with anything you add below:'),
    h('pre', { class: 'report', tabindex: '0', role: 'region', 'aria-label': 'The report' }, report.text.trim()),
    h('label', { class: 'field' }, 'What went wrong? (optional)', h('textarea', { name: 'note', maxlength: '1000', placeholder: 'For example: the sound stopped working' })),
    h('label', { class: 'field' }, 'Your email, only if you’d like a reply', h('input', { type: 'email', name: 'email', maxlength: '200', autocomplete: 'email' })),
    error, send));
}

async function invite(target) {
  const result = await tell({ do: 'invite' }, null, target);
  if (!result?.link) return;
  document.getElementById('toast').className = '';
  const { default: qrcode } = await import('./vendor/qrcode.mjs');
  const qr = qrcode(0, 'M');
  qr.addData(result.link);
  qr.make();
  const size = qr.getModuleCount();
  const canvas = h('canvas', { class: 'qr', role: 'img', 'aria-label': 'Code for the other phone to scan' });
  canvas.width = canvas.height = (size + 8) * 8;
  const g = canvas.getContext('2d');
  g.fillStyle = '#fff';
  g.fillRect(0, 0, canvas.width, canvas.width);
  g.fillStyle = '#000';
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) if (qr.isDark(y, x)) g.fillRect((x + 4) * 8, (y + 4) * 8, 8, 8);
  sheet('Add another parent’s phone', [canvas, h('p', {}, 'Point the other phone’s camera at this code. It works once, for 15 minutes.'), h('p', { class: 'quiet' }, `Only show it to someone you want to control ${pcName(target)}.`)]);
}

// Not a password box where the dots can be drawn another way, because phones offer to save those, and a child who knows
// the phone's passcode could then have the PIN filled in.
const HIDES_TEXT = CSS.supports('-webkit-text-security', 'disc');
const pinField = (name, label) => h('label', { class: 'field' }, label, h('input', { type: HIDES_TEXT ? 'text' : 'password', class: 'pin', name, inputmode: 'numeric', autocomplete: 'off', autocorrect: 'off', spellcheck: 'false', maxlength: '12', required: true }));
const both = n => n.length < 2 ? n[0] ?? 'your child' : `${n.slice(0, -1).join(', ')} and ${n[n.length - 1]}`;
const passwordField = (name, label) => h('label', { class: 'field' }, label, h('input', { type: HIDES_TEXT ? 'text' : 'password', class: 'pin', name, autocomplete: 'off', autocapitalize: 'none', autocorrect: 'off', spellcheck: 'false', maxlength: '64', required: true }));
/** What's wrong with a new Windows password typed twice, or null. The PC checks it again. */
const passwordProblem = (a, b) => a.length < 8 ? 'Use at least 8 characters.' : /^\d+$/.test(a) ? 'Use letters as well as numbers.' : a !== b ? 'Those don’t match. Type the same password twice.' : null;
/** What's wrong with a new PIN typed twice, or null. */
const pinProblem = (a, b) => !/^\d{4,12}$/.test(a) ? 'Use 4 to 12 digits.' : a !== b ? 'Those don’t match. Type the same PIN twice.' : null;

/** A sheet that needs the phone PIN before it does anything, so finding the app open isn't enough. */
function pinSheet(name, words, newLabel, button, act, onclose, stops = false, nowLabel = 'Phone PIN', field = pinField, wrong = pinProblem) {
  const error = h('p', { class: 'error', role: 'alert' });
  const go = h('button', { class: stops ? 'primary stop' : 'primary' }, button);
  sheet(name, h('form', { onsubmit: async e => {
    e.preventDefault();
    if (go.disabled) return;
    const { now, a, b } = Object.fromEntries(new FormData(e.target));
    error.textContent = (newLabel && wrong(a, b)) || '';
    if (error.textContent) return;
    go.disabled = true;
    const problem = await checkPhonePin(now);
    go.disabled = false;
    if (problem) { error.textContent = problem; return; }
    await act(a);
  } }, words && h('p', { class: 'quiet' }, words), pinField('now', nowLabel), newLabel && [field('a', newLabel), field('b', 'Type it again')], error, go), onclose);
}

/** Asks for the phone PIN before a change that lets a lot through, unless it was typed in the last few minutes. False if they cancel. */
const sure = (name, words, yes, stops = true) => pinJustTyped() ? Promise.resolve(true) : new Promise(resolve => {
  let answer = false;
  pinSheet(name, words, null, yes, () => { answer = true; closeSheet(); }, () => resolve(answer), stops);
});
/** Everything on no list is nearly everything, so that needs the PIN as well. */
const sureOf = async (rules, mins) => !rules.includes(UNLISTED) || sure('Allow anything not on a list?', `Every unsorted app and website will work on ${pcName()} until ${until(mins)}.`, 'Allow', false);
/** The same as sure, but with a question even when the PIN isn't needed. */
const certain = (name, words, yes) => pinJustTyped() ? confirm(name, words, yes) : sure(name, words, yes);

/** Another phone keeps control of the PC, so finding this app open isn't enough to add one. */
function askInvite() {
  const target = pc;
  pinSheet('Add another parent’s phone', 'The other phone will be able to control this PC too.', null, 'Show the code', async () => {
    closeSheet();
    await invite(target);
  });
}

function changePcPin() {
  const target = pc;
  pinSheet('Change PC PIN', `This changes the PIN for ${pcName(target)}. You don’t need the old PC PIN, only the PIN that opens this app. 6 digits or more are harder to guess.`, 'New PC PIN (4 to 12 digits)', 'Save PC PIN', async pin => {
    closeSheet();
    if (await tell({ do: 'setPin', newPin: pin }, 'The PC PIN is changed.', target) && (target.data.now.phones.length > 1 || target.data.now.pinWays?.word)) checkPhones(target);
  }, undefined, false, 'Phone PIN (the one that opens this app)');
}

/** The password of the parent's own Windows account. The PC never shows or keeps it. */
function changeAccountPassword() {
  const target = pc;
  const { name } = target.data.now.parentAccount;
  pinSheet(`New password for ${name}`, `This is the Windows password for ${name} on ${pcName(target)}. You don’t need the old one. Don’t use your PIN, and write it down away from the PC. Passwords saved in that account, such as in a browser, will need typing again.`, 'New password (8 characters or more)', 'Save password', async password => {
    closeSheet();
    await tell({ do: 'setParentPassword', password }, s => s.parentAccount && s.parentAccount.name !== name ? `${name} was gone, so your account is now ${s.parentAccount.name}.` : `${name} has a new password.`, target);
  }, undefined, false, 'Phone PIN (the one that opens this app)', passwordField, passwordProblem);
}

/** Someone at the PC asked for a new password for the parent's account, without a phone. */
function accountReset(s) {
  const account = s.parentAccount;
  return account?.resetAt && h('section', { class: 'card warn' }, h('h2', {}, `New password for ${account.name}?`),
    h('p', {}, `Someone at ${pcName()} asked for one with your PIN and memorable word. They can set it with a code from your email ${account.resetReady ? 'now' : `from ${dayAndTime(account.resetAt)}`}. If that wasn’t you, stop it.`),
    h('button', { class: 'secondary', 'data-key': 'stop-account', onclick: busy(() => tell({ do: 'cancelParentPassword' }, 'Stopped. The password hasn’t changed.')) }, 'Stop it'));
}

function changePhonePin() {
  pinSheet('Change phone PIN', 'This PIN only opens FocusCollie on this phone.', 'New phone PIN (4 to 12 digits)', 'Save phone PIN', async pin => {
    await setPhonePin(pin);
    closeSheet();
    toast('The phone PIN is changed.');
  }, undefined, false, 'Phone PIN now');
}

/** Someone who knew the old PIN could have connected a phone, and changing the PIN doesn't disconnect it. */
function checkPhones(target) {
  const { phones, pinWays } = target.data.now;
  sheet('The PC PIN is changed', [phones.length > 1 && [h('p', {}, `These phones can still control ${pcName(target)}. Remove any you don’t recognise in Settings.`),
    h('ul', { class: 'rows' }, phones.map(p => h('li', {}, icon('phone'), h('span', { class: 'grow' }, p.name, p.you && h('span', { class: 'pill you' }, 'This phone')))))],
    pinWays?.word && [h('p', {}, 'A memorable word is set too, and it can change the PIN by itself. If you didn’t set it, remove it.'), h('button', { class: 'secondary', onclick: () => removeWord(target) }, 'Remove the memorable word')],
    h('button', { class: 'primary', onclick: closeSheet }, 'Done')]);
}

async function removeWord(target) {
  if (await confirm('Remove the memorable word?', `It won’t be able to change the PIN on ${pcName(target)} any more. You can choose a new one in Settings on the PC.`, 'Remove it')) await tell({ do: 'setWord' }, 'The memorable word is removed.', target);
}

/** Every other way to change the PC PIN, so a parent notices one they didn't set up. */
function pinWays() {
  const ways = now().pinWays;
  if (!ways) return null; // An older PC.
  const list = [ways.email && `a code sent to ${ways.email}`, ways.authenticator && 'an authenticator app', ways.word && 'a memorable word'].filter(Boolean);
  return [h('p', { class: 'quiet' }, list.length ? `Set up on the PC for a forgotten PIN: ${list.join(', ')}. If you didn’t set one of these up, change it in Settings on the PC.` : 'Nothing is set up on the PC for a forgotten PIN.'),
    ways.word && h('button', { class: 'secondary', 'data-key': 'word', onclick: () => removeWord(pc) }, 'Remove the memorable word')];
}

// ---------- App lock ----------

const FACE = iPhone ? 'Face ID or Touch ID' : 'fingerprint or face';
const FACE_NOTE = 'This also accepts the phone’s own passcode. Anyone who knows that can open FocusCollie and allow apps, so only use this if your child doesn’t know it.';

/** Covers the app until the phone PIN or Face ID opens it. What was on screen is still there underneath. */
function lockApp() {
  if (locked || !hasLock() || !pcs.length) return;
  closeSheet();
  locked = true;
  forgetPinTyped();
  root.inert = true;
  root.hidden = true;
  document.getElementById('toast').className = '';
  const error = h('p', { class: 'error', role: 'alert' });
  const field = pinField('pin', 'Phone PIN');
  const button = h('button', { class: 'primary' }, 'Unlock');
  const open = openLock = () => {
    if (!locked) return;
    locked = false;
    shownAt = Date.now();
    stopAskingFace();
    cover.remove();
    root.hidden = false;
    root.inert = false;
    refresh();
    root.querySelector('h1')?.focus();
    wake();
    if (faceDropped) sayFaceDropped();
  };
  const face = async () => { if (await checkFace()) open(); };
  const cover = h('main', { id: 'lock' }, h('div', { class: 'glyph' }, icon('lock')), h('h1', { tabindex: '-1' }, 'FocusCollie is locked'),
    h('p', { class: 'quiet which' }, 'Enter the PIN you chose for this phone, not the PC PIN.'),
    faceOn() && h('button', { class: 'secondary', onclick: face }, icon('face'), `Use ${FACE}`),
    h('form', { onsubmit: async e => {
      e.preventDefault();
      if (button.disabled) return;
      button.disabled = true;
      error.textContent = '';
      const problem = await checkPhonePin(new FormData(e.target).get('pin'));
      button.disabled = false;
      if (!problem) { open(); return; }
      error.textContent = problem;
      field.querySelector('input').value = '';
      field.querySelector('input').focus();
    } }, field, error, button),
    h('button', { class: 'link', onclick: () => forgotten(cover, open) }, 'Forgotten the PIN?'));
  document.body.append(cover);
  cover.querySelector('h1').focus();
  if (faceOn()) face(); // Some phones only show this after a tap, so the button is there too.
}

function sayFaceDropped() {
  faceDropped = false;
  sheet(`Unlocking with ${FACE} is off`, [h('p', {}, 'The phone’s own passcode works in its place, so anyone who knows that could have opened FocusCollie. The phone PIN is now the only way in.'),
    h('p', { class: 'quiet' }, 'If your child doesn’t know the passcode, you can turn it on again in Settings.'), h('button', { class: 'primary', onclick: closeSheet }, 'OK')], () => { if (!locked) toldFaceGone().catch(e => console.warn(e)); });
}

function forgotten(cover, open) {
  const back = [...cover.childNodes];
  cover.replaceChildren(h('h1', { tabindex: '-1' }, 'Forgotten the phone PIN'),
    h('p', {}, 'Disconnect this phone, then connect it again with a new code from the PC. You’ll choose a new phone PIN then.'),
    h('p', {}, 'You need the PC PIN for that. If you’ve forgotten that too, use Forgot PIN on the PC and choose “I can’t use my phone”, which takes a day.'),
    h('button', { class: 'primary stop', onclick: busy(async () => {
      for (const p of [...pcs]) {
        try { await leave(p); } catch { await forget(p); } // Without a connection the PC still lists this phone, but its keys are gone from here.
      }
      pcs = [];
      pc = null;
      await clearLock();
      badge();
      open();
      show('welcome');
    }) }, 'Disconnect this phone'),
    h('button', { class: 'secondary', onclick: () => cover.replaceChildren(...back) }, 'Cancel'));
  cover.querySelector('h1').focus();
}

/** For a phone that is connected but has no PIN yet. */
function firstPin(next) {
  const error = h('p', { class: 'error', role: 'alert' });
  page(title('Choose a phone PIN'), h('form', { onsubmit: async e => {
    e.preventDefault();
    const { a, b } = Object.fromEntries(new FormData(e.target));
    error.textContent = pinProblem(a, b) ?? '';
    if (error.textContent) return;
    await setPhonePin(a);
    offerFace(() => show(next));
  } }, newPhonePin(), error, h('button', { class: 'primary' }, 'Save PIN')));
}
const newPhonePin = () => [h('p', { class: 'quiet' }, 'You’ll need this PIN to open FocusCollie on this phone. Choose a different one from the PC PIN.'), pinField('a', 'Phone PIN (4 to 12 digits)'), pinField('b', 'Type it again')];

const turnOnFaceFrom = then => busy(async () => {
  try { await turnOnFace(); }
  catch (e) { console.warn(e); toast(`Couldn’t turn that on. You can still use the PIN.`, true); return; }
  then();
});

function offerFace(then) {
  if (!faceReady || faceOn()) { then(); return; }
  page(h('div', { class: 'glyph big' }, icon('face')), title(`Unlock with ${FACE}?`), h('p', {}, 'It’s quicker than typing the phone PIN each time.'), h('p', { class: 'note warn' }, FACE_NOTE),
    h('button', { class: 'primary', onclick: then }, 'Just use the PIN'), h('button', { class: 'secondary', onclick: turnOnFaceFrom(then) }, `Use ${FACE}`));
}

function askFacePin() {
  pinSheet(`Unlock with ${FACE}`, null, null, 'Next', async () => sheet(`Unlock with ${FACE}`, [h('p', { class: 'note warn' }, FACE_NOTE),
    h('button', { class: 'primary', onclick: turnOnFaceFrom(() => { closeSheet(); refresh(); toast('Turned on.'); }) }, 'Turn on')]));
}

// ---------- Sheets ----------

let sheetEl = null;
function sheet(name, content, onclose) {
  closeSheet();
  if (locked) { onclose?.(); return; }
  const from = document.activeElement?.dataset?.key;
  const el = h('dialog', { class: 'sheet', 'aria-labelledby': 'sheet-title' },
    h('div', { class: 'split' }, h('h2', { id: 'sheet-title' }, name), h('button', { class: 'close', 'aria-label': 'Close', onclick: () => el.close() }, icon('close'))), h('div', { class: 'sheet-body' }, content));
  el.addEventListener('click', e => { if (e.target === el) el.close(); });
  el.addEventListener('close', () => {
    el.remove();
    if (sheetEl === el) sheetEl = null;
    if (from) document.querySelector(`[data-key="${CSS.escape(from)}"]`)?.focus({ preventScroll: true });
    onclose?.();
  });
  document.body.append(el);
  sheetEl = el;
  el.showModal();
}
function closeSheet() { sheetEl?.close(); }

function confirm(name, words, yes, stops = true) {
  return new Promise(resolve => {
    let answer = false;
    sheet(name, [h('p', {}, words), h('button', { class: stops ? 'primary stop' : 'primary', onclick: () => { answer = true; closeSheet(); } }, yes), h('button', { class: 'secondary', onclick: closeSheet }, 'Cancel')], () => resolve(answer));
  });
}

function choosePc() {
  sheet('Choose a PC', h('ul', { class: 'pick' }, pcs.map(p => h('li', {}, h('button', { class: p === pc ? 'on' : '', onclick: () => { closeSheet(); if (p !== pc) leaving(() => { pick(p); show('home'); wake(); }); } }, h('span', {}, pcName(p), h('small', {}, p.data.now?.pc ?? '')),
    asks(p) > 0 && h('span', { class: 'pill asks' }, asks(p) === 1 ? '1 request' : `${asks(p)} requests`), p === pc && icon('check', 'end'))))));
}
function pick(p) {
  pc = p;
  localStorage.pc = p.id;
}

// ---------- Connecting a PC ----------

const page = (...content) => {
  stopCamera?.();
  screen = 'setup';
  root.replaceChildren(h('header', { class: 'top' }, h('span', { class: 'brand' }, h('img', { src: 'icons/shield.svg', alt: '' }), 'FocusCollie')), h('main', { class: 'setup' }, content));
  scrollTo(0, 0);
  root.querySelector('h1')?.focus();
};
const steps = (...items) => h('ol', { class: 'steps' }, items.map(i => h('li', {}, h('div', {}, i))));

function welcome() {
  if (iPhone && !installed) { addToHome(null); return; }
  page(title('Connect to your child’s PC'),
    steps('On the PC, right-click the FocusCollie shield by the clock and choose Parent.', 'Open Phones and press Connect a phone.', 'Scan the code it shows with this phone.'),
    h('button', { class: 'primary', onclick: () => scan() }, icon('camera'), 'Scan the code'),
    installPrompt && h('button', { class: 'secondary', onclick: async () => { installPrompt.prompt(); await installPrompt.userChoice; installPrompt = null; welcome(); } }, 'Add to Home screen'));
}

/** iPhone keeps a Home Screen app's data apart from Safari's, so the app has to be added before it is connected. */
function addToHome(code) {
  if (!look) { chooseIcon(code); return; }
  page(title('Add it to your Home Screen'),
    h('p', { class: 'home-icon' }, h('img', { src: iconFile(look.colour), alt: '' }), h('b', {}, look.name)),
    h('button', { class: 'link', onclick: () => chooseIcon(code) }, 'Change the name or colour'),
    steps(['Tap Share ', icon('share', 'inline'), ' in Safari. On newer iPhones it’s in the ••• menu.'], ['Choose Add to Home Screen ', icon('add', 'inline'), ', then Add.'], code ? `Open ${look.name} from your Home Screen and choose a PIN. It connects to the PC from there.` : `Open ${look.name} from your Home Screen and tap Scan the code.`),
    code && h('p', { class: 'quiet' }, 'Do this while the code still shows on the PC. If the app asks for the code, scan it again.'),
    inSafari(code));
}
const inSafari = code => h('button', { class: 'link', onclick: () => { history.replaceState(null, '', location.pathname); if (code) nameIt(code); else scan(); } }, 'Carry on in Safari without alerts');

/** iPhone fixes an icon's name and picture when it is added, so they are chosen first. manifest.js uses them when the page loads again. */
function chooseIcon(code) {
  const error = h('p', { class: 'error', role: 'alert' });
  const chosen = look?.colour ?? 'teal';
  page(title('Choose your Home Screen icon'),
    h('p', {}, 'On iPhone, FocusCollie needs to be on your Home Screen to send you alerts. The name and colour can’t be changed after you add it.'),
    h('form', { onsubmit: e => {
      e.preventDefault();
      const { name, colour } = Object.fromEntries(new FormData(e.target));
      if (!name.trim()) { error.textContent = 'Type a name, such as Sam’s PC.'; return; }
      sessionStorage.look = JSON.stringify({ code: code ? location.hash : '', name: name.trim(), colour });
      location.reload();
    } },
      h('label', { class: 'field' }, 'Name', h('input', { name: 'name', value: look?.name ?? (code?.name || 'FocusCollie'), maxlength: '24', autocomplete: 'off', 'aria-describedby': 'name-hint', oninput: () => { error.textContent = ''; } }),
        error, h('small', { id: 'name-hint' }, 'Long names are cut short under the icon. About 12 letters fit.')),
      h('fieldset', { class: 'colours' }, h('legend', {}, 'Colour'), Object.entries(colours).map(([key, label]) =>
        h('label', {}, h('input', { type: 'radio', name: 'colour', value: key, checked: key === chosen }), h('img', { src: iconFile(key), alt: '' }), h('span', {}, label)))),
      h('button', { class: 'primary' }, 'Next')),
    code && h('p', { class: 'quiet' }, 'Already have FocusCollie on your Home Screen? One icon can look after several PCs. Open it, go to Settings and tap Connect another PC.'),
    inSafari(code));
}

async function scan() {
  const say = h('p', { class: 'quiet', role: 'status' }, 'Point the camera at the code on the PC.');
  const video = h('video', { class: 'camera', playsinline: true, 'aria-label': 'Camera' });
  video.muted = true;
  const photo = h('input', { type: 'file', accept: 'image/*', hidden: true, onchange: async e => {
    const file = e.target.files[0];
    e.target.value = '';
    if (file) use(await readImage(await createImageBitmap(file)), true);
  } });
  page(h('button', { class: 'link back', onclick: () => show(pc ? 'settings' : 'welcome') }, icon('back'), 'Back'), title('Scan the code'), video, say,
    h('button', { class: 'secondary', onclick: () => photo.click() }, 'Use a photo of the code'), photo);

  let seen = null;
  const use = (value, always) => {
    const code = value && readCode(value);
    if (code) { nameIt(code); return true; }
    if (always || value !== seen) say.textContent = value ? 'That isn’t a FocusCollie code. Scan the one on the PC’s Phones page.' : 'No code found in that photo. Try a closer one.';
    seen = value;
    return false;
  };

  await loadReader();
  let stream;
  let stopped = false;
  stopCamera = () => { stopped = true; stopCamera = null; stream?.getTracks().forEach(t => t.stop()); };
  try {
    stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment', width: { ideal: 1280 } } });
    if (stopped) { stream.getTracks().forEach(t => t.stop()); return; }
    video.srcObject = stream;
    await video.play();
  } catch {
    if (!stopped) { video.remove(); say.textContent = 'The camera isn’t available. Allow it in your phone’s settings, or take a photo of the code and use that.'; }
    return;
  }
  while (!stopped) {
    if (video.videoWidth) {
      const value = await readImage(video);
      if (stopped || (value && use(value))) return;
    }
    await new Promise(r => setTimeout(r, 150));
  }
}

let reader;
const loadReader = () => reader ??= new Promise((done, fail) => document.head.append(h('script', { src: 'vendor/jsQR.js', onload: done, onerror: () => { reader = null; fail(new Error('No reader')); } })));

async function readImage(source) {
  const width = source.videoWidth ?? source.width;
  const height = source.videoHeight ?? source.height;
  const scale = Math.min(1, 900 / Math.max(width, height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(width * scale);
  canvas.height = Math.round(height * scale);
  const g = canvas.getContext('2d', { willReadFrequently: true });
  g.drawImage(source, 0, 0, canvas.width, canvas.height);
  return window.jsQR(g.getImageData(0, 0, canvas.width, canvas.height).data, canvas.width, canvas.height, { inversionAttempts: 'dontInvert' })?.data ?? null;
}

function nameIt(code) {
  if (pcs.some(p => p.id === code.pc)) {
    pick(pcs.find(p => p.id === code.pc));
    show('home');
    toast('This phone is already connected to that PC.');
    return;
  }
  const needsPin = !hasLock();
  const error = h('p', { class: 'error', role: 'alert' });
  const button = h('button', { class: 'primary' }, 'Connect');
  page(title(needsPin ? 'Name this phone and choose a PIN' : 'Name this phone'), h('form', { onsubmit: async e => {
    e.preventDefault();
    const name = new FormData(e.target).get('name').trim();
    if (!name) { error.textContent = 'Type a name, such as Mum’s iPhone.'; return; }
    const { a, b } = Object.fromEntries(new FormData(e.target));
    error.textContent = (needsPin && pinProblem(a, b)) || '';
    if (error.textContent) return;
    button.disabled = true;
    button.textContent = 'Connecting…';
    try {
      if (needsPin) await setPhonePin(a);
      await connect(code, name);
      localStorage.usedCode = code.pcPublic;
    } catch (problem) {
      if (!pcs.length) await clearLock();
      button.disabled = false;
      button.textContent = 'Connect';
      error.textContent = { expired: 'That code has been used or has run out. Press New code on the PC and scan again.', offline: 'Couldn’t reach focusguard.uk. Check your connection and try again.', timeout: 'focusguard.uk was slow to answer. Try again.',
        'too many phones': 'That PC already has 10 phones. Remove one first.', silent: 'The PC didn’t answer. Check it’s on and online, press New code and scan again.', gone: 'The PC didn’t accept that code. Press New code and scan again.' }[problem.code] ?? 'That didn’t work. Press New code on the PC and scan again.';
      if (problem.code !== 'offline' && problem.code !== 'timeout') { localStorage.usedCode = code.pcPublic; root.querySelector('main').append(h('button', { class: 'secondary', onclick: () => scan() }, 'Scan again')); }
    }
  } }, h('label', { class: 'field' }, 'So you can tell your phones apart', h('input', { name: 'name', value: iPhone ? 'My iPhone' : 'My phone', maxlength: '40', autocomplete: 'off' })), needsPin && newPhonePin(), error, button));
}

async function connect(code, name) {
  const joined = await pair(code, name);
  const giveUp = Date.now() + 40_000;
  while (!joined.data.now) {
    if (Date.now() > giveUp) { await leave(joined).catch(() => forget(joined)); throw Object.assign(new Error('silent'), { code: 'silent' }); }
    await new Promise(r => setTimeout(r, 1200));
    try { await poll(joined); }
    catch (e) { if (e.code !== 'offline' && e.code !== 'timeout') { await forget(joined); throw e; } }
  }
  pcs.push(joined);
  pick(joined);
  navigator.storage?.persist?.().catch(() => {});
  wake();
  offerFace(() => {
    if (canAlert() && !alertsOn() && localStorage.alerts !== 'off') askAlerts();
    else if (!askInstall()) { show('home'); toast(`Connected to ${pcName()}.`); }
  });
}

function askAlerts() {
  page(h('div', { class: 'glyph big' }, icon('check')), title(`Connected to ${pcName()}`),
    h('p', {}, `Get an alert on this phone when ${child() ?? 'your child'} asks for more time?`),
    h('button', { class: 'primary', onclick: busy(async () => { if (await turnOnAlerts() && !askInstall()) show('home'); }) }, icon('bell'), 'Turn on alerts'),
    h('button', { class: 'secondary', onclick: () => askInstall() || show('home') }, 'Not now'));
}

/** Android can add the app after connecting, because it shares what the browser saved. */
function askInstall() {
  if (!installPrompt || installed) return false;
  page(h('div', { class: 'glyph big' }, icon('phone')), title('Add FocusCollie to your Home screen?'), h('p', {}, 'Then it opens like any other app.'),
    h('button', { class: 'primary', onclick: async () => { const ask = installPrompt; installPrompt = null; ask.prompt(); await ask.userChoice; show('home'); } }, 'Add to Home screen'),
    h('button', { class: 'secondary', onclick: () => { installPrompt = null; show('home'); } }, 'Not now'));
  return true;
}

// ---------- Start ----------

function go(hash) {
  let [name, id, at] = hash.replace(/^#/, '').split('/');
  changesOnly = name === 'changes'; // from the daily notification
  if (changesOnly) name = 'activity';
  lastWeek = name === 'lastweek'; // from the weekly summary, when the PC was off on Sunday evening
  if (lastWeek) name = 'week';
  tapped = name === 'alert' ? Number(at) : 0; // from news about the PC
  if (name === 'alert') name = 'activity';
  const target = pcs.find(p => p.id === id);
  if (target) pick(target);
  readAlerts();
  if (pc) show(SCREENS[name] ? name : 'home', false);
  wake();
}

addEventListener('beforeinstallprompt', e => { e.preventDefault(); installPrompt = e; if (screen === 'welcome' || (screen === 'setup' && !pcs.length && root.querySelector('.steps'))) welcome(); });
let ready = false; // Until the lock is up, nothing else may put a screen up. begin() reads the address itself.
addEventListener('hashchange', () => {
  if (!ready) return;
  const code = readCode(location.hash);
  if (code && iPhone && !installed) location.reload(); // for manifest.js
  else if (code) arrive(code); else go(location.hash);
});
navigator.serviceWorker?.addEventListener('message', e => {
  if (typeof e.data?.go !== 'string') return;
  if (!ready) { history.replaceState(null, '', e.data.go); return; }
  closeSheet();
  go(e.data.go);
});

/**
 * Opened by the phone's own camera app, or from an iPhone's Home Screen with the code that was scanned before (manifest.js).
 * The code is taken out of the address so it isn't left in the history, except where the Home Screen icon may need it.
 */
function arrive(code) {
  if (iPhone && !installed) { addToHome(code); return; }
  history.replaceState(null, '', location.pathname);
  nameIt(code);
}
/** An iPhone's icon keeps the code it was added with, and opens with it every time. */
const usedUp = code => installed && (localStorage.usedCode === code.pcPublic || pcs.some(p => p.id === code.pc));

async function begin() {
  navigator.serviceWorker?.register('sw.js').catch(e => console.warn(e));
  canUseFace().then(yes => { faceReady = yes; if (screen === 'pins') refresh(); }); // Not waited for: some phones are slow to say.
  window.opening?.step('opening your saved PCs');
  try {
    const saved = await loadPcs();
    await loadLock(); // Before the PCs are used, or it looks as if no phone PIN has been chosen yet.
    pcs = saved;
  }
  catch (e) {
    if (e.code === 'slow') throw e;
    window.opening?.done();
    page(title('FocusCollie can’t save anything here'), h('p', {}, 'Private browsing stops it remembering your PC. Open this page in a normal tab.'));
    return;
  }
  if (!pcs.length && hasLock()) await clearLock();
  faceDropped = await dropOldFace().catch(() => true); // It isn't used either way.
  window.opening?.step('drawing the screen');
  lockApp();
  ready = true;
  const code = readCode(location.hash);
  if (pcs.length) pick(pcs.find(p => p.id === localStorage.pc) ?? pcs[0]);
  if (code && !usedUp(code)) arrive(code);
  else if (pc) go(code ? '' : location.hash);
  else welcome();
  window.opening?.done();
  badge(); // An alert that isn't a request leaves a 1 on the icon.
  readAlerts();
  follow();
}
begin().catch(e => { if (!window.opening) throw e; window.opening.failed(e); });
