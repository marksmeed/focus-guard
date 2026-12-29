// Google Analytics for the public website, set up to count pages rather than people: nothing saved on the device, a
// new random number for every page, no advert features. The privacy page describes this, so keep the two matching.
(function () {
  var OFF = 'fg-no-count'; // Only ever saved if the visitor asks not to be counted.
  var id = document.currentScript && document.currentScript.getAttribute('data-id');
  function isOff() { try { return localStorage.getItem(OFF) === '1'; } catch (e) { return false; } }

  // Privacy page: the button that stops or restarts the counting in this browser.
  function setUpButton() {
    var button = document.getElementById('count-toggle');
    if (!button) return;
    var note = document.getElementById('count-note');
    function show() {
      button.textContent = isOff() ? 'Count my visits again' : 'Don\u2019t count my visits';
      note.textContent = isOff() ? 'Your visits aren\u2019t being counted in this browser.' : '';
    }
    button.addEventListener('click', function () {
      var stop = !isOff();
      if (id) window['ga-disable-' + id] = stop;
      try { if (stop) localStorage.setItem(OFF, '1'); else localStorage.removeItem(OFF); } catch (e) {}
      show();
      if (stop && !isOff()) note.textContent = 'Your browser didn\u2019t let me save that, so it only lasts until you leave this page.';
    });
    show();
    button.hidden = false;
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setUpButton); else setUpButton();

  if (!id || isOff() || !/^(www\.)?focus(guard|collie)\.uk$/.test(location.hostname)) return;

  // Google's script won't send anything unless it can write cookies, and its "no storage" setting (client_storage:
  // 'none') still wrote two when tried on 23 December 2026. So on these pages it gets a pretend cookie store, which is
  // forgotten when the page closes. Nothing else on the website uses cookies. If this can't be set up, nothing is counted.
  var jar = {};
  try {
    Object.defineProperty(document, 'cookie', {
      configurable: true,
      get: function () { return Object.keys(jar).map(function (name) { return name + '=' + jar[name]; }).join('; '); },
      set: function (text) {
        text = String(text);
        var pair = text.split(';')[0], at = pair.indexOf('=');
        if (at < 1) return;
        var name = pair.slice(0, at).trim();
        var ends = /;\s*expires=([^;]*)/i.exec(text), age = /;\s*max-age=(-?\d+)/i.exec(text);
        if (age ? +age[1] <= 0 : ends && Date.parse(ends[1]) <= Date.now()) delete jar[name];
        else jar[name] = pair.slice(at + 1);
      }
    });
  } catch (e) { return; }

  window.dataLayer = window.dataLayer || [];
  function gtag() { window.dataLayer.push(arguments); }

  // Google only needs the page and where a campaign link came from, not anything else in the address.
  var kept = new URLSearchParams();
  new URLSearchParams(location.search).forEach(function (value, key) { if (/^utm_/.test(key)) kept.append(key, value); });
  var query = kept.toString();

  gtag('consent', 'default', { ad_storage: 'denied', ad_user_data: 'denied', ad_personalization: 'denied', analytics_storage: 'granted' });
  gtag('js', new Date());
  gtag('config', id, {
    allow_google_signals: false,
    allow_ad_personalization_signals: false,
    page_location: location.origin + location.pathname + (query ? '?' + query : '')
  });

  // Every page looks like a new person to Google, so its "users" are really pages opened. These two are the useful counts.
  var from = '';
  try { from = new URL(document.referrer).hostname; } catch (e) {}
  if (from !== location.hostname) gtag('event', 'visit');
  function downloaded() { gtag('event', 'download', { transport_type: 'beacon' }); }
  document.addEventListener('click', function (e) {
    if (e.target.closest && e.target.closest('a[href^="/download/"]')) downloaded();
  });
  // site.js starts the download by itself on this link, without a click.
  if (location.hash === '#start' && document.querySelector('[data-autostart]')) downloaded();

  var s = document.createElement('script');
  s.async = true;
  s.src = 'https://www.googletagmanager.com/gtag/js?id=' + encodeURIComponent(id);
  document.head.appendChild(s);
})();
