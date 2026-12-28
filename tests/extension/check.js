// Checks extension/google-without-ai in Chromium, where every site is a stand-in on this machine: node tests/extension/check.js
// Which kinds of results have no AI answer was looked at by hand on Google itself (December 2026).
const { chromium } = require('playwright');
const http = require('http'), fs = require('fs'), os = require('os'), path = require('path');
const ext = path.resolve(__dirname, '../../extension/google-without-ai');
let failed = 0;
const check = (name, ok, more = '') => { console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${ok ? '' : `: ${more}`}`); if (!ok) failed++; };

(async () => {
  const server = http.createServer((_, r) => { r.setHeader('content-type', 'text/html'); r.end('<title>ok</title>'); }).listen(0);
  const port = server.address().port;
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'ext'));
  const context = await chromium.launchPersistentContext(profile, {
    channel: 'chromium', viewport: { width: 1280, height: 800 }, locale: 'en-GB',
    args: ['--no-sandbox', `--disable-extensions-except=${ext}`, `--load-extension=${ext}`,
      `--host-resolver-rules=MAP * 127.0.0.1:${port}`, '--no-proxy-server', '--disable-features=HttpsUpgrades,HttpsFirstBalancedModeAutoEnable'],
  });
  const worker = context.serviceWorkers()[0] || await context.waitForEvent('serviceworker');
  const id = worker.url().split('/')[2];
  const page = await context.newPage();
  const at = async address => { await page.goto(address).catch(e => console.log(e.message.split('\n')[0])); return page.url(); };
  const enabled = () => worker.evaluate(() => chrome.declarativeNetRequest.getEnabledRulesets());

  const g = 'http://www.google.com';
  for (const [name, from, to] of [
    ['a search shows the web results', `${g}/search?q=why+sky&hl=en`, `${g}/search?q=why+sky&hl=en&udm=14`],
    ['words that look like a setting are left alone', `${g}/search?q=udm%3D2`, `${g}/search?q=udm%3D2&udm=14`],
    ['another country', 'http://www.google.co.uk/search?q=a', 'http://www.google.co.uk/search?q=a&udm=14'],
    ['AI Mode', `${g}/search?udm=50&q=a`, `${g}/search?q=a&udm=14`],
    ['AI Mode with another kind of result as well', `${g}/search?q=a&udm=2&udm=50`, `${g}/search?q=a&udm=14`],
    ['the plain page for old phones', `${g}/xhtml?q=a`, `${g}/xhtml?q=a&udm=14`],
    ['two slashes', `${g}//search?q=a`, `${g}//search?q=a&udm=14`],
    ['AI Mode from the home page', `${g}/?q=a&udm=50`, `${g}/?q=a&udm=14`],
    ['an unknown kind of result', `${g}/search?q=a&udm=33`, `${g}/search?q=a&udm=14`],
    ['a search by picture', `${g}/search?vsrid=x&udm=26`, `${g}/search?vsrid=x&udm=44`],
    ...['udm=2', 'udm=7', 'udm=12', 'udm=14&start=10', 'udm=local', 'udm=web', 'udm=vids', 'udm=short_vids', 'udm=forums', 'udm=books', 'tbm=isch', 'tbm=nws'].map(k => [`${k} stays`, `${g}/search?q=a&${k}`, `${g}/search?q=a&${k}`]),
    ['the home page', `${g}/`, `${g}/`],
    ['Maps', `${g}/maps?q=a`, `${g}/maps?q=a`],
    ['another site', 'http://www.example.test/search?q=a', 'http://www.example.test/search?q=a'],
  ]) { const got = await at(from); check(name, got === to, got); }

  check('a % in the words is fine', await at(`${g}/search?q=50%25&udm=14`) === `${g}/search?q=50%25&udm=14`);
  await at(`${g}/maps`); // Google's own addresses never have a % here.
  for (const part of ['%73earch', '/s%65arch', '%77ebhp']) { const got = await at(`${g}/${part}?q=a&udm=50`); check(`${part} doesn't open`, !got.includes('?q=a'), got); }

  // Chrome quietly drops a rule whose pattern is too big for it.
  for (const rule of JSON.parse(fs.readFileSync(path.join(ext, 'rules.json')))) {
    const { isSupported, reason } = await worker.evaluate(regex => chrome.declarativeNetRequest.isRegexSupported({ regex, isCaseSensitive: false }), rule.condition.regexFilter);
    check(`Chrome accepts rule ${rule.id}`, isSupported, reason);
  }

  // Its own switch, for people without FocusGuard.
  const popup = await context.newPage();
  await popup.setViewportSize({ width: 300, height: 210 });
  await popup.goto(`chrome-extension://${id}/popup.html`);
  await popup.waitForFunction(() => document.getElementById('state').textContent);
  check('on to start with', await popup.isChecked('#on') && (await enabled()).length === 1);
  if (process.env.POPUP) await popup.screenshot({ path: process.env.POPUP });
  await popup.click('#on'); await page.waitForTimeout(500);
  check('the switch turns it off', (await enabled()).length === 0 && await at(`${g}/search?q=a`) === `${g}/search?q=a`);
  check('and says how to leave the plain list', /click All/.test(await popup.textContent('#about')));
  if (process.env.POPUP) await popup.screenshot({ path: process.env.POPUP.replace('.png', '-off.png') });
  await popup.click('#on'); await page.waitForTimeout(500);
  check('and on again', (await enabled()).length === 1);
  await context.close(); server.close();
  if (failed) process.exitCode = 1;
})();
