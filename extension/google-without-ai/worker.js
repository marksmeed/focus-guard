// Google's results are only changed while FocusGuard says so, for example in homework mode. The setting comes from the
// browser's own policies, so nothing on a page can change it. No address or search is read, kept or sent anywhere.
async function follow() {
  const { WebResultsOnly } = await chrome.storage.managed.get('WebResultsOnly');
  const list = ['web-results'];
  await chrome.declarativeNetRequest.updateEnabledRulesets(WebResultsOnly === true ? { enableRulesetIds: list } : { disableRulesetIds: list });
}

chrome.storage.onChanged.addListener((_, area) => { if (area === 'managed') follow(); });
chrome.runtime.onInstalled.addListener(follow);
chrome.runtime.onStartup.addListener(follow);
