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

const readerView = /^about:reader\?/i;

/** The address a tab is for: on our own page the one that was blocked, and in reader view the one being read. */
function addressOf(url) {
  if (readerView.test(url)) return new URLSearchParams(url.replace(readerView, '')).get('url') ?? '';
  if (!url.startsWith(blockedPage)) return url;
  try { return decodeURIComponent(url.split('#')[1] ?? ''); } catch { return ''; }
}

/** A page can be written in its own address, which is then as long as the page. FocusGuard only needs to know that it is one. */
const toAsk = url => /^(view-source:)?data:/i.test(url) ? url.slice(0, 100) : url;

const noAnswer = '?no-answer';
const longest = 100_000;
/** Our page, for an address. Firefox doesn't open one of more than a million characters, so of a long one only the start is kept. */
const blocked = (url, why = '') => `${blockedPage}${why}#${encodeURIComponent(url.length > longest ? url.split(/[?#]/)[0].slice(0, 2000) : url)}`;

async function beforeOpening({ url, type }) {
  if (!await wanted) return {};
  const answer = await ask({ check: toAsk(url) });
  if (answer?.safeSearch !== undefined) safeSearch = answer.safeSearch;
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
  const inFront = windows.find(w => w.focused)?.id;
  const pages = tabs.map(tab => ({ tab, url: addressOf(tab.url ?? '') }))
    // Many people have a new tab page that comes from an extension. That's not a page someone went to.
    .filter(({ tab, url }) => /^(https?|file|data|blob|view-source|moz-extension):/i.test(url) && tab.url !== newTab.value);
  const answer = await ask({ tabs: pages.map(({ tab, url }) => ({ url: toAsk(url), showing: (tab.active && !minimised.has(tab.windowId)) || (tab.audible === true && !tab.mutedInfo?.muted), front: tab.active && tab.windowId === inFront })) });
  if (!answer) return;
  safeSearch = answer.safeSearch === true;
  // The answer names the pages by their place in the list.
  const [close, open] = [new Set(answer.close), new Set(answer.open)];
  for (const [place, { tab, url }] of pages.entries()) {
    const isBlocked = tab.url.startsWith(blockedPage);
    if ((!isBlocked || tab.url.startsWith(blockedPage + noAnswer)) && close.has(place)) await shut(tab, url);
    else if (isBlocked && open.has(place)) await browser.tabs.update(tab.id, { url, loadReplace: true });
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

// Reader view goes by the page being read.
browser.tabs.onUpdated.addListener(async (id, { url }, tab) => {
  if (!url || !readerView.test(url) || !await wanted) return;
  const page = addressOf(url), answer = await ask({ check: toAsk(page) });
  if (!answer?.allow) await shut(tab, page).catch(() => {}); // It can be closed already.
}, { properties: ['url'] });

async function start() {
  if (!await wanted) return;
  for (;;) {
    try { await look(); } catch (e) { console.error(e); } // A tab can close at any moment.
    await new Promise(done => setTimeout(done, lookEvery));
  }
}
start();
