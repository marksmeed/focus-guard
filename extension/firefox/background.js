// Asks FocusGuard on this PC about every page before Firefox opens it, and tells it which pages are open, so that one whose
// time ends is closed. Nothing is sent anywhere else, and nothing is kept here.
const host = 'uk.focusguard.websites';
const blockedPage = browser.runtime.getURL('blocked.html');
const answerWithin = 5000, lookEvery = 1500, reconnectAfter = 4000;

let port = null, asked = 0;
const waiting = new Map();

// Set by FocusGuard in Firefox's policies. Without it FocusGuard isn't on this PC, or has been removed.
const wanted = browser.storage.managed.get('FocusGuard').then(s => s.FocusGuard === 1, () => false).then(on => {
  on ? connect() : leaveIfAlone();
  return on;
});

/** Firefox keeps an extension after the setting that installed it has gone, so with no FocusGuard on this PC it removes itself. */
function leaveIfAlone() {
  const link = browser.runtime.connectNative(host);
  link.onDisconnect.addListener(({ error }) => { if (/no such native application/i.test(error?.message ?? '')) browser.management.uninstallSelf(); });
  link.disconnect();
}

function connect() {
  port = browser.runtime.connectNative(host);
  port.onMessage.addListener(answer => {
    waiting.get(answer.id)?.(answer);
    waiting.delete(answer.id);
  });
  port.onDisconnect.addListener(() => {
    port = null;
    for (const done of waiting.values()) done(null);
    waiting.clear();
    setTimeout(connect, reconnectAfter);
  });
}

/** FocusGuard's answer, or null when it doesn't give one. */
function ask(question) {
  if (!port) return Promise.resolve(null);
  return new Promise(done => {
    const id = ++asked;
    waiting.set(id, done);
    setTimeout(() => { if (waiting.delete(id)) done(null); }, answerWithin);
    port.postMessage({ id, ...question });
  });
}

/** The address a tab is for: on our own page, the one that was blocked. */
const addressOf = url => url.startsWith(blockedPage) ? decodeURIComponent(url.split('#')[1] ?? '') : url;

const noAnswer = '?no-answer';
const blocked = (url, why = '') => `${blockedPage}${why}#${encodeURIComponent(url)}`;

async function beforeOpening({ url, type }) {
  if (!await wanted) return {};
  const answer = await ask({ check: url });
  // No answer counts as blocked, or stopping FocusGuard would open everything.
  if (!answer?.allow) return type === 'main_frame' ? { redirectUrl: blocked(url, answer ? '' : noAnswer) } : { cancel: true };
  return answer.to ? { redirectUrl: answer.to } : {};
}

browser.webRequest.onBeforeRequest.addListener(beforeOpening, { urls: ['<all_urls>'], types: ['main_frame', 'sub_frame', 'object'] }, ['blocking']);

// YouTube's own way to have its restricted mode kept on.
let safeSearch = false;
browser.webRequest.onBeforeSendHeaders.addListener(({ requestHeaders }) =>
  safeSearch ? { requestHeaders: [...requestHeaders.filter(h => h.name.toLowerCase() !== 'youtube-restrict'), { name: 'YouTube-Restrict', value: 'Moderate' }] } : {},
  { urls: ['*://*.youtube.com/*', '*://*.youtube-nocookie.com/*', '*://youtubei.googleapis.com/*', '*://youtube.googleapis.com/*'] }, ['blocking', 'requestHeaders']);

async function look() {
  const [tabs, windows, newTab] = await Promise.all([browser.tabs.query({}), browser.windows.getAll(), browser.browserSettings.newTabPageOverride.get({}).catch(() => ({}))]);
  const minimised = new Set(windows.filter(w => w.state === 'minimized').map(w => w.id));
  const pages = tabs.map(tab => ({ tab, url: addressOf(tab.url ?? '') }))
    // Many people have a new tab page that comes from an extension. That's not a page someone went to.
    .filter(({ tab, url }) => /^(https?|file|data|blob|view-source|moz-extension):/i.test(url) && tab.url !== newTab.value);
  const answer = await ask({ tabs: pages.map(({ tab, url }) => ({ url, showing: (tab.active && !minimised.has(tab.windowId)) || (tab.audible === true && !tab.mutedInfo?.muted) })) });
  if (!answer) return;
  safeSearch = answer.safeSearch === true;
  const [close, open] = [new Set(answer.close), new Set(answer.open)];
  for (const { tab, url } of pages) {
    const isBlocked = tab.url.startsWith(blockedPage);
    if ((!isBlocked || tab.url.startsWith(blockedPage + noAnswer)) && close.has(url)) await shut(tab, url);
    else if (isBlocked && open.has(url)) await browser.tabs.update(tab.id, { url, loadReplace: true });
  }
}

/** Puts our page in place of one that isn't allowed any more. A tab that won't take it is closed. */
async function shut(tab, url) {
  try {
    await browser.tabs.update(tab.id, { url: blocked(url), loadReplace: true });
  } catch {
    await browser.tabs.remove(tab.id);
  }
}

async function start() {
  if (!await wanted) return;
  for (;;) {
    try { await look(); } catch (e) { console.error(e); } // A tab can close at any moment.
    await new Promise(done => setTimeout(done, lookEvery));
  }
}
start();
