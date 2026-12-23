// FocusGuard website: menu, hero video, download version, ideas form. No cookies. Visit counting is in analytics.js.
(function () {
  var toggle = document.querySelector('.nav-toggle');
  if (toggle) toggle.addEventListener('click', function () {
    var nav = document.getElementById('nav');
    var open = nav.classList.toggle('open');
    toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
  });

  // A link straight to a question (such as /help.html#administrator) opens it.
  function openLinked() {
    var target = location.hash.length > 1 && document.getElementById(location.hash.slice(1));
    if (target && target.tagName === 'DETAILS') target.open = true;
  }
  openLinked();
  window.addEventListener('hashchange', openLinked);

  // Hero video: only for people without Reduce Motion or Save-Data, and only once the file is there.
  var hero = document.querySelector('.hero[data-video]');
  if (hero) {
    var reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    var saveData = navigator.connection && navigator.connection.saveData;
    if (!reduce && !saveData) {
      var video = hero.querySelector('video');
      var base = hero.getAttribute('data-video');
      var mobile = window.matchMedia('(max-width: 860px)').matches;
      ['webm', 'mp4'].forEach(function (ext) {
        var s = document.createElement('source');
        s.src = base + (mobile ? '-4x5.' : '-16x9.') + ext;
        s.type = 'video/' + ext;
        video.appendChild(s);
      });
      video.addEventListener('playing', function () { hero.classList.add('has-video'); }, { once: true });
      video.load();
      var p = video.play(); if (p && p.catch) p.catch(function () {});
      var pause = hero.querySelector('.pause');
      pause.addEventListener('click', function () {
        if (video.paused) { video.play(); pause.setAttribute('aria-label', 'Pause video'); pause.textContent = '\u275A\u275A'; }
        else { video.pause(); pause.setAttribute('aria-label', 'Play video'); pause.textContent = '\u25B6'; }
      });
    }
  }

  // Download page: version and size from the update feed, so it is always current.
  var meta = document.querySelector('[data-version]');
  if (meta) {
    fetch('/updates/latest.json', { cache: 'no-store' }).then(function (r) { return r.json(); }).then(function (feed) {
      var mb = Math.round((feed.size || 0) / 1048576);
      meta.textContent = 'Version ' + feed.version + (mb ? ' \u00B7 about ' + mb + ' MB' : '') + ' \u00B7 Windows 10 and 11 \u00B7 Free';
    }).catch(function () {});
  }
  var auto = document.querySelector('[data-autostart]');
  if (auto && location.hash === '#start') setTimeout(function () { location.href = auto.getAttribute('href'); }, 600);

  // Ideas form: posts to our own server. No account, no reCAPTCHA.
  var form = document.getElementById('idea-form');
  if (form) form.addEventListener('submit', function (e) {
    e.preventDefault();
    var msg = form.querySelector('.form-msg');
    msg.textContent = 'Sending\u2026';
    fetch(form.action, { method: 'POST', body: new FormData(form) }).then(function (r) { return r.json(); }).then(function (res) {
      msg.textContent = res.ok ? 'Thank you, your idea has been sent.' : (res.error || 'That didn\u2019t send. Please try again.');
      if (res.ok) form.reset();
    }).catch(function () { msg.textContent = 'That didn\u2019t send. Please try again.'; });
  });

  // Ideas list.
  var list = document.getElementById('ideas-list');
  if (list) fetch('/ideas.json', { cache: 'no-store' }).then(function (r) { return r.json(); }).then(function (ideas) {
    var labels = { planned: ['Planned', 'neutral'], progress: ['In progress', 'warn'], done: ['Done', 'ok'] };
    list.textContent = '';
    ideas.forEach(function (i) {
      var li = document.createElement('li');
      var t = document.createElement('span'); t.textContent = i.title;
      var l = labels[i.status] || ['Thinking about it', 'neutral'];
      var p = document.createElement('span'); p.className = 'pill ' + l[1]; p.textContent = l[0];
      li.appendChild(t); li.appendChild(p); list.appendChild(li);
    });
  }).catch(function () {});
})();

// Donate: the amount buttons set the wording of the Stripe button. The amount itself is chosen on Stripe's page.
(function () {
  var go = document.getElementById('donate-go');
  if (!go) return;
  document.querySelectorAll('.amounts button').forEach(function (b) {
    b.addEventListener('click', function () {
      document.querySelectorAll('.amounts button').forEach(function (o) { o.setAttribute('aria-pressed', o === b ? 'true' : 'false'); });
      var a = b.getAttribute('data-amount');
      go.textContent = a ? 'Donate £' + a + ' with Stripe' : 'Donate with Stripe';
      // Stripe's page starts at the chosen amount (in pence); with Other, the donor types their own.
      var base = go.getAttribute('data-base');
      go.setAttribute('href', a ? base + '?__prefilled_amount=' + (parseInt(a, 10) * 100) : base);
    });
  });
})();

// Contact form: posts to our own server, which emails it on. The app's Email support button adds ?v=<version>.
(function () {
  var form = document.getElementById('contact-form');
  if (!form) return;
  var v = new URLSearchParams(location.search).get('v');
  if (v && /^[0-9.]{1,20}$/.test(v)) document.getElementById('app-version').value = v;
  form.addEventListener('submit', function (e) {
    e.preventDefault();
    var msg = form.querySelector('.form-msg');
    msg.textContent = 'Sending\u2026';
    fetch(form.action, { method: 'POST', body: new FormData(form) }).then(function (r) { return r.json(); }).then(function (res) {
      msg.textContent = res.ok ? 'Thank you, your message has been sent. I will reply by email.' : (res.error || 'Sorry, your message didn\u2019t send. Please try again.');
      if (res.ok) form.reset();
    }).catch(function () { msg.textContent = 'Sorry, your message didn\u2019t send. Please try again.'; });
  });
})();
