// Checks worker.js against a running copy (needs Node 22):
//   echo NUDGE_SECRET=test > .dev.vars && npx wrangler dev --port 8787
//   node test.mjs http://localhost:8787 test
import { createHash, createHmac } from 'node:crypto';

const [, , base, secret] = process.argv;
const nameOf = id => createHash('sha256').update(`focusguard/line|${id}`).digest('base64url');
const address = (use, id, { seconds = 60, key = secret, signedUse = use } = {}) => {
  const expires = Math.floor(Date.now() / 1000) + seconds;
  return `${base}/${use}/${nameOf(id)}/${expires}/${createHmac('sha256', key).update(`${signedUse}|${nameOf(id)}|${expires}`).digest('base64url')}`;
};
const nudge = async (id, options) => {
  const reply = await fetch(address('nudge', id, options), { method: 'POST' });
  return reply.ok ? (await reply.json()).sent : reply.status;
};
const listen = (id, options) => new Promise((done, fail) => {
  const ws = new WebSocket(address('listen', id, options).replace('http', 'ws'));
  ws.heard = [];
  ws.onmessage = e => ws.heard.push(e.data);
  ws.onclose = e => { ws.code = e.code; };
  ws.onopen = () => done(ws);
  ws.onerror = () => fail(new Error('refused'));
});
/** Waits for something to be as wanted, for up to 5 seconds. A busy machine can take a while. */
const until = async (want, get) => {
  let got;
  for (const end = Date.now() + 5000; ;) {
    got = await get();
    if (JSON.stringify(got) === JSON.stringify(want) || Date.now() > end) return got;
    await new Promise(r => setTimeout(r, 50));
  }
};

let failed = 0;
const check = (what, want, got) => {
  const ok = JSON.stringify(want) === JSON.stringify(got);
  if (!ok) failed++;
  console.log(ok ? 'ok   ' : 'FAIL ', what, ok ? '' : `: wanted ${JSON.stringify(want)}, got ${JSON.stringify(got)}`);
};
const run = Math.random().toString(36);
const [one, two] = [`${run}1`, `${run}2`];

check('nobody listening', 0, await nudge(one));
const a = await listen(one);
const b = await listen(two);
check('one is told', 1, await nudge(one));
check('it hears "check"', ['check'], await until(['check'], () => a.heard));
check('another PC hears nothing', [], b.heard);
a.send('ping');
check('a ping is answered', ['check', 'pong'], await until(['check', 'pong'], () => a.heard));

check('wrong secret', 403, await nudge(one, { key: 'x' }));
check('too old', 403, await nudge(one, { seconds: -5 }));
check("an address for listening can't be used to nudge", 403, await nudge(one, { signedUse: 'listen' }));
check('wrong secret for listening', 'refused', await listen(one, { key: 'x' }).catch(e => e.message));
check('listening needs a WebSocket', 400, (await fetch(address('listen', one))).status);
check('anything else', 404, (await fetch(base)).status);

const more = [await listen(one), await listen(one), await listen(one)];
check('a fourth connection closes the oldest', [4000, 3], await until([4000, 3], async () => [a.code, await nudge(one)]));
more[0].send('hello');
check('anything but a ping closes the connection', 4001, await until(4001, () => more[0].code));
for (const ws of [b, ...more]) ws.close();
check('closed ones are forgotten', 0, await until(0, () => nudge(one)));
console.log(failed ? `\n${failed} failed` : '\nAll passed');
process.exit(failed ? 1 : 0);
