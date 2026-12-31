// Checks what ios/apple.mjs asks Apple, with a stand-in for Apple:  node ios/Tests/apple.mjs
import assert from 'node:assert/strict';
import { generateKeyPairSync, verify } from 'node:crypto';
import { prepare } from '../apple.mjs';

const { privateKey, publicKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
const env = { APPLE_KEY: privateKey.export({ type: 'pkcs8', format: 'pem' }), APPLE_KEY_ID: 'KEY', APPLE_ISSUER: 'issuer' };
const ids = [{ id: 'other', attributes: { identifier: 'uk.focuscollie.app.alerts.old' } }], has = {}, apps = [];
const changes = [];
async function apple(address, { method, body, headers }) {
  const [head, claims, signature] = headers.Authorization.replace('Bearer ', '').split('.');
  assert(verify('sha256', Buffer.from(`${head}.${claims}`), { key: publicKey, dsaEncoding: 'ieee-p1363' }, Buffer.from(signature, 'base64url')));
  const { iat, exp, aud } = JSON.parse(Buffer.from(claims, 'base64url'));
  assert(exp - iat <= 1200 && aud === 'appstoreconnect-v1');
  const path = new URL(address).pathname.replace('/v1/', ''), sent = body && JSON.parse(body).data;
  let data;
  if (method === 'POST') {
    changes.push(path);
    if (path === 'bundleIds') ids.push(data = { id: `id${ids.length}`, attributes: sent.attributes });
    else (has[sent.relationships.bundleId.data.id] ??= []).push(data = { attributes: sent.attributes });
  } else data = path === 'bundleIds' ? ids : path === 'apps' ? apps : has[path.split('/')[1]] ?? [];
  return { ok: true, json: async () => ({ data }) };
}
assert.equal(await prepare(env, apple), false);
assert.deepEqual(ids.slice(1).map(x => x.attributes.identifier), ['uk.focuscollie.app', 'uk.focuscollie.app.alerts']);
assert.deepEqual(Object.values(has).map(x => x.length), [3, 1]);
changes.length = 0;
apps.push({ attributes: { bundleId: 'uk.focuscollie.app' } });
assert.equal(await prepare(env, apple), true);
assert.deepEqual(changes, [], 'Nothing is registered twice');
await assert.rejects(prepare(env, async () => ({ ok: false, json: async () => ({ errors: [{ detail: 'No.' }] }) })), /Apple refused bundleIds: No\./);
console.log('All passed');
