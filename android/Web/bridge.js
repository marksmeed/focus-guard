// Lets the pages made for the iPhone app (ios/Web) ask the Android app in the same way (Bridge.kt). Runs before them.
(() => {
  const waiting = new Map();
  let last = 0;
  window.nativeStart = JSON.parse(android.start());
  window.webkit = { messageHandlers: { native: { postMessage: asked => new Promise(done => {
    waiting.set(++last, done);
    android.ask(last, JSON.stringify(asked));
  }) } } };
  /** The app calls this with each answer. */
  window.nativeAnswer = (id, answer) => { waiting.get(id)?.(answer); waiting.delete(id); };

  /** The phone's Back button. Closes what is open, or goes back to Home. False when there is nothing to go back to. */
  window.nativeBack = () => {
    const sheet = document.querySelector('dialog[open]');
    if (sheet) { sheet.close(); return true; }
    if (document.getElementById('lock')) return false;
    const back = document.querySelector('#app .link.back') ?? document.querySelector('[data-key="tab-home"]:not(.on)');
    back?.click();
    return !!back;
  };
})();
