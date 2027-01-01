// Takes the place of phone/link.js in the iPhone app, with the same functions. The keys stay in the iPhone's Keychain and
// messages are sealed and opened by the app (Link.swift), so this page only ever sees what they say.
import { decode, encode, openLine, randomId, readCode, RelayError } from './web-link.js';
import { native } from './native.js';
import { MADE_UP, madeUpAnswer, madeUpNews, makeUp } from './made-up.js';

export { decode, encode, openLine, randomId, readCode, RelayError };

/** Without what is undefined, which the app would take for a null. */
const plain = value => JSON.parse(JSON.stringify(value));

export async function loadPcs() {
  const saved = (await native('pcs')).map(pc => ({ have: {}, v: {}, ...pc }));
  return localStorage.madeUp ? [...saved, makeUp()] : saved;
}
export const appStore = {
  get: id => native('get', { id }),
  put: item => native('put', { item: plain(item) }),
  delete: id => native('delete', { id }),
};
export const loadAlerts = () => native('alerts');
export const alertKey = async () => 'QVBO'; // Apple's alerts need no key from the website, so any will do. The same is in manifest.js.

export const pair = (code, name) => native('pair', { pc: code.pc, secret: code.secret, pcPublic: code.pcPublic, name });

export async function poll(pc, line = true) {
  if (pc.madeUp) return madeUpNews(pc);
  const { changed, v, clock, seenAt, lineWorks, line: address } = await native('poll', { pc: pc.id, line });
  if (address) pc.line = address;
  Object.assign(pc, { clock, seenAt, lineWorks });
  Object.assign(pc.v, v);
  Object.assign(pc.data, changed);
  return Object.keys(changed);
}

/** The page only changes one thing about a PC by itself: the rules waiting for one that is off (useRules in app.js). */
export const savePc = async pc => { if (!pc.madeUp) await native('keep', { pc: pc.id, queued: plain(pc.queued ?? null) }); };

const queues = new Map();
/** Commands go one at a time, because the PC ignores one that arrives after a later one. */
export function send(pc, command) {
  if (pc.madeUp) return madeUpAnswer(pc, command);
  const turn = (queues.get(pc.id) ?? Promise.resolve()).then(() => native('send', { pc: pc.id, command: plain(command) }));
  queues.set(pc.id, turn.catch(() => {}));
  return turn;
}

export async function leave(pc) {
  if (!pc.madeUp) await native('leave', { pc: pc.id });
  await forget(pc);
}
export async function forget(pc) {
  if (pc.id === MADE_UP) delete localStorage.madeUp;
  else await native('forget', { pc: pc.id });
}
