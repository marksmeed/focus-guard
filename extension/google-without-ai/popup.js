const box = document.getElementById('on');
const state = document.getElementById('state');
const about = document.getElementById('about');
const whenOn = about.textContent;
// Google's own search box keeps a page that's already open on the plain list.
const whenOff = 'New searches from the address bar can show AI answers again. On a page of results that is already open, click All.';

async function show() {
  const [{ WebResultsOnly }, { on }] = await Promise.all([chrome.storage.managed.get('WebResultsOnly'), chrome.storage.local.get('on')]);
  const byFocusGuard = WebResultsOnly !== undefined;
  box.checked = WebResultsOnly ?? on ?? true;
  box.disabled = byFocusGuard;
  about.textContent = box.checked ? whenOn : whenOff;
  state.textContent = `${box.checked ? 'On' : 'Off'}${byFocusGuard ? ', set by FocusGuard on this PC' : ''}`;
}

box.addEventListener('change', () => chrome.storage.local.set({ on: box.checked }));
chrome.storage.onChanged.addListener(show);
show();
