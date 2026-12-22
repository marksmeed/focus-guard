// Links the manifest. iPhone reads only the first one a page links, so it can't be changed later and isn't in index.html.
// A Home Screen app on iPhone can't see what Safari saved. When the page was opened by scanning a PC's code, the icon
// therefore opens with that code, so it needn't be scanned twice. It stays after the #, which is never sent to a website.
(() => {
  const iPhone = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  const installed = navigator.standalone === true || matchMedia('(display-mode: standalone)').matches;
  window.device = { iPhone, installed };
  const link = document.createElement('link');
  link.rel = 'manifest';
  link.href = 'manifest.webmanifest';
  if (iPhone && !installed && /^#1\.[\w.-]+$/.test(location.hash)) {
    const app = location.origin + location.pathname;
    link.href = 'data:application/manifest+json,' + encodeURIComponent(JSON.stringify({
      name: 'FocusGuard', short_name: 'FocusGuard', id: app, scope: app, start_url: app + location.hash, display: 'standalone',
      background_color: '#FBFCFC', theme_color: '#FBFCFC',
    }));
  }
  document.head.append(link);
})();
