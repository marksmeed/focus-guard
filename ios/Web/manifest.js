// Takes the place of phone/manifest.js in the iPhone app. app.js asks the browser for alerts in the usual way, and a page
// inside an app has none, so this answers with Apple's own alerts instead (Alerts.swift). window.nativeStart is set by the app.
(() => {
  const ask = async (op, args = {}) => {
    const { ok, error } = await webkit.messageHandlers.native.postMessage({ op, ...args });
    if (error) throw new Error(error);
    return ok;
  };
  window.device = {
    iPhone: true, installed: true, look: null, colours: {}, iconFile: () => 'icons/apple-180.png',
    app: {
      faceNote: 'Only a face or fingerprint set up on this iPhone opens it, not the passcode. If your child’s is set up on it too, use the PIN instead.',
      scan: () => ask('scan'),
      madeUp: async () => (await import('./made-up.js')).startMadeUp(),
      slides: async tools => (await import('./slides.js')).showSlides(tools),
    },
  };

  window.Notification = {
    get permission() { return window.nativeStart.alerts; },
    requestPermission: async () => window.nativeStart.alerts = await ask('askAlerts'),
  };
  window.PushManager = class {};
  const KEY = new Uint8Array([65, 80, 78]); // What alertKey in link.js gives.
  const subscription = ({ endpoint, p256dh, auth }) => ({
    endpoint, options: { applicationServerKey: KEY.buffer }, unsubscribe: () => ask('stopAlerts'),
    getKey: name => Uint8Array.from(atob({ p256dh, auth }[name].replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0)).buffer,
  });
  const pushManager = {
    getSubscription: async () => { const s = await ask('alertAddress', { make: false }); return s && subscription(s); },
    subscribe: async () => subscription(await ask('alertAddress', { make: true })),
  };
  const listeners = [];
  Object.defineProperty(navigator, 'serviceWorker', { value: {
    ready: Promise.resolve({ pushManager }), register: async () => {}, getRegistration: async () => undefined,
    addEventListener: (kind, act) => { if (kind === 'message') listeners.push(act); },
  } });
  navigator.setAppBadge = count => ask('badge', { count: count ?? 1 });
  navigator.clearAppBadge = () => ask('badge', { count: 0 });

  /** The app calls this when an alert is tapped ("#requests/<pc>"), or the camera app opened a PC's code ("#1.…"). */
  window.nativeGo = go => {
    if (!listeners.length) history.replaceState(null, '', go); // Still opening: app.js looks at the address when it's ready.
    else if (go.startsWith('#1.')) location.hash = go;
    else for (const act of listeners) act({ data: { go } });
  };
  ask('started');
})();
