// Checks extension/google-without-ai in Chromium. Without an address, every site is a stand-in on this machine. With "real", it
// asks Google itself and prints a picture of each page, to see by eye that there is no AI answer.
//   node tests/extension/check.js [real]
const { chromium } = require('playwright');
const http = require('http'), fs = require('fs'), os = require('os'), path = require('path');
const ext = path.resolve(__dirname, '../../extension/google-without-ai');
const real = process.argv[2] === 'real';
let failed = 0;
const check = (name, ok, more = '') => { console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${ok ? '' : `: ${more}`}`); if (!ok) failed++; };

(async () => {
  const server = http.createServer((_, r) => { r.setHeader('content-type', 'text/html'); r.end('<title>ok</title>'); }).listen(0);
  const port = server.address().port;
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'ext'));
  const context = await chromium.launchPersistentContext(profile, {
    channel: 'chromium', viewport: { width: 1280, height: 800 }, locale: 'en-GB',
    args: ['--no-sandbox', `--disable-extensions-except=${ext}`, `--load-extension=${ext}`,
      ...(real ? [] : [`--host-resolver-rules=MAP * 127.0.0.1:${port}`, '--no-proxy-server', '--disable-features=HttpsUpgrades,HttpsFirstBalancedModeAutoEnable'])],
  });
  const worker = context.serviceWorkers()[0] || await context.waitForEvent('serviceworker');
  const id = worker.url().split('/')[2];
  const page = await context.newPage();
  const at = async address => { await page.goto(address).catch(e => console.log(e.message.split('\n')[0])); return page.url(); };
  const shot = async name => console.log(`SHOT ${name} ${(await page.screenshot({ type: 'jpeg', quality: 70 })).toString('base64')}`);
  const enabled = () => worker.evaluate(() => chrome.declarativeNetRequest.getEnabledRulesets());

  if (real) {
    const ask = 'why+is+the+sky+blue';
    for (const kind of ['', '&udm=50', '&udm=1', '&udm=2', '&udm=7', '&udm=12', '&udm=18', '&udm=28', '&udm=36', '&udm=39']) {
      console.log(kind || 'plain', '->', await at(`https://www.google.com/search?q=${ask}${kind}`));
      await page.waitForTimeout(4000);
      await shot(`google${kind.replace(/\W/g, '-')}`);
    }
  } else {
    const g = 'http://www.google.com';
    for (const [name, from, to] of [
      ['a search shows the web results', `${g}/search?q=why+sky&hl=en`, `${g}/search?q=why+sky&hl=en&udm=14`],
      ['words that look like a setting are left alone', `${g}/search?q=udm%3D2`, `${g}/search?q=udm%3D2&udm=14`],
      ['another country', 'http://www.google.co.uk/search?q=a', 'http://www.google.co.uk/search?q=a&udm=14'],
      ['AI Mode', `${g}/search?udm=50&q=a`, `${g}/search?udm=14&q=a`],
      ['AI Mode from the home page', `${g}/?q=a&udm=50`, `${g}/?q=a&udm=14`],
      ['an unknown kind of result', `${g}/search?q=a&udm=33`, `${g}/search?q=a&udm=14`],
      ['a search by picture', `${g}/search?vsrid=x&udm=26`, `${g}/search?vsrid=x&udm=44`],
      ...['udm=2', 'udm=7', 'udm=12', 'udm=14&start=10', 'tbm=isch', 'tbm=nws'].map(k => [`${k} stays`, `${g}/search?q=a&${k}`, `${g}/search?q=a&${k}`]),
      ['the home page', `${g}/`, `${g}/`],
      ['Maps', `${g}/maps?q=a`, `${g}/maps?q=a`],
      ['another site', 'http://www.example.test/search?q=a', 'http://www.example.test/search?q=a'],
    ]) { const got = await at(from); check(name, got === to, got); }

    // Its own switch, for people without FocusGuard.
    const popup = await context.newPage();
    await popup.setViewportSize({ width: 300, height: 210 });
    await popup.goto(`chrome-extension://${id}/popup.html`);
    await popup.waitForFunction(() => document.getElementById('state').textContent);
    check('on to start with', await popup.isChecked('#on') && (await enabled()).length === 1);
    if (process.env.POPUP) await popup.screenshot({ path: process.env.POPUP });
    await popup.click('#on'); await page.waitForTimeout(500);
    check('the switch turns it off', (await enabled()).length === 0 && await at(`${g}/search?q=a`) === `${g}/search?q=a`);
    await popup.click('#on'); await page.waitForTimeout(500);
    check('and on again', (await enabled()).length === 1);
  }
  await context.close(); server.close();
  if (failed) process.exitCode = 1;
})();
