// Asks the app itself (Bridge.swift) for what the page can't or shouldn't do: keys, messages, alerts, Face ID and the camera.
import { RelayError } from './web-link.js';

export async function native(op, args = {}) {
  const { ok, error } = await webkit.messageHandlers.native.postMessage({ op, ...args });
  if (error) throw new RelayError(error);
  return ok;
}
