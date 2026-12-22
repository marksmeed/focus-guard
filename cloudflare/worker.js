// FocusGuard: holds an open connection from each PC, and from each phone while the app is open, so neither has to keep
// asking whether there is anything new. It only ever says "check"; the sealed messages are then collected from relay.php
// (docs/phone-link.md).
//
// relay.php signs every address used here with NUDGE_SECRET:
//   /listen/<name>/<expires>/<signature>   a PC or phone opens a WebSocket
//   /nudge/<name>/<expires>/<signature>    relay.php asks for "check" to be sent
// <name> is a hash of the PC's or phone's random id.

import { DurableObject } from 'cloudflare:workers';

const ADDRESS = /^\/(listen|nudge)\/([\w-]{43})\/(\d{10})\/([\w-]{43})$/;
const MAX_CONNECTIONS = 3; // one is used; an old one may not have noticed yet that it was cut off

const decode = s => Uint8Array.from(atob(s.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));

async function signed(secret, message, signature) {
  const text = new TextEncoder();
  const key = await crypto.subtle.importKey('raw', text.encode(secret), { name: 'HMAC', hash: 'SHA-256' }, false, ['verify']);
  return crypto.subtle.verify('HMAC', key, decode(signature), text.encode(message));
}

export default {
  async fetch(request, env) {
    const [, use, name, expires, signature] = ADDRESS.exec(new URL(request.url).pathname) ?? [];
    if (!use || !env.NUDGE_SECRET) return new Response('Not found', { status: 404 });
    if (Number(expires) < Date.now() / 1000 || !await signed(env.NUDGE_SECRET, `${use}|${name}|${expires}`, signature)) return new Response('Refused', { status: 403 });
    if (use === 'listen' ? request.headers.get('Upgrade')?.toLowerCase() !== 'websocket' : request.method !== 'POST') return new Response('Bad request', { status: 400 });
    return env.LINES.getByName(name).fetch(request);
  },
};

/** The connection of one PC or phone. It sleeps, at no cost, whenever it has nothing to say. */
export class Line extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair('ping', 'pong')); // Answered without waking this up.
  }

  async fetch(request) {
    if (request.method === 'POST') {
      let sent = 0;
      for (const ws of this.ctx.getWebSockets()) {
        try { ws.send('check'); sent++; } catch { /* It has just closed. */ }
      }
      return Response.json({ sent });
    }
    const old = this.ctx.getWebSockets().map(ws => [ws.deserializeAttachment() ?? 0, ws]).sort((a, b) => b[0] - a[0]);
    for (const [, ws] of old.slice(MAX_CONNECTIONS - 1)) ws.close(4000, 'replaced');
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server);
    server.serializeAttachment(Date.now());
    return new Response(null, { status: 101, webSocket: client });
  }

  webSocketMessage(ws) { ws.close(4001, 'only ping'); } // "ping" never gets this far, and nothing else is expected.
  webSocketClose(ws) { try { ws.close(); } catch { /* Already closed. */ } }
  webSocketError() {}
}
