// Reads what the made-up relay noted during tests/windows/shutdown.ps1:  node shutdown-check.mjs <relay.log>
// Each time Windows went off, FocusGuard must have said goodbye, and asked for nothing after that until Windows was back.
// It must also have stopped in time, or the parent hears at the next start that it "stopped without closing properly".
import { readFileSync } from 'node:fs';

const lines = readFileSync(process.argv[2], 'utf8').split('\n').filter(Boolean);
let rounds = 0, bad = 0;
lines.forEach((line, i) => {
  const way = /note going ([\w-]+)/.exec(line)?.[1];
  if (!way) return;
  rounds++;
  const rest = lines.slice(i + 1);
  const until = rest.findIndex(l => l.includes('note back'));
  const seen = (until < 0 ? rest : rest.slice(0, until)).map(l => l.split(' '));
  // Starting again takes far longer than this, so what comes within it was still from before.
  const at = t => Date.parse(`2000-01-01T${t}Z`), from = at(line.split(' ')[0]);
  const last = seen.filter(([t]) => (at(t) - from + 86_400_000) % 86_400_000 < 90_000);
  const bye = last.findLastIndex(([, op]) => op === 'pc.bye');
  const gap = last.findIndex(([t], n) => n > bye && at(t) - at(last[n - 1]?.[0] ?? t) > 8_000);
  const after = bye < 0 ? [] : last.slice(bye + 1, gap < 0 ? undefined : gap).filter(([, op]) => op === 'pc.poll');
  // Without a network nobody can hear it.
  const ok = way === 'no-network' || (bye >= 0 && after.length === 0);
  if (!ok) bad++;
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${way}: ${bye < 0 ? 'no goodbye' : `goodbye ${(at(last[bye][0]) - from) / 1000} s after it was asked to`}${after.length ? `, but asked again ${after.length} times` : ''}`);
});
const unclean = lines.map(l => /note unclean (\d+)/.exec(l)?.[1]).filter(Boolean).map(Number);
const wrong = unclean.flatMap((n, i) => i && n > unclean[i - 1] ? [i] : []);
if (unclean.length < 2 || wrong.length) { console.log(`FAIL  FocusGuard did not stop properly in round ${wrong.join(', ') || '?'} (${unclean})`); bad++; }
else console.log('PASS  FocusGuard stopped properly each time');
if (!lines.some(l => l.includes('note finished'))) { console.log('FAIL  Windows did not get through all the ways'); bad++; }
process.exit(bad || !rounds ? 1 : 0);
