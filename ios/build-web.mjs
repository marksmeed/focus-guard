// Puts together the page inside the iPhone app: the phone app's own files (phone/), with the ones in ios/Web in place of
// those that the app does itself.   node ios/build-web.mjs <folder>
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const root = new URL('..', import.meta.url).pathname;
const out = process.argv[2];
if (!out) { console.error('Usage: node ios/build-web.mjs <folder>'); process.exit(2); }

rmSync(out, { recursive: true, force: true });
mkdirSync(join(out, 'vendor'), { recursive: true });
mkdirSync(join(out, 'icons'));
const phone = (from, to = from) => cpSync(join(root, 'phone', from), join(out, to));
for (const file of ['app.js', 'opening.js', 'rules.js', 'vendor/inter.woff2', 'vendor/qrcode.mjs', 'icons/shield.svg', 'icons/apple-180.png']) phone(file);
phone('link.js', 'web-link.js');
phone('lock.js', 'web-lock.js');
for (const file of ['link.js', 'lock.js', 'manifest.js', 'native.js', 'made-up.js', 'slides.js']) cpSync(join(root, 'ios/Web', file), join(out, file));
writeFileSync(join(out, 'style.css'), readFileSync(join(root, 'phone/style.css'), 'utf8') + readFileSync(join(root, 'ios/Web/more.css'), 'utf8'));

/** Changes what must be there, so that a change in phone/ can't quietly undo it. */
const swap = (text, from, to) => { if (!text.includes(from)) throw new Error(`index.html no longer has ${from}`); return text.replaceAll(from, to); };
let page = readFileSync(join(root, 'phone/index.html'), 'utf8');
// The page itself talks to nobody but the Worker that says when there is news. Messages go through the app.
page = swap(page, "connect-src 'self' ", 'connect-src ');
page = swap(page, "manifest-src 'self' data:; worker-src 'self'", "manifest-src 'none'; worker-src 'none'");
page = swap(page, "'self'", "'self' focuscollie://localhost");
page = swap(page, 'viewport-fit=cover', 'viewport-fit=cover, interactive-widget=resizes-content');
writeFileSync(join(out, 'index.html'), page);
