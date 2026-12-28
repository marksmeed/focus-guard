// FocusCollie's setting comes from the browser's own policies, so nothing on a page can change it. Without FocusCollie, it's the
// switch in the pop-up, which starts on. No address or search is read, kept or sent anywhere.
async function follow() {
  const [{ WebResultsOnly }, { on }] = await Promise.all([chrome.storage.managed.get('WebResultsOnly'), chrome.storage.local.get('on')]);
  const wanted = WebResultsOnly ?? on ?? true;
  const list = ['web-results'];
  await chrome.declarativeNetRequest.updateEnabledRulesets(wanted ? { enableRulesetIds: list } : { disableRulesetIds: list });
}

chrome.storage.onChanged.addListener(follow);
chrome.runtime.onInstalled.addListener(follow);
chrome.runtime.onStartup.addListener(follow);
