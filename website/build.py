#!/usr/bin/env python3
"""Builds the static focusguard.uk site into dist/. Run: python3 build.py"""
import pathlib, shutil

ROOT = pathlib.Path(__file__).parent
DIST = ROOT / "dist"
# Mark will create this in his Stripe account; until then it is a placeholder.
STRIPE_LINK = "https://buy.stripe.com/REPLACE_WITH_PAYMENT_LINK"

SHIELD = '<svg viewBox="0 0 32 32" aria-hidden="true"><path d="M16 2 4 6.5v8.3c0 7.4 5.1 13.6 12 15.2 6.9-1.6 12-7.8 12-15.2V6.5z" fill="#0F766E"/><path d="m10.5 16.2 3.8 3.8 7.4-7.6" fill="none" stroke="#fff" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round"/></svg>'
WIN_COL = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="#F25022" d="M2 2h9.5v9.5H2z"/><path fill="#7FBA00" d="M12.5 2H22v9.5h-9.5z"/><path fill="#00A4EF" d="M2 12.5h9.5V22H2z"/><path fill="#FFB900" d="M12.5 12.5H22V22h-9.5z"/></svg>'
PLAY = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M6 4l14 8-14 8z"/></svg>'
WIN = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M3 4.5 10.5 3.4v8.1H3zm8.5-1.2L21 2v9.5h-9.5zM3 12.5h7.5v8.1L3 19.5zm8.5 0H21V22l-9.5-1.3z"/></svg>'
def icon(path): return f'<span class="icon"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">{path}</svg></span>'
I_HOME = icon('<path d="M3 11 12 4l9 7v9H3z"/><rect x="9" y="12" width="6" height="5" rx="1"/><path d="M10 12v-1.5a2 2 0 0 1 4 0V12"/>')
I_HEART = icon('<path d="M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z"/>')
I_DEVICES = icon('<rect x="2" y="5" width="11" height="8" rx="1"/><path d="M1 16h13"/><rect x="15" y="7" width="7" height="13" rx="1.5"/>')
I_PC = icon('<rect x="3" y="4" width="18" height="12" rx="1.5"/><path d="M8 20h8M12 16v4"/>')
I_PHONE = icon('<rect x="7" y="2.5" width="10" height="19" rx="2"/><path d="M11 18.5h2"/>')
I_LOCK = icon('<rect x="5" y="10" width="14" height="10" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/>')
I_CLOUD = icon('<path d="M7 18a4 4 0 0 1-.6-8A5.5 5.5 0 0 1 17 8.5a4.5 4.5 0 0 1 .5 9z"/><path d="M10 14l2-2 2 2M12 12v5"/>')
I_ID = icon('<rect x="3" y="6" width="18" height="13" rx="2"/><circle cx="8.5" cy="12" r="2"/><path d="M6 16.5c.6-1.2 1.5-1.8 2.5-1.8s1.9.6 2.5 1.8M14 11h4M14 14h3"/>')
I_EYE = icon('<path d="M2 12s3.6-6 10-6 10 6 10 6-3.6 6-10 6S2 12 2 12z"/><circle cx="12" cy="12" r="3"/><path d="M4 20 20 4"/>')
I_CLOCK = icon('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>')
I_DISK = icon('<path d="M3 13 6 6h12l3 7v5H3z"/><path d="M3 13h18M17 16h.01"/>')
NO_COOKIE = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" aria-hidden="true"><circle cx="12" cy="12" r="9"/><circle cx="9" cy="9" r="1"/><circle cx="14" cy="14" r="1"/><circle cx="15" cy="8.5" r=".8"/><path d="M5 19 19 5"/></svg>'
TICK = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>'
HEART_O = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z"/></svg>'
ARROW_D = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M12 5v14M6 13l6 6 6-6"/></svg>'
LOCK_S = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><rect x="5" y="10" width="14" height="10" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/></svg>'
SHIELD_O = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M12 3 5 6v5c0 4.5 3 8.3 7 9.5 4-1.2 7-5 7-9.5V6z"/></svg>'
I_KEY = icon('<circle cx="8" cy="15" r="4"/><path d="m11 12 8-8M16 7l2 2M14 9l2 2"/>')
I_CAL = icon('<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>')
I_MAIL = icon('<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/>')
I_GLOBE = icon('<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18"/>')
I_BIN = icon('<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/>')
I_PERSON = icon('<circle cx="12" cy="8" r="4"/><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"/>')
I_INFO = icon('<circle cx="12" cy="12" r="9"/><path d="M12 8h.01M11 12h1v5h1"/>')
I_HAND = icon('<path d="M8 13V5.5a1.5 1.5 0 0 1 3 0V11M11 10V4.5a1.5 1.5 0 0 1 3 0V11M14 10.5V6a1.5 1.5 0 0 1 3 0v8c0 4-2.5 7-6.5 7S5 18.5 4 15l-1-3a1.5 1.5 0 0 1 2.7-1.2L8 14"/>')

def ill(path): return f'<svg class="ill" viewBox="0 0 96 80" fill="none" stroke="#0F766E" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">{path}</svg>'
ILL_HOME = ill('<path d="M14 40 48 10l34 30"/><path d="M22 34v38h52V34"/><rect x="36" y="44" width="24" height="18" rx="3" fill="#CCEDE9"/><path d="M41 44v-5a7 7 0 0 1 14 0v5"/>')
ILL_HEART = ill('<path d="M48 70S16 52 16 30a15 15 0 0 1 32-6 15 15 0 0 1 32 6c0 22-32 40-32 40z" fill="#CCEDE9"/>')
ILL_DEV = ill('<rect x="4" y="6" width="34" height="26" rx="2" fill="#CCEDE9"/><path d="M0 37h42"/><rect x="58" y="6" width="34" height="26" rx="2" fill="#CCEDE9"/><path d="M54 37h42"/><rect x="30" y="38" width="16" height="36" rx="4" fill="#fff"/><rect x="50" y="38" width="16" height="36" rx="4" fill="#fff"/>')
NAV = [("how-it-works.html", "How it works"), ("parent-app.html", "Parent app"), ("ideas.html", "Ideas"), ("privacy.html", "Privacy"), ("help.html", "Help")]

DLICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M12 4v11M7 10l5 5 5-5M5 20h14"/></svg>'

def page(file, title, desc, body):
    nav = "".join(f'<a href="/{f}"{" aria-current=page" if f == file else ""}>{t}</a>' for f, t in NAV)
    return f'''<!DOCTYPE html>
<html lang="en-GB">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title}</title>
<meta name="description" content="{desc}">
<meta name="theme-color" content="#0F766E">
<link rel="icon" href="/assets/favicon.svg" type="image/svg+xml">
<link rel="stylesheet" href="/assets/style.css">
<script src="/assets/site.js" defer></script>
</head>
<body>
<a class="skip" href="#main">Skip to content</a>
<header class="site-header"><div class="wrap">
<a class="brand" href="/">{SHIELD}FocusGuard</a>
<button class="nav-toggle" aria-controls="nav" aria-expanded="false" aria-label="Menu"><svg viewBox="0 0 24 24" fill="none" stroke="#0F766E" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M4 12h16M4 17h16"/></svg></button>
<nav class="nav" id="nav" aria-label="Main">{nav}<a class="btn btn-primary" href="/download.html">{DLICON}Download free</a></nav>
</div></header>
<main id="main">
{body}
</main>
<footer class="site-footer"><div class="wrap">
<div class="top"><a class="brand" href="/">{SHIELD}FocusGuard</a>
<nav aria-label="Footer"><a href="/how-it-works.html">How it works</a><a href="/parent-app.html">Parent app</a><a href="/privacy.html">Privacy</a><a href="/help.html">Help</a><a href="/ideas.html">Ideas</a><a href="/donate.html">Support FocusGuard</a></nav></div>
<div class="bottom"><span>Made by a parent in the UK. Free forever.</span><a href="mailto:hello@focusguard.uk">hello@focusguard.uk</a></div>
</div></footer>
</body>
</html>
'''

DL_BTN = f'<a class="btn btn-white" href="/download.html#start">{WIN_COL}Download for Windows</a>'

HOME = f'''
<section class="hero" data-video="/media/hero">
  <div class="hero-media" aria-hidden="true"><img class="hero-still" src="/assets/img/hero-bg.jpg" alt=""><video muted loop playsinline preload="none"></video></div>
  <div class="wrap">
    <div>
      <p class="made-pill">{HEART_O}Made by a parent in the UK</p>
      <h1>Homework first.<br><span class="soft">Games later.</span></h1>
      <p class="lead">A free Windows app that limits games during homework time. Your family’s data stays at home.</p>
      <div class="ctas">{DL_BTN}<a class="text-link" href="#how">How it works {ARROW_D}</a></div>
      <ul class="ticks"><li>{TICK}Windows 10 &amp; 11</li><li>{TICK}Free forever</li><li>{TICK}No adverts</li></ul>
    </div>
    <p class="sr-only">Picture: the FocusGuard Parent panel on a laptop, showing homework time with two games blocked and Notes allowed. Privacy first.</p>
  </div>
  <button class="pause" aria-label="Pause video">&#10074;&#10074;</button>
</section>
<section class="promise"><div class="wrap">
  <div>{I_HOME}<p><strong>Your data stays home</strong><span>Rules and activity stay on your PC.</span></p></div>
  <div>{I_HEART}<p><strong>Free, no adverts</strong><span>No subscriptions. No selling data.</span></p></div>
  <div>{I_DEVICES}<p><strong>Whole family</strong><span>Multiple PCs, iPhone and Android.</span></p></div>
</div></section>
<section id="how"><div class="wrap">
  <h2 class="center">How it works in 3 steps</h2>
  <ol class="how">
    <li><div class="pic"><img src="/assets/img/how1.jpg" width="250" height="186" alt="FocusGuard listing the apps on the PC."></div><h3>Install FocusGuard</h3><p>It lists the apps on your PC without blocking anything.</p></li>
    <li><div class="pic"><img src="/assets/img/how2.jpg" width="256" height="186" alt="Choosing a rule for an app: Always allowed, Set times or Needs approval."></div><h3>Set your rules</h3><p>Choose which apps are allowed and when.</p></li>
    <li><div class="pic"><img src="/assets/img/how3.jpg" width="242" height="186" alt="The parent app: Sam asked for 30 minutes, with Decline and Approve."></div><h3>Approve extra time</h3><p>Use your phone or enter your PIN on the PC.</p></li>
  </ol>
</div></section>
<section class="tint"><div class="wrap faq2">
  <div><h2>Questions parents ask</h2><a class="arrow-link" href="/help.html">Visit the help centre →</a></div>
  <div class="faq">
    <details open><summary>Does it cost anything?</summary><p>No. FocusGuard is free forever, with no adverts or subscriptions. If you’d like to help with the hosting costs, you can <a href="/donate.html">support it</a>, but you never have to.</p></details>
    <details><summary>Can my child just close it?</summary><p>FocusGuard runs as two Windows services that watch each other, and changes need your PIN. It’s built to keep working even on an administrator account.</p></details>
    <details><summary>Does it block websites too?</summary><p>Yes, from version 0.6.0, in Chrome, Edge and Brave. Other browsers, such as Firefox, are blocked while website rules are on, unless you allow them.</p></details>
    <details><summary>Do I need the phone app?</summary><p>No. Everything works at the PC with your PIN. The phone app just means you can say yes from the sofa.</p></details>
    <details><summary>Where is my family’s data stored?</summary><p>On your PC. Rules, the apps list and activity never leave it. Messages between your phone and PC pass through our server encrypted, so we can’t read them. <a href="/privacy.html">Read the privacy page</a>.</p></details>
  </div>
</div></section>
<section class="cta-band"><div class="wrap">
  <div><h2>Ready for calmer homework time?</h2><p>Free forever. Private by design.</p></div>
  <div class="center">{DL_BTN}<p class="small">Windows 10 &amp; 11</p></div>
</div></section>
'''

HOW = f'''
<div class="page-head"><div class="wrap"><h1>How FocusGuard works</h1><p>Three groups, a polite pop-up, and you in charge.</p></div></div>
<section><div class="wrap">
  <h2>Every app goes in one of three groups</h2>
  <div class="cards">
    <div class="card"><span class="pill ok">Always allowed</span><h3 style="margin-top:12px">Always fine</h3><p class="muted">Homework tools, school sites, music. These never close.</p></div>
    <div class="card"><span class="pill warn">At set times</span><h3 style="margin-top:12px">Set times</h3><p class="muted">Games and video, for example after 6pm or at weekends.</p></div>
    <div class="card"><span class="pill stop">Needs your OK</span><h3 style="margin-top:12px">Needs your OK</h3><p class="muted">Blocked unless you allow it, for as long as you choose.</p></div>
  </div>
  <p class="muted" style="margin-top:16px">Apps and sites that aren’t on any list are blocked by default. You can switch that to “allowed, except the ones I block”.</p>
</div></section>
<section class="tint"><div class="wrap cards two">
  <div>
    <h2>Setup mode first</h2>
    <p>When you install FocusGuard nothing is blocked. It quietly lists the apps your child actually uses. After a day or two, open the Parent panel, sort the list into the three groups, and turn blocking on.</p>
  </div>
  <div>
    <h2>Kind to your child</h2>
    <p>Before an app closes, a pop-up counts down and lets your child ask for more time. You get the request on your phone, or you can approve it at the PC with your PIN. If you say no, the app closes as planned.</p>
  </div>
</div></section>
<section><div class="wrap">
  <h2>Approving from your phone (optional)</h2>
  <p class="prose">Add the FocusGuard parent app to your phone’s home screen and pair it with the PC by scanning a QR code. Requests and approvals travel as encrypted messages that our server passes on but can’t read. Everything also works at the PC with your PIN, so the phone is just a convenience. <a href="/parent-app.html">Set up the parent app</a>.</p>
  <p style="margin-top:28px"><a class="btn btn-primary" href="/download.html#start">{WIN}Download free</a></p>
</div></section>
'''

DOWNLOAD = f'''
<section class="dl-hero"><div class="wrap">
  <div class="dl-grid">
    <div>
      <h1>Download FocusGuard</h1>
      <p class="lead">Free homework-time app for Windows families.</p>
      <a class="btn btn-primary btn-big" href="/download/FocusGuard-Setup.exe" data-autostart>{WIN}Download for Windows</a>
      <p class="meta" data-version>Windows 10 and 11 · Free</p>
      <p class="signed">{SHIELD_O}Not yet digitally signed · <a href="#smartscreen">SmartScreen tip</a></p>
    </div>
    <img src="/assets/img/dl-laptop.jpg" width="340" height="140" alt="" class="dl-pic">
  </div>
  <ul class="reqs"><li>{I_PC}Windows 10 or 11</li><li>{I_KEY}Administrator access</li><li>{I_PHONE}Parent phone optional</li></ul>
</div></section>
<section><div class="wrap">
  <h2>Set up in 4 steps</h2>
  <ol class="steps4">
    <li><div><h3>Open the installer</h3><p>Run FocusGuard Setup from your Downloads.</p></div><img src="/assets/img/inst1.jpg" width="110" height="105" alt=""></li>
    <li><div><h3>Choose your child</h3><p>Select their Windows account.</p></div><img src="/assets/img/inst2.jpg" width="113" height="90" alt=""></li>
    <li><div><h3>Set a parent PIN</h3><p>Choose 4 digits to protect your settings.</p></div><img src="/assets/img/inst3.jpg" width="125" height="100" alt=""></li>
    <li><div><h3>You’re all set!</h3><p>FocusGuard starts in setup mode.</p></div><img src="/assets/img/inst4.jpg" width="113" height="100" alt=""></li>
  </ol>
  <div class="info-box" id="smartscreen">{I_INFO}<div><strong>Seeing a Windows SmartScreen message?</strong><p>The installer isn’t signed yet. If you downloaded it from focusguard.uk and trust the file, select <strong>More info</strong>, then <strong>Run anyway</strong>.</p></div></div>
  <h2 style="margin-top:40px">After installation</h2>
  <ul class="after">
    <li>{I_CAL}<p><strong>In a day or two, sort your apps and turn on blocking.</strong><span>FocusGuard updates itself.</span></p></li>
    <li>{I_PHONE}<p><strong>Want to use your phone?</strong><span>The parent app works on iPhone and Android. You can also do everything on the PC. <a href="/parent-app.html">Explore the parent app →</a></span></p></li>
  </ul>
</div></section>
'''

PARENT = '''
<div class="page-head"><div class="wrap"><h1>The parent app</h1><p>Say yes or no from your phone. No app store needed.</p></div></div>
<section><div class="wrap cards two">
  <div class="card"><h2 style="font-size:1.5rem">iPhone</h2><ol><li>Open <strong>focusguard.uk/app</strong> in Safari.</li><li>Tap the Share button, then <strong>Add to Home Screen</strong>.</li><li>Open FocusGuard from your home screen and allow notifications.</li></ol></div>
  <div class="card"><h2 style="font-size:1.5rem">Android</h2><ol><li>Open <strong>focusguard.uk/app</strong> in Chrome.</li><li>Tap the menu, then <strong>Add to Home screen</strong> or <strong>Install app</strong>.</li><li>Open FocusGuard and allow notifications.</li></ol></div>
</div></section>
<section class="tint"><div class="wrap prose">
  <h2>Pair it with your PC</h2>
  <ol><li>On the PC, open the FocusGuard Parent panel and enter your PIN.</li><li>Choose <strong>Pair a phone</strong>. A QR code appears.</li><li>In the parent app, tap <strong>Add a PC</strong> and scan the code.</li></ol>
  <p>A second parent can join by scanning a QR code shown in the first parent’s app. Your phone and PC swap keys when you pair, so the messages between them are encrypted and our server can’t read them.</p>
  <p class="muted">The parent app is coming soon. Until then, everything works at the PC with your PIN.</p>
</div></section>
'''

IDEAS = '''
<div class="page-head"><div class="wrap"><h1>Ideas</h1><p>Tell us what would make FocusGuard better.</p></div></div>
<section><div class="wrap cards two">
  <div>
    <h2>Share an idea</h2>
    <form id="idea-form" action="/api/idea.php" method="post">
      <div class="field"><label for="idea">Your idea</label><input id="idea" name="idea" required maxlength="200"></div>
      <div class="field"><label for="why">Why would it help?</label><textarea id="why" name="why" maxlength="2000"></textarea></div>
      <div class="field"><label for="email">Email (optional, only if you’d like a reply)</label><input id="email" name="email" type="email" maxlength="200" autocomplete="email"></div>
      <div class="hp" aria-hidden="true"><label for="website">Leave this empty</label><input id="website" name="website" tabindex="-1" autocomplete="off"></div>
      <button class="btn btn-primary" type="submit">Send idea</button>
      <p class="form-msg" role="status"></p>
    </form>
  </div>
  <div>
    <h2>What parents have asked for</h2>
    <ul class="ideas-list" id="ideas-list"><li><span class="muted">Loading…</span></li></ul>
  </div>
</div></section>
'''

DONATE = f'''
<div class="page-head"><div class="wrap"><h1>Support FocusGuard</h1><p>FocusGuard stays free forever, whether or not you give.</p></div></div>
<section><div class="wrap prose">
  <p>FocusGuard was made by a parent for their own family and is shared free with everyone else. There are no adverts and we never sell data, so the only running costs are paid out of pocket.</p>
  <h2>What your donation pays for</h2>
  <ul><li>Hosting for focusguard.uk, the update service and the relay for the parent app.</li><li>Getting FocusGuard signed so Windows trusts it straight away.</li><li>Time to keep building the ideas parents ask for.</li></ul>
  <p style="margin:32px 0"><a class="btn btn-primary btn-big" href="{STRIPE_LINK}" rel="noopener">Donate with Stripe</a></p>
  <p class="muted">Payments are handled by Stripe on their own secure page. This website keeps no cookies and never sees your card details.</p>
</div></section>
'''

PRIVACY = f'''
<div class="page-head tint-head"><div class="wrap"><h1>Your family’s data stays at home</h1><p>Plain English. No small print.</p>
  <div class="flow"><img src="/assets/img/privacy-flow.jpg" width="684" height="140" alt="Your PC keeps the rules, apps and history. Our server relays encrypted messages. Your phone runs the optional parent app. The links between them are locked.">
  <p class="flow-note">{LOCK_S}Only your devices can read the messages.</p></div>
</div></div>
<section><div class="wrap">
  <h2>What happens to your data</h2>
  <div class="cards two">
    <div class="card row">{I_PC}<p><strong>Stays on your PC</strong><span>Your rules, app and website lists (site names only, never pages), activity history, PIN hash and optional reset email.</span></p></div>
    <div class="card row">{I_CLOUD}<p><strong>Passes through our server</strong><span>Encrypted requests, approvals and status updates, deleted after delivery.</span></p></div>
    <div class="card row">{I_ID}<p><strong>What we keep</strong><span>A pairing ID and last check-in time for each device. No names or accounts.</span></p></div>
    <div class="card row">{I_EYE}<p><strong>What we never do</strong><span>No ads, tracking cookies or identifying analytics. We never sell or share your data.</span></p></div>
  </div>
  <h2 style="margin-top:44px">A few more details</h2>
  <dl class="details">
    <div>{I_MAIL}<dt>PIN reset emails</dt><dd>Your PC creates a one-time code. We email it and keep only a temporary count to prevent abuse.</dd></div>
    <div>{I_GLOBE}<dt>Sorting new apps</dt><dd>To put a new Store app in the right group, the PC asks the Microsoft Store what kind of app it is. Only the app's package name is sent, and you can turn this off in Settings.</dd></div>
    <div>{I_GLOBE}<dt>This website</dt><dd>No cookies. Security logs last up to 14 days. We keep submitted ideas and use your email only to reply.</dd></div>
    <div>{I_BIN}<dt>Deleting your data</dt><dd>Uninstall to clear the PC. Unpair your phone to remove its ID from our server.</dd></div>
    <div>{I_PERSON}<dt>Who runs FocusGuard</dt><dd>Mark Smeed, UK · <a href="mailto:hello@focusguard.uk">hello@focusguard.uk</a></dd></div>
  </dl>
</div></section>
'''

HELP = '''
<div class="page-head"><div class="wrap"><h1>Help</h1><p>Answers to common questions.</p></div></div>
<section><div class="wrap prose faq">
  <details open><summary>I’ve forgotten my PIN</summary><p>On the PIN screen, choose <strong>Forgot PIN?</strong>. If you added a parent email during setup, we’ll email you a one-time code to set a new PIN. A paired phone can also reset it. Running Setup again does not reset the PIN, so a child can’t use it to get around FocusGuard.</p></details>
  <details><summary>How do I uninstall FocusGuard?</summary><p>Open the Parent panel, enter your PIN, and run Setup again choosing <strong>Uninstall</strong>. This removes FocusGuard and its settings from the PC.</p></details>
  <details><summary>Which browsers does it work with?</summary><p>Website rules (coming in the next version) work in Chrome, Edge and Firefox. Other browsers are blocked unless you allow them, so website rules can’t be dodged by installing a new browser.</p></details>
  <details><summary>Can a VPN get round it?</summary><p>App rules work whatever the network. Website rules are applied inside the browser, so they will still apply on a VPN. A VPN app itself can be put in the “needs your OK” group.</p></details>
  <details><summary>What if the PC is offline?</summary><p>All rules run on the PC, so blocking keeps working offline. Requests to your phone are sent once the PC is back online; you can always approve at the PC with your PIN.</p></details>
  <details><summary>Windows says “Windows protected your PC”</summary><p>Click <strong>More info</strong>, then <strong>Run anyway</strong>. This appears because FocusGuard isn’t signed yet; we’re working on it.</p></details>
  <details><summary>An app keeps closing that should be allowed</summary><p>Open the Parent panel, go to <strong>Apps</strong>, find the app and set it to <strong>Always allowed</strong>.</p></details>
  <h2>Still stuck?</h2>
  <p>Email <a href="mailto:hello@focusguard.uk">hello@focusguard.uk</a> and we’ll help.</p>
</div></section>
'''

PAGES = [
    ("index.html", "FocusGuard: homework first, games later", "A free app for Windows that keeps homework time focused. Your family’s data stays at home.", HOME),
    ("how-it-works.html", "How it works · FocusGuard", "Three groups, a polite pop-up and approvals from your phone.", HOW),
    ("download.html", "Download · FocusGuard", "Download FocusGuard free for Windows 10 and 11.", DOWNLOAD),
    ("parent-app.html", "Parent app · FocusGuard", "Approve extra time from your iPhone or Android phone.", PARENT),
    ("ideas.html", "Ideas · FocusGuard", "Suggest a feature for FocusGuard.", IDEAS),
    ("donate.html", "Support FocusGuard", "FocusGuard is free forever. Donations help with hosting.", DONATE),
    ("privacy.html", "Privacy · FocusGuard", "Your family’s data stays at home. Plain-English privacy.", PRIVACY),
    ("help.html", "Help · FocusGuard", "Forgotten PIN, uninstalling, browsers, VPNs and more.", HELP),
]

if __name__ == "__main__":
    if DIST.exists(): shutil.rmtree(DIST)
    shutil.copytree(ROOT / "assets", DIST / "assets")
    shutil.copytree(ROOT / "static", DIST, dirs_exist_ok=True)
    for f, t, d, b in PAGES: (DIST / f).write_text(page(f, t, d, b), encoding="utf-8")
    print("Built", len(PAGES), "pages into", DIST)
