// Watches the app open, so that a problem shows a message and a button, and never an empty white page. It runs before
// app.js and needs none of the other files. app.js calls opening.done() once there is something on screen.
(() => {
  const SLOW = 10_000;
  const RELOADED_LATELY = 60_000;
  let finished = false;
  let step = 'loading the app';

  const make = (tag, text, props = {}) => Object.assign(document.createElement(tag), { textContent: text }, props);
  const message = (words, reason) => {
    const el = make('main', '', { id: 'stuck' });
    el.setAttribute('role', 'alert');
    el.append(make('h1', 'FocusCollie didn’t open'), make('p', words),
      make('button', 'Try again', { className: 'primary', onclick: () => location.reload() }),
      make('p', 'If this keeps happening, close the app fully and open it again.', { className: 'quiet' }),
      make('p', `What it was doing: ${reason}`, { className: 'quiet' }));
    return el;
  };

  // Only slow: the app may still open, and then it draws over this.
  const timer = setTimeout(() => document.getElementById('app')?.replaceChildren(message('It’s taking longer than it should.', step)), SLOW);

  /** Lets a new version that has been saved take over, now that this page has all its files or has given up. */
  async function useNewest() {
    const worker = await navigator.serviceWorker?.getRegistration();
    const tell = () => worker.waiting?.postMessage('take over');
    if (!worker) return;
    tell();
    const watch = () => worker.installing?.addEventListener('statechange', tell);
    watch();
    worker.addEventListener('updatefound', watch);
  }

  /** Opening again is what puts most problems right, so that is tried once before asking. */
  function failed(why) {
    if (finished) return;
    finished = true;
    clearTimeout(timer);
    console.warn('Opening failed:', step, why);
    useNewest().catch(() => {});
    try {
      if (!(Date.now() - Number(sessionStorage.reloadedAt ?? 0) < RELOADED_LATELY)) {
        sessionStorage.reloadedAt = Date.now();
        location.reload();
        return;
      }
    } catch { /* Nothing can be saved here, so don't risk loading again for ever. */ }
    const show = () => document.body.replaceChildren(message('Something went wrong while it was opening.', `${step} (${why?.message ?? why})`));
    if (document.body) show(); else addEventListener('DOMContentLoaded', show);
  }

  // A script that can't be loaded is only reported on its own element, so this listens on the way down.
  addEventListener('error', e => {
    if (e.target instanceof HTMLScriptElement) failed(`${new URL(e.target.src).pathname.split('/').pop()} didn’t load`);
    else if (e instanceof ErrorEvent && (!e.filename || e.filename.startsWith(location.origin))) // Not a browser extension's.
      failed(e.error ?? e.message);
  }, true);

  window.opening = { step: name => { step = name; }, failed, done: () => { finished = true; clearTimeout(timer); useNewest().catch(e => console.warn(e)); } };
})();
