// A phone and a relay in one, for tests/e2e/cut-off.ps1: it takes what a PC sends and opens the alerts as the phone would.
//   node fake-relay.mjs seed <folder>    makes a phone, as FocusGuard keeps it (phones.json), and its keys (keys.json)
//   node fake-relay.mjs run <folder>     answers on port 8080 and adds each alert to alerts.jsonl
import { createServer } from 'node:http';
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { createDecipheriv, createECDH, hkdfSync, randomBytes } from 'node:crypto';

const [, , what, folder] = process.argv;
const key = bytes => randomBytes(bytes).toString('base64url');
const hkdf = (secret, salt, info, length) => Buffer.from(hkdfSync('sha256', secret, salt, info, length));

if (what === 'seed') {
  const browser = createECDH('prime256v1');
  browser.generateKeys();
  const keys = { secret: browser.getPrivateKey('base64url'), auth: key(16), phone: key(16) };
  const now = Date.now();
  writeFileSync(join(folder, 'keys.json'), JSON.stringify(keys));
  writeFileSync(join(folder, 'phones.json'), JSON.stringify({
    pcId: key(16), pcToken: key(32),
    phones: [{ id: keys.phone, name: 'Test phone', pairedAt: new Date(now - 86_400_000).toISOString(), upKey: key(32), downKey: key(32),
      push: { endpoint: 'https://push.test/1', p256dh: browser.getPublicKey('base64url'), auth: keys.auth } }],
    // Nearly long enough to be told about, so the test needn't wait a quarter of an hour.
    cutOff: { since: new Date(now - 1_200_000).toISOString(), lastTry: new Date(now).toISOString(), wasOnline: true, online: '00:14:50' },
  }));
} else {
  const { secret, auth, phone } = JSON.parse(readFileSync(join(folder, 'keys.json')));
  /** RFC 8291, the other way round from PhoneCrypto.EncryptPush. */
  function open(sent) {
    const bytes = Buffer.from(sent, 'base64url'), salt = bytes.subarray(0, 16), server = bytes.subarray(21, 86);
    const browser = createECDH('prime256v1');
    browser.setPrivateKey(secret, 'base64url');
    const shared = hkdf(browser.computeSecret(server), Buffer.from(auth, 'base64url'), Buffer.concat([Buffer.from('WebPush: info\0'), browser.getPublicKey(), server]), 32);
    const cipher = createDecipheriv('aes-128-gcm', hkdf(shared, salt, 'Content-Encoding: aes128gcm\0', 16), hkdf(shared, salt, 'Content-Encoding: nonce\0', 12));
    cipher.setAuthTag(bytes.subarray(-16));
    const plain = Buffer.concat([cipher.update(bytes.subarray(86, -16)), cipher.final()]);
    return JSON.parse(plain.subarray(0, plain.lastIndexOf(2)));
  }
  createServer(async (req, res) => {
    let body = '';
    for await (const part of req) body += part;
    const { op, body: sent } = JSON.parse(body);
    console.log(new Date().toISOString().slice(11, 23), op);
    if (op === 'pc.push') appendFileSync(join(folder, 'alerts.jsonl'), JSON.stringify(open(sent)) + '\n');
    const answer = op === 'pc.poll' ? { ok: true, time: Date.now(), next: 2, messages: [], watching: [], phones: [phone] } : { ok: true };
    res.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(answer));
  }).listen(8080, () => console.log('ready'));
}
