// Asks the app itself (Bridge.swift) for what the page can't or shouldn't do: keys, messages, alerts, Face ID and the camera.
import { RelayError } from './web-link.js';

export async function native(op, args = {}) {
  const { ok, error } = await webkit.messageHandlers.native.postMessage({ op, ...args });
  if (error) throw new RelayError(error);
  // A copy, because two things that are the same object in Swift, such as two empty dictionaries, are one object here as well.
  return ok === undefined ? ok : JSON.parse(JSON.stringify(ok));
}

/** iOS moves the whole page up to show a box above the keyboard, and what is fixed at the top moves with it. */
const pushed = () => document.documentElement.style.setProperty('--pushed', `${Math.max(0, visualViewport.offsetTop)}px`);
visualViewport.addEventListener('resize', pushed);
visualViewport.addEventListener('scroll', pushed);
