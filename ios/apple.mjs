// What an upload needs at Apple:  node ios/apple.mjs     (with APPLE_KEY, APPLE_KEY_ID and APPLE_ISSUER set, see docs/iphone-app.md)
// Registers the app's two ids if they aren't yet, then checks that the app has been made on App Store Connect, which only a person can do.
import { createPrivateKey, sign } from 'node:crypto';

const APP = 'uk.focuscollie.app';
const WANTED = [
  [APP, 'FocusCollie', ['PUSH_NOTIFICATIONS', 'ASSOCIATED_DOMAINS', 'APP_GROUPS']],
  [`${APP}.alerts`, 'FocusCollie alerts', ['APP_GROUPS']],
];

const b64 = value => Buffer.from(typeof value === 'string' ? value : JSON.stringify(value)).toString('base64url');
export function token(env, now = Math.floor(Date.now() / 1000)) {
  const words = `${b64({ alg: 'ES256', kid: env.APPLE_KEY_ID, typ: 'JWT' })}.${b64({ iss: env.APPLE_ISSUER, iat: now, exp: now + 600, aud: 'appstoreconnect-v1' })}`;
  return `${words}.${sign('sha256', Buffer.from(words), { key: createPrivateKey(env.APPLE_KEY), dsaEncoding: 'ieee-p1363' }).toString('base64url')}`;
}

export async function prepare(env, fetching = fetch) {
  const ask = async (path, body) => {
    const answer = await fetching(`https://api.appstoreconnect.apple.com/v1/${path}`, { method: body ? 'POST' : 'GET', body: body && JSON.stringify({ data: body }),
      headers: { Authorization: `Bearer ${token(env)}`, 'Content-Type': 'application/json' } });
    const got = await answer.json();
    if (!answer.ok) throw new Error(`Apple refused ${path.split('?')[0]}: ${(got.errors ?? []).map(e => e.detail ?? e.title).join(' ')}`);
    return got.data;
  };
  for (const [identifier, name, wanted] of WANTED) {
    // The filter also finds ids that only start the same.
    let id = (await ask(`bundleIds?filter[identifier]=${identifier}&limit=200`)).find(x => x.attributes.identifier === identifier);
    if (!id) {
      id = await ask('bundleIds', { type: 'bundleIds', attributes: { identifier, name, platform: 'IOS' } });
      console.log(`Registered ${identifier}`);
    }
    const has = (await ask(`bundleIds/${id.id}/bundleIdCapabilities`)).map(x => x.attributes.capabilityType);
    for (const capabilityType of wanted.filter(x => !has.includes(x))) {
      await ask('bundleIdCapabilities', { type: 'bundleIdCapabilities', attributes: { capabilityType }, relationships: { bundleId: { data: { type: 'bundleIds', id: id.id } } } });
      console.log(`Turned on ${capabilityType} for ${identifier}`);
    }
  }
  return (await ask(`apps?filter[bundleId]=${APP}`)).some(x => x.attributes.bundleId === APP);
}

if (import.meta.url === `file://${process.argv[1]}`) {
  if (!await prepare(process.env)) {
    console.log(`Apple knows the app's id now. Next, make the app on App Store Connect: Apps, +, New App, iOS, with the bundle ID ${APP}.`);
    process.exit(1);
  }
  console.log('The app is on App Store Connect');
}
