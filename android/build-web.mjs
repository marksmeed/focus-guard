// Puts together the page inside the Android app: the one from the iPhone app (ios/build-web.mjs), with bridge.js in front, the
// phone app's own scanner, and Android's words.   node android/build-web.mjs <folder>
import { execFileSync } from 'node:child_process';
import { cpSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const out = process.argv[2];
if (!out) { console.error('Usage: node android/build-web.mjs <folder>'); process.exit(2); }

execFileSync(process.execPath, [join(root, 'ios/build-web.mjs'), out], { stdio: 'inherit' });
cpSync(join(root, 'android/Web/bridge.js'), join(out, 'bridge.js'));
cpSync(join(root, 'phone/vendor/jsQR.js'), join(out, 'vendor/jsQR.js'));

/** Changes what must be there, so that a change for the iPhone can't quietly undo it. */
function change(file, ...swaps) {
  let text = readFileSync(join(out, file), 'utf8');
  for (const [from, to] of swaps) {
    if (!text.includes(from)) throw new Error(`${file} no longer has ${from}`);
    text = text.replaceAll(from, to);
  }
  writeFileSync(join(out, file), text);
}
change('index.html', ["'self' focuscollie://localhost", "'self'"], ['<script src="manifest.js"></script>', '<script src="bridge.js"></script>\n<script src="manifest.js"></script>']);
change('manifest.js', ['iPhone: true', 'iPhone: false'],
  [/faceNote: '.*',/.exec(readFileSync(join(out, 'manifest.js'), 'utf8'))?.[0] ?? 'faceNote', `faceNote: 'Only a fingerprint or face set up on this phone opens it, not the phone’s own PIN or pattern. If your child’s is set up on it too, use the phone PIN instead.',
      faceChanged: 'A fingerprint or face was added or removed on this phone, so FocusCollie needs your phone PIN. If that wasn’t you, check the fingerprints and faces in the phone’s settings.',
      alertsOff: 'Alerts are off for this app. Turn on notifications for FocusCollie in your phone’s settings.',`],
  ["      scan: () => ask('scan'),\n", '']); // The scanner on the page works in Android as it does in Chrome.
change('made-up.js', ['My iPhone', 'My phone']);
