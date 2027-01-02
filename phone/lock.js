// The phone app's own lock: a PIN chosen while connecting, and optionally the phone's Face ID, Touch ID or fingerprint.
// It keeps people out of the app on this phone. It isn't sent anywhere, and it isn't the PC's PIN.

import { appStore, decode, encode } from './link.js';
import { many, tr } from './words.js';

const ROUNDS = 600_000;
const FREE_TRIES = 5;
const PIN_COUNTS_FOR = 5 * 60_000;
const WAITS = [1, 2, 5]; // minutes after each wrong PIN from the fifth on; the last one repeats

let lock = null; // { id, salt, hash, rounds, tries, face }
let pinAt = -Infinity; // when the PIN was last typed, on the same clock; Face ID doesn't count
let openAt = 0;  // On performance.now(), so changing the phone's clock doesn't shorten a wait.

const save = async next => { await appStore.put(next); lock = next; };
const waitFor = tries => tries < FREE_TRIES ? 0 : WAITS[Math.min(tries - FREE_TRIES, WAITS.length - 1)] * 60_000;

export async function loadLock() {
  lock = await appStore.get('lock') ?? null;
  if (lock) openAt = performance.now() + waitFor(lock.tries); // Closing the app doesn't skip a wait either.
}
/** Turns off Face ID that was turned on before the app warned about it plainly. True until the person has been told. */
export async function dropOldFace() {
  if (lock?.face && !lock.faceSure) await save({ ...lock, face: null, faceGone: true });
  return !!lock?.faceGone;
}
export const toldFaceGone = () => save({ ...lock, faceGone: false });
/** Whether the person holding the phone has just shown that they know the PIN. */
export const pinJustTyped = () => performance.now() - pinAt < PIN_COUNTS_FOR;
export const forgetPinTyped = () => { pinAt = -Infinity; };
export const hasLock = () => lock !== null;
export const clearLock = async () => { await appStore.delete('lock'); lock = null; openAt = 0; };

async function hashOf(pin, salt, rounds) {
  const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(pin), 'PBKDF2', false, ['deriveBits']);
  return encode(await crypto.subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt: decode(salt), iterations: rounds }, key, 256));
}

export async function setPhonePin(pin) {
  const salt = encode(crypto.getRandomValues(new Uint8Array(16)));
  await save({ id: 'lock', salt, hash: await hashOf(pin, salt, ROUNDS), rounds: ROUNDS, tries: 0, face: lock?.face ?? null, faceSure: lock?.faceSure ?? false });
  openAt = 0;
  pinAt = performance.now();
}

let checking = Promise.resolve();
/** Returns null when the PIN is right, otherwise what to tell the person. */
export function checkPhonePin(pin) {
  const turn = checking.then(() => check(pin));
  checking = turn.catch(() => {});
  return turn;
}
async function check(pin) {
  const left = openAt - performance.now();
  if (left > 0) return left > 60_000 ? many(Math.ceil(left / 60_000), 'Too many wrong PINs. Keep this open and try again in {0} minutes.', 'Too many wrong PINs. Keep this open and try again in {0} minutes.')
    : many(Math.ceil(left / 1000), 'Too many wrong PINs. Keep this open and try again in {0} seconds.', 'Too many wrong PINs. Keep this open and try again in {0} seconds.');
  await save({ ...lock, tries: lock.tries + 1 }); // Counted first, so closing the app in the middle doesn't give a free try.
  if (await hashOf(pin, lock.salt, lock.rounds) === lock.hash) {
    await save({ ...lock, tries: 0 });
    pinAt = performance.now();
    return null;
  }
  const wait = waitFor(lock.tries);
  openAt = performance.now() + wait;
  return wait ? many(wait / 60_000, 'Wrong PIN. Try again in {0} minute.', 'Wrong PIN. Try again in {0} minutes.') : tr('Wrong PIN.');
}

// ---------- Face ID, Touch ID or fingerprint ----------

const random = n => crypto.getRandomValues(new Uint8Array(n));
let asking = null;

export const faceOn = () => !!lock?.face && !!lock.faceSure;
export const canUseFace = async () => {
  try { return await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable(); }
  catch { return false; }
};
export const stopAskingFace = () => { asking?.abort(); asking = null; };

/** Must run straight from a tap. Throws if the person cancels. */
export async function turnOnFace() {
  const made = await navigator.credentials.create({ publicKey: {
    challenge: random(32), rp: { name: 'FocusCollie' }, user: { id: random(16), name: 'FocusCollie app lock', displayName: 'FocusCollie app lock' },
    pubKeyCredParams: [{ type: 'public-key', alg: -7 }, { type: 'public-key', alg: -257 }],
    authenticatorSelection: { authenticatorAttachment: 'platform', residentKey: 'discouraged', userVerification: 'required' }, timeout: 60_000,
  } });
  await save({ ...lock, face: encode(made.rawId), faceSure: true });
}
export const turnOffFace = () => save({ ...lock, face: null, faceSure: false });

/** Asks the phone to check who is holding it. True only if it did. */
export async function checkFace() {
  if (!faceOn()) return false;
  stopAskingFace();
  const mine = asking = new AbortController();
  try {
    const answer = await navigator.credentials.get({ signal: mine.signal, publicKey: {
      challenge: random(32), allowCredentials: [{ type: 'public-key', id: decode(lock.face), transports: ['internal'] }], userVerification: 'required', timeout: 60_000,
    } });
    const checked = new Uint8Array(answer.response.authenticatorData)[32] & 4; // The "user verified" flag.
    return !mine.signal.aborted && encode(answer.rawId) === lock?.face && checked !== 0;
  } catch { return false; }
  finally { if (asking === mine) asking = null; }
}
