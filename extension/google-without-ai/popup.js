const box = document.getElementById('on');
const state = document.getElementById('state');

async function show() {
  const [{ WebResultsOnly }, { on }] = await Promise.all([chrome.storage.managed.get('WebResultsOnly'), chrome.storage.local.get('on')]);
  const byFocusGuard = WebResultsOnly !== undefined;
  box.checked = WebResultsOnly ?? on ?? true;
  box.disabled = byFocusGuard;
  state.textContent = `${box.checked ? 'On' : 'Off'}${byFocusGuard ? ', set by FocusGuard on this PC' : ''}`;
}

box.addEventListener('change', () => chrome.storage.local.set({ on: box.checked }));
chrome.storage.onChanged.addListener(show);
show();
