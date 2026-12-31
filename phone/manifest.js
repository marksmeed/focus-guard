// Links the manifest and icon. iPhone reads only the first ones a page links, so they can't be changed later and aren't
// in index.html. The page is loaded again once a name and colour have been chosen (addToHome in app.js).
// A Home Screen app on iPhone can't see what Safari saved. When the page was opened by scanning a PC's code, the icon
// therefore opens with that code, so it needn't be scanned twice. It stays after the #, which is never sent to a website.
(() => {
  const iPhone = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  const installed = navigator.standalone === true || matchMedia('(display-mode: standalone)').matches;
  const colours = { teal: 'Teal', blue: 'Blue', purple: 'Purple', pink: 'Pink', red: 'Red', orange: 'Orange', green: 'Green', dark: 'Dark' };
  const iconFile = colour => colour === 'teal' ? 'icons/apple-180.png' : `icons/apple-180-${colour}.png`;
  const code = /^#1\.[\w.-]+$/.test(location.hash) ? location.hash : '';
  let look = null; // the name and colour chosen for this code's icon
  if (iPhone && !installed) try { look = JSON.parse(sessionStorage.look ?? 'null'); } catch { /* ask again */ }
  if (look?.code !== code || !Object.hasOwn(colours, look.colour) || !look.name) look = null;
  window.device = { iPhone, installed, look, colours, iconFile };

  const link = (rel, href) => document.head.append(Object.assign(document.createElement('link'), { rel, href }));
  const app = location.origin + location.pathname;
  const name = look?.name ?? 'FocusCollie';
  link('apple-touch-icon', iconFile(look?.colour ?? 'teal'));
  link('manifest', iPhone && !installed && (code || look) ? 'data:application/manifest+json,' + encodeURIComponent(JSON.stringify({
    name, short_name: name, id: app, scope: app, start_url: app + code, display: 'standalone', background_color: '#FBFCFC', theme_color: '#FBFCFC',
  })) : 'manifest.webmanifest');
  document.title = document.querySelector('meta[name="apple-mobile-web-app-title"]').content = name;
})();
