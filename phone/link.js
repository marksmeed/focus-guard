// The phone's end of the link to a PC: pairing, sealing and the relay. See docs/phone-link.md.
// The keys are made so that even this page can't read them back out, and are kept in the browser's own storage.

import { inOurWords, inPcWords } from './rules.js';

const RELAY = '/api/relay.php';
const text = new TextEncoder();
const untext = new TextDecoder();

export const encode = bytes => {
  let s = '';
  for (const b of new Uint8Array(bytes)) s += String.fromCharCode(b);
  return btoa(s).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '');
};
export const decode = s => Uint8Array.from(atob(s.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
const random = n => crypto.getRandomValues(new Uint8Array(n));
export const randomId = (n = 16) => encode(random(n));

// ---------- Storage ----------

const OPEN_WAIT = 3000;
let opening;
function database() {
  opening ??= new Promise((done, fail) => {
    // An iPhone sometimes never answers. Asking again usually works.
    let late = false;
    const timer = setTimeout(() => { late = true; opening = null; fail(Object.assign(new Error('Saved data didn’t open'), { code: 'slow' })); }, OPEN_WAIT);
    const request = indexedDB.open('focusguard', 2);
    request.onupgradeneeded = () => {
      for (const name of ['pcs', 'app']) if (!request.result.objectStoreNames.contains(name)) request.result.createObjectStore(name, { keyPath: 'id' });
    };
    request.onsuccess = () => {
      const db = request.result;
      clearTimeout(timer);
      if (late) { db.close(); return; }
      db.onclose = () => { opening = null; }; // The phone can cut it off while the app is in the background.
      done(db);
    };
    request.onerror = () => { clearTimeout(timer); if (!late) opening = null; fail(request.error); };
  });
  return opening;
}
async function stored(mode, use, store = 'pcs') {
  const db = await database().catch(e => { if (e.code !== 'slow') throw e; return database(); });
  return new Promise((done, fail) => {
    const tx = db.transaction(store, mode);
    const request = use(tx.objectStore(store));
    tx.oncomplete = () => done(request.result);
    tx.onerror = tx.onabort = () => fail(tx.error);
  });
}
export const loadPcs = async () => (await stored('readonly', s => s.getAll())).map(pc => ({ ...pc, data: inOurWords(pc.data) }));
export const savePc = ({ line, lineWorks, ...pc }) => stored('readwrite', s => s.put({ ...pc, data: { ...inPcWords(pc.data), preview: undefined } })); // Pictures of websites aren't kept on the phone.
const deletePc = id => stored('readwrite', s => s.delete(id));
/** For the app's own settings (see lock.js). Kept beside the keys, so one can't be cleared without the other. */
export const appStore = {
  get: id => stored('readonly', s => s.get(id), 'app'),
  put: item => stored('readwrite', s => s.put(item), 'app'),
  delete: id => stored('readwrite', s => s.delete(id), 'app'),
};

const ALERTS = 'alerts'; // sw.js puts them there.
async function savedAlerts() {
  if (!('caches' in window)) return [];
  const cache = await caches.open(ALERTS);
  return Promise.all((await cache.keys()).map(async request => ({ request, alert: await (await cache.match(request)).json() })));
}
/** The alerts this phone was sent in the last 7 days, as far as they are kept, newest first. */
export const loadAlerts = async () => (await savedAlerts()).map(s => s.alert).filter(a => Date.now() - a.at < 7 * 86_400_000).sort((a, b) => b.at - a.at);

// ---------- Relay ----------

export class RelayError extends Error {
  constructor(code) { super(code); this.code = code; }
}

async function call(op, data = {}) {
  let reply;
  try {
    reply = await fetch(RELAY, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ op, ...data }),
      cache: 'no-store', credentials: 'omit', signal: AbortSignal.timeout(15000),
    });
  } catch (e) { throw new RelayError(e.name === 'TimeoutError' ? 'timeout' : 'offline'); } // After a timeout, the relay may still have had it.
  const json = await reply.json().catch(() => null);
  if (json?.ok !== true) throw new RelayError(json?.error ?? 'server');
  return json;
}
export const alertKey = async () => (await call('key')).key;

// ---------- Sealing ----------

const derive = (key, info, salt = new Uint8Array(0)) => ({ name: 'HKDF', hash: 'SHA-256', salt, info: text.encode(info) });
const aes = { name: 'AES-GCM', length: 256 };
const sealKey = (key, info, salt) => crypto.subtle.deriveKey(derive(key, info, salt), key, aes, false, ['encrypt', 'decrypt']);

async function seal(key, place, value) {
  const iv = random(12);
  const sealed = new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: text.encode(place) }, key, text.encode(JSON.stringify(value))));
  const out = new Uint8Array(12 + sealed.length);
  out.set(iv);
  out.set(sealed, 12);
  return encode(out);
}
async function open(key, place, message) {
  const data = decode(message);
  const plain = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: data.slice(0, 12), additionalData: text.encode(place) }, key, data.slice(12));
  return JSON.parse(untext.decode(plain));
}

// ---------- Pairing ----------

/** Reads the text of a QR code (or a page address holding one). Returns null if it isn't a FocusGuard code. */
export function readCode(value) {
  const m = /(?:^|#)1\.([\w-]{22})\.([\w-]{22})\.([\w-]{87})(?:\.([\w-]{1,120}))?$/.exec(value.trim());
  return m && { pc: m[1], secret: m[2], pcPublic: m[3], name: nameIn(m[4]) };
}

/** The PC's name, which PCs since 0.7.8 put at the end of their code. It is only a suggestion for the Home Screen icon. */
function nameIn(part) {
  try { return part ? untext.decode(decode(part)).trim() : ''; }
  catch { return ''; }
}

/** Asks the PC behind a code to accept this phone. The PC's first snapshot, which arrives with polling, shows that it did. */
export async function pair(code, name) {
  const secret = decode(code.secret);
  const base = await crypto.subtle.importKey('raw', secret, 'HKDF', false, ['deriveKey', 'deriveBits']);
  const pairId = encode(await crypto.subtle.deriveBits(derive(base, 'focusguard/pair-id/v1'), base, 128));
  const pairKey = await sealKey(base, 'focusguard/pair/v1');

  const own = await crypto.subtle.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveBits']);
  const other = await crypto.subtle.importKey('raw', decode(code.pcPublic), { name: 'ECDH', namedCurve: 'P-256' }, false, []);
  const shared = await crypto.subtle.importKey('raw', await crypto.subtle.deriveBits({ name: 'ECDH', public: other }, own.privateKey, 256), 'HKDF', false, ['deriveKey']);

  const phone = randomId();
  const token = randomId(32);
  const pc = {
    id: code.pc, phone, token, n: 0, have: {}, v: {}, data: {},
    up: await sealKey(shared, `focusguard/up/v1|${code.pc}|${phone}`, secret),
    down: await sealKey(shared, `focusguard/down/v1|${code.pc}|${phone}`, secret),
  };
  const tokenHash = [...new Uint8Array(await crypto.subtle.digest('SHA-256', text.encode(token)))].map(b => b.toString(16).padStart(2, '0')).join('');
  const pub = encode(await crypto.subtle.exportKey('raw', own.publicKey));
  await call('phone.pair', { pc: pc.id, pair: pairId, phone, token, body: await seal(pairKey, `pair|${pc.id}|${phone}`, { pub, name, tokenHash }) });
  await savePc(pc);
  return pc;
}

// ---------- Talking to a paired PC ----------

const login = pc => ({ pc: pc.id, phone: pc.phone, token: pc.token });

/**
 * Fetches anything new. Returns the names of the snapshots that changed.
 * With line false, it also asks for an address for openLine, which is left in pc.line if the website has that.
 */
export async function poll(pc, line = true) {
  const reply = await call('phone.poll', { ...login(pc), have: pc.have, line });
  if (reply.line) pc.line = reply.line;
  pc.lineWorks = reply.lineWorks === true;
  pc.clock = reply.time - Date.now(); // How far this phone's clock is from the relay's.
  pc.seenAt = Date.now() - reply.pcSeen * 1000;
  const changed = [], news = {};
  for (const [slot, { version, body }] of Object.entries(reply.slots)) {
    pc.have[slot] = version;
    let snapshot;
    try { snapshot = await open(pc.down, `down|${pc.id}|${pc.phone}|${slot}`, body); }
    catch { continue; } // Not sealed by this PC for this phone.
    if (snapshot.v <= (pc.v[slot] ?? 0)) continue; // An older one, sent again.
    pc.v[slot] = snapshot.v;
    news[slot] = snapshot.d;
    changed.push(slot);
  }
  Object.assign(pc.data, inOurWords(news));
  if (changed.length) await savePc(pc);
  return changed;
}

/**
 * Keeps a connection open that says when to poll (cloudflare/worker.js). Calls check() for that and once it opens, and
 * closed(seconds) once if it ends by itself, with how long it was open. Returns a function that closes it. Throws if the
 * browser won't accept the address.
 */
export function openLine(address, check, closed) {
  const line = new WebSocket(address);
  let opened = 0;
  let ended = false;
  let heard = Date.now();
  const end = quietly => {
    if (ended) return;
    ended = true;
    clearInterval(ping);
    line.close();
    if (!quietly) closed(opened ? (Date.now() - opened) / 1000 : 0);
  };
  // A connection can be cut without this end hearing of it.
  const ping = setInterval(() => {
    if (Date.now() - heard > 45_000) end();
    else if (opened) line.send('ping');
  }, 20_000);
  line.onopen = () => { opened = Date.now(); heard = Date.now(); check(); };
  line.onmessage = e => { heard = Date.now(); if (e.data === 'check') check(); };
  line.onclose = line.onerror = () => end();
  return () => end(true);
}

const queues = new Map();
/**
 * Sends one command. Its result comes back in the "now" snapshot under the returned id.
 * Commands go one at a time, because the PC ignores one that arrives after a later one.
 */
export function send(pc, command) {
  const turn = (queues.get(pc.id) ?? Promise.resolve()).then(() => sendNow(pc, command));
  queues.set(pc.id, turn.catch(() => {}));
  return turn;
}
async function sendNow(pc, command) {
  const id = randomId(6);
  pc.n = Math.max(pc.n + 1, Math.round(Date.now() + (pc.clock ?? 0)));
  await savePc(pc); // Saved first, so a number is never used twice.
  const rules = command.do === 'useRules' || undefined; // Longer than the rest, and kept for a PC that is off.
  await call('phone.send', { ...login(pc), rules, body: await seal(pc.up, `up|${pc.id}|${pc.phone}`, { ...command, id, n: pc.n }) });
  return id;
}

/** Disconnects this phone and deletes its keys. */
export async function leave(pc) {
  try { await call('phone.leave', login(pc)); }
  catch (e) { if (e.code !== 'gone') throw e; }
  await forget(pc);
}
/** Deletes everything this phone keeps about a PC. */
export async function forget(pc) {
  await deletePc(pc.id);
  try { for (const { request, alert } of await savedAlerts()) if (alert.pc === pc.id) await (await caches.open(ALERTS)).delete(request); }
  catch (e) { console.warn('Alerts not deleted', e); } // The keys have gone, which matters most.
}
