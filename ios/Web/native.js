// Asks the app itself (Bridge.swift) for what the page can't or shouldn't do: keys, messages, alerts, Face ID and the camera.
import { RelayError } from './web-link.js';

export async function native(op, args = {}) {
  const { ok, error } = await webkit.messageHandlers.native.postMessage({ op, ...args });
  if (error) throw new RelayError(error);
  return ok;
}

/** iOS moves the whole page up to show a box above the keyboard, and what is fixed at the top moves with it. */
const pushed = () => document.documentElement.style.setProperty('--pushed', `${Math.max(0, visualViewport.offsetTop)}px`);
visualViewport.addEventListener('resize', pushed);
visualViewport.addEventListener('scroll', pushed);
