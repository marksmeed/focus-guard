// Takes the place of phone/lock.js in the iPhone app. The phone PIN works the same way, and is kept in the Keychain. Face ID
// is asked for by the app, which only accepts a face or fingerprint, never the iPhone's passcode, and turns it off when a
// face or fingerprint was added or removed since.
import * as web from './web-lock.js';
import { native } from './native.js';

export * from './web-lock.js';

let face = { can: false, on: false, changed: false };

export async function loadLock() {
  await web.loadLock();
  face = await native('face');
}
export const canUseFace = async () => (await native('face')).can;
export const faceOn = () => face.on;
export const dropOldFace = async () => face.changed;
export const toldFaceGone = turnOffFace;
export async function turnOnFace() {
  if (!await native('faceOn')) throw new Error('Not turned on');
  face = await native('face');
}
export async function turnOffFace() {
  await native('faceOff');
  face = await native('face');
}
export const checkFace = async () => face.on && await native('faceCheck');
export const stopAskingFace = () => { native('faceStop').catch(() => {}); };
export async function clearLock() {
  await web.clearLock();
  await turnOffFace();
}
