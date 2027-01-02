#!/usr/bin/env python3
"""Builds the static focuscollie.uk site into dist/. Run: python3 build.py"""
import hashlib, json, pathlib, re, shutil, sys

SITE = "https://focuscollie.uk"
UPDATED = "2026-12-30"  # Change this when the wording changes; it goes in sitemap.xml.
OWNER = "Mark Smeed"
FIRST_YEAR = "2026"  # When FocusCollie was first published. Later years are added from UPDATED, as in 2026–2027.
YEARS = FIRST_YEAR if UPDATED[:4] == FIRST_YEAR else f"{FIRST_YEAR}–{UPDATED[:4]}"
REPO = "https://github.com/marksmeed/focus-guard"
ROOT = pathlib.Path(__file__).parent
DIST = ROOT / "dist"
# Mark will create this in his Stripe account; until then it is a placeholder.
GA_ID = "G-CB1BY5JHX7"  # The website’s Google Analytics measurement ID (public). Empty means no visits are counted.
STRIPE_LINK = "https://buy.stripe.com/8x228rdm9folayo0BK8g000"

SHIELD = '<svg aria-hidden="true" viewBox="0 0 64 64"><path d="M32 3C41 3 50 5.5 57 9V30C57 45.5 46.5 55.5 32 61C17.5 55.5 7 45.5 7 30V9C14 5.5 23 3 32 3Z" fill="#fff" stroke="#0F766E" stroke-width="3.5" stroke-linejoin="round"/><path d="M21.5 21L22.5 11.5Q16.5 11.5 11.5 18.5Q15.5 19.5 18.5 23Z" fill="#0F766E"/><path d="M42.5 21L41.5 11.5Q47.5 11.5 52.5 18.5Q48.5 19.5 45.5 23Z" fill="#0F766E"/><path d="M22.5 11.5Q17.5 12.5 13.5 17.6Q17 16.8 20.2 17.8Z M41.5 11.5Q46.5 12.5 50.5 17.6Q47 16.8 43.8 17.8Z" fill="#134E4A" opacity=".45"/><path d="M20.5 18.5Q32 13.5 43.5 18.5Q48.5 25 47 31L48.5 34.5L45 35Q42 41 37 46H27Q22 41 19 35L15.5 34.5L17 31Q15.5 25 20.5 18.5Z" fill="#0F766E"/><path d="M30.6 18.4Q32 18 33.4 18.4L34.6 31.5Q41.5 33.5 41.5 40Q40.5 47.5 32 48.5Q23.5 47.5 22.5 40Q22.5 33.5 29.4 31.5Z" fill="#fff"/><circle cx="25.2" cy="27.3" r="2.3" fill="#fff"/><circle cx="38.8" cy="27.3" r="2.3" fill="#fff"/><circle cx="25.5" cy="27.6" r="1.15" fill="#134E4A"/><circle cx="38.5" cy="27.6" r="1.15" fill="#134E4A"/><path d="M29 37.3C29 35.9 35 35.9 35 37.3C35 38.8 33.4 40.3 32 40.3C30.6 40.3 29 38.8 29 37.3Z" fill="#0F766E"/><path d="M32 40.3V42M28.3 42.4C30 44.2 34 44.2 35.7 42.4" fill="none" stroke="#0F766E" stroke-width="1.5" stroke-linecap="round"/></svg>'
SHIELD_DARK = '<svg aria-hidden="true" viewBox="0 0 64 64"><path d="M32 3C41 3 50 5.5 57 9V30C57 45.5 46.5 55.5 32 61C17.5 55.5 7 45.5 7 30V9C14 5.5 23 3 32 3Z" fill="#fff" stroke="#CCEDE9" stroke-width="3.5" stroke-linejoin="round"/><path d="M21.5 21L22.5 11.5Q16.5 11.5 11.5 18.5Q15.5 19.5 18.5 23Z" fill="#0F766E"/><path d="M42.5 21L41.5 11.5Q47.5 11.5 52.5 18.5Q48.5 19.5 45.5 23Z" fill="#0F766E"/><path d="M22.5 11.5Q17.5 12.5 13.5 17.6Q17 16.8 20.2 17.8Z M41.5 11.5Q46.5 12.5 50.5 17.6Q47 16.8 43.8 17.8Z" fill="#134E4A" opacity=".45"/><path d="M20.5 18.5Q32 13.5 43.5 18.5Q48.5 25 47 31L48.5 34.5L45 35Q42 41 37 46H27Q22 41 19 35L15.5 34.5L17 31Q15.5 25 20.5 18.5Z" fill="#0F766E"/><path d="M30.6 18.4Q32 18 33.4 18.4L34.6 31.5Q41.5 33.5 41.5 40Q40.5 47.5 32 48.5Q23.5 47.5 22.5 40Q22.5 33.5 29.4 31.5Z" fill="#fff"/><circle cx="25.2" cy="27.3" r="2.3" fill="#fff"/><circle cx="38.8" cy="27.3" r="2.3" fill="#fff"/><circle cx="25.5" cy="27.6" r="1.15" fill="#134E4A"/><circle cx="38.5" cy="27.6" r="1.15" fill="#134E4A"/><path d="M29 37.3C29 35.9 35 35.9 35 37.3C35 38.8 33.4 40.3 32 40.3C30.6 40.3 29 38.8 29 37.3Z" fill="#0F766E"/><path d="M32 40.3V42M28.3 42.4C30 44.2 34 44.2 35.7 42.4" fill="none" stroke="#0F766E" stroke-width="1.5" stroke-linecap="round"/></svg>'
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

GLOBE = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18"/></svg>'
DLICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M12 4v11M7 10l5 5 5-5M5 20h14"/></svg>'

# The basic facts in the form search engines and AI assistants read. Keep it matching the visible text.
FACTS = json.dumps([{
    # The name Google shows above the site's results.
    "@context": "https://schema.org",
    "@type": "WebSite",
    "name": "FocusCollie",
    "alternateName": ["Focus Collie", "focuscollie.uk"],
    "url": SITE + "/",
}, {
    "@context": "https://schema.org",
    "@type": "SoftwareApplication",
    "name": "FocusCollie",
    "url": SITE + "/",
    "description": "A free parental control app for Windows that lets parents choose which apps their child can use on a PC, and when, so that homework gets done before games.",
    "applicationCategory": "UtilitiesApplication",
    "operatingSystem": "Windows 10, Windows 11",
    "downloadUrl": SITE + "/download.html",
    "inLanguage": "en-GB",
    "offers": {"@type": "Offer", "price": "0", "priceCurrency": "GBP"},
    "author": {"@type": "Person", "name": OWNER},
    "copyrightHolder": {"@type": "Person", "name": OWNER},
    "copyrightYear": int(FIRST_YEAR),
    "license": REPO + "/blob/main/LICENSE",
    "isAccessibleForFree": True,
    "sameAs": REPO,
}], indent=1)

# A changed file gets a new address, so returning visitors don't see new pages with the old styles their browser kept.
def asset(name): return f"/assets/{name}?v={hashlib.sha256((ROOT / 'assets' / name).read_bytes()).hexdigest()[:8]}"

def url(file, lang="en"): return SITE + "/" + ("" if lang == "en" else lang + "/") + ("" if file == "index.html" else file)

# The other languages. Each has the pages below in a folder of its own, made from the finished English page with the words in
# words/<lang>.json. "python3 build.py missing" says what they don't have yet; until then that text shows in English.
LANGUAGES = {"en": "English", "de": "Deutsch", "es": "Español", "fr": "Français", "it": "Italiano", "pl": "Polski", "tr": "Türkçe"}
ONLY_ENGLISH = ("ideas.html", "copyright.html")
# What site.js says by itself. It gets these from the page.
SCRIPT_WORDS = ["Version {0} · about {1} MB · Windows 10 and 11 · Free", "Play video", "Pause video", "Sending…", "That didn’t send. Please try again.", "Donate £{0} with Stripe", "Donate with Stripe",
    "Thank you, your message has been sent. I will reply by email.", "Sorry, your message didn’t send. Please try again.",
    # What contact.php can answer.
    "Please add your email address so that I can reply.", "Please write a message first.", "Sorry, that is a lot of messages in one hour. Please try again later.", "Sorry, your message didn’t save. Please try again."]
# Only on the pages in other languages.
PC_IN_ENGLISH = "The Windows app is in English for now. The parent app for your phone is in your language."

# What the download and help pages say about the signature: first before the signed wording is switched on, then after.
SIGNED = False  # True once Mark has read the publisher's name in Windows' own question.
SIGNED_WORDS = (('Not yet digitally signed · <a href="#smartscreen">What this means</a>', 'Digitally signed · <a href="#smartscreen">What this means</a>'),
    ('<strong>Why does Windows show a warning?</strong><p>Windows SmartScreen warns you about apps that haven’t been digitally signed, and FocusCollie hasn’t been signed yet. If you downloaded it from focuscollie.uk and are happy to carry on, choose <strong>More info</strong> and then <strong>Run anyway</strong>.</p>',
     '<strong>Why might Windows show a warning?</strong><p>FocusCollie is digitally signed, so Windows can tell you who made it. However, Windows SmartScreen can still warn you about a newly signed app until enough people have downloaded it. If you see the warning, choose <strong>More info</strong> and check that the publisher is <strong>Open Source Developer Mark Smeed</strong>, which is me. If it is, and you downloaded FocusCollie from focuscollie.uk, choose <strong>Run anyway</strong>. If it shows any other name, please don’t run it, and <a href="/contact.html">let me know</a>.</p>'),
    ('<p>Windows shows this for apps that haven’t been digitally signed, and FocusCollie hasn’t been signed yet. If you downloaded it from focuscollie.uk, choose <strong>More info</strong> and then <strong>Run anyway</strong>.</p>',
     '<p>Windows can show this for a newly signed app until enough people have downloaded it. FocusCollie is digitally signed, so Windows can also tell you who made it. If you see the warning, choose <strong>More info</strong> and check that the publisher is <strong>Open Source Developer Mark Smeed</strong>, which is me. If it is, and you downloaded FocusCollie from focuscollie.uk, choose <strong>Run anyway</strong>. If it shows any other name, please don’t run it, and <a href="/contact.html">let me know</a>.</p>'))
SIGNED_LINE, SIGNED_BOX, SIGNED_HELP = (words[SIGNED] for words in SIGNED_WORDS)

INLINE = r"</?(?:a|strong|em|b|br|code)\b[^>]*>"
# The words between two tags that aren't inside a line, or in an attribute that is read out or shown.
TEXT = re.compile(rf"(?<=[>\0])((?:[^<>\0]|{INLINE})+)(?=[<\0])")
ATTRIBUTE = re.compile(r'(\s(?:alt|aria-label|placeholder|content)=")([^"]+)(")')
def words_of(text):
    """A text as it is in the files: without the tags around it, and with <1> for a tag inside it. Also the tags, to put them back."""
    def cut(around):
        before = re.match(rf"(?:{around})*", text).group()
        after = re.search(rf"(?:{around})*$", text[len(before):]).group()
        return before, text[len(before):len(text) - len(after)], after
    before, middle, after = cut(rf"\s|{INLINE}")
    # A tag that is opened in the words and closed in what was cut off, or the other way round, belongs inside.
    if any(len(re.findall(rf"<{tag}\b", middle)) != middle.count(f"</{tag}>") for tag in ("a", "strong", "em", "b", "code")): before, middle, after = cut(r"\s")
    tags = []
    def number(m): tags.append(m.group()); return f"<{len(tags)}>"
    return before, re.sub(INLINE, number, middle), after, tags

missing, used = {}, {}
def translated(html, lang):
    """The finished page in another language."""
    words = json.loads((ROOT / "words" / f"{lang}.json").read_text(encoding="utf-8")) if (ROOT / "words" / f"{lang}.json").exists() else {}
    def say(text):
        if not re.search(r"[A-Za-z]{2}", re.sub(r"<\d+>|&\w+;", "", text)) or re.fullmatch(r"[\w./-]*\.(uk|com|exe)[\w./-]*|width=.*|FocusCollie|website", text) or text in LANGUAGES.values() or text.lower() in LANGUAGES: return text
        used.setdefault(lang, set()).add(text)
        if text not in words: missing.setdefault(lang, []).append(text)
        return words.get(text, text)
    def line(m):
        before, text, after, tags = words_of(m.group(1))
        out = say(text)
        for n, tag in enumerate(tags, 1): out = out.replace(f"<{n}>", tag)
        return before + out + after
    head, body = html.replace("</a><a", "</a>\0<a").split("<body>")  # Two links side by side are two texts.
    body = ATTRIBUTE.sub(lambda m: m[1] + say(m[2]) + m[3], TEXT.sub(line, body))
    head = re.sub(r'(<title>|<meta (?:name="description"|property="og:(?:title|description)") content=")([^"<]+)', lambda m: m[1] + say(m[2]), head)
    # Links between the pages stay in the language.
    for file, *_ in PAGES:
        if file not in ONLY_ENGLISH: body = re.sub(rf'href="/{"" if file == "index.html" else re.escape(file)}(?=["#])', f'href="/{lang}/{"" if file == "index.html" else file}', body)
    script = json.dumps({text: say(text) for text in SCRIPT_WORDS}, ensure_ascii=False)
    return f'{head}<body>{body}'.replace("\0", "").replace('<html lang="en-GB">', f'<html lang="{lang}">').replace("</head>", f'<script type="application/json" id="words">{script}</script>\n</head>')

def languages(file, lang):
    """The menu in the top bar. A page that is only in English has none."""
    if file in ONLY_ENGLISH: return ""
    links = "".join(f'<a href="{url(file, l)[len(SITE):]}" lang="{l}" hreflang="{l}"{" aria-current=true" if l == lang else ""}>{name}</a>' for l, name in LANGUAGES.items())
    return f'<details class="languages"><summary aria-label="Language">{GLOBE}{lang.upper()}</summary><div translate="no">{links}</div></details>'

def page(file, title, desc, body, lang="en"):
    facts = f'<script type="application/ld+json">{FACTS}</script>\n' if file == "index.html" else ""
    nav = "".join(f'<a href="/{f}"{" aria-current=page" if f == file else ""}>{t}</a>' for f, t in NAV if lang == "en" or f not in ONLY_ENGLISH)
    others = "" if file in ONLY_ENGLISH else "".join(f'\n<link rel="alternate" hreflang="{l}" href="{url(file, l)}">' for l in LANGUAGES) + f'\n<link rel="alternate" hreflang="x-default" href="{url(file)}">'
    if lang != "en" and file in ("index.html", "download.html"):
        body = re.sub(r'(<ul class="(?:ticks|reqs)">.*?</ul>)', lambda m: f'{m[1]}<p class="in-english">{PC_IN_ENGLISH}</p>', body, count=1)
    return f'''<!DOCTYPE html>
<html lang="en-GB">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title}</title>
<meta name="description" content="{desc}">
<link rel="canonical" href="{url(file, lang)}">{others}
<meta property="og:title" content="{title}">
<meta property="og:description" content="{desc}">
<meta property="og:url" content="{url(file, lang)}">
<meta property="og:type" content="website">
<meta name="theme-color" content="#0F766E">
<link rel="icon" href="/assets/favicon.svg" type="image/svg+xml">
<link rel="stylesheet" href="{asset('style.css')}">
<script src="{asset('site.js')}" defer></script>
<script src="{asset('analytics.js')}" data-id="{GA_ID}"></script>
{facts}</head>
<body>
<a class="skip" href="#main">Skip to content</a>
<header class="site-header"><div class="wrap">
<a class="brand" href="/">{SHIELD}FocusCollie</a>
<button class="nav-toggle" aria-controls="nav" aria-expanded="false" aria-label="Menu"><svg viewBox="0 0 24 24" fill="none" stroke="#0F766E" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M4 12h16M4 17h16"/></svg></button>
<nav class="nav" id="nav" aria-label="Main">{nav}<a class="btn btn-primary" href="/download.html">{DLICON}Download free</a></nav>
{languages(file, lang)}
</div></header>
<main id="main">
{body}
</main>
<footer class="site-footer"><div class="wrap">
<div class="top"><a class="brand" href="/">{SHIELD_DARK}FocusCollie</a>
<nav aria-label="Footer"><a href="/how-it-works.html">How it works</a><a href="/parent-app.html">Parent app</a><a href="/privacy.html">Privacy</a><a href="/help.html">Help</a><a href="/ideas.html">Ideas</a><a href="/contact.html">Contact</a><a href="/donate.html">Support FocusCollie</a></nav></div>
<div class="bottom"><span>Made by a parent in the UK. Free forever.</span><a href="/contact.html">Contact me</a></div>
<p class="legal">© {YEARS} {OWNER}. FocusCollie is open source, and you are welcome to use it under the GPL-3.0 licence. <a href="/copyright.html">More about copyright</a></p>
</div></footer>
</body>
</html>
'''

DL_BTN = f'<a class="btn btn-white" href="/download.html#start">{WIN_COL}Download for Windows</a>'

HOME = f'''
<section class="hero" data-video="/media/hero">
  <div class="hero-media" aria-hidden="true"><img class="hero-still" src="/assets/img/hero-bg-1536.jpg" srcset="/assets/img/hero-bg-768.jpg 768w, /assets/img/hero-bg-1536.jpg 1536w" sizes="(max-width:860px) 100vw, 62vw" alt=""><video muted loop playsinline preload="none"></video></div>
  <div class="wrap">
    <div>
      <p class="made-pill">{HEART_O}Made by a parent in the UK</p>
      <h1>Homework first.<br><span class="soft">Games later.</span></h1>
      <p class="lead">FocusCollie is a free parental control app for Windows that keeps games closed while your child does their homework. You choose which apps they can use, and when.</p>
      <div class="ctas">{DL_BTN}<a class="text-link" href="#how">How it works {ARROW_D}</a></div>
      <ul class="ticks"><li>{TICK}Windows 10 &amp; 11</li><li>{TICK}Free forever</li><li>{TICK}No adverts</li></ul>
    </div>
    <p class="sr-only">Picture: the FocusCollie Parent panel on a laptop, showing homework time with two games blocked and Notes allowed. Privacy first.</p>
  </div>
  <button class="pause" aria-label="Pause video">&#10074;&#10074;</button>
</section>
<section class="promise"><div class="wrap">
  <div>{I_HOME}<p><strong>Your data stays home</strong><span>Your rules and activity are kept on your PC.</span></p></div>
  <div>{I_HEART}<p><strong>Free, no adverts</strong><span>There is nothing to pay, now or later.</span></p></div>
  <div>{I_DEVICES}<p><strong>One PC or several</strong><span>With a parent app for your phone, if you want it.</span></p></div>
</div></section>
<section id="how"><div class="wrap">
  <h2 class="center">How does FocusCollie work?</h2>
  <ol class="how">
    <li><div class="pic"><img src="/assets/img/how1.jpg" width="250" height="186" alt="FocusCollie listing the apps on the PC."></div><h3>Install FocusCollie</h3><p>To begin with it only lists the apps on the PC. Nothing is blocked.</p></li>
    <li><div class="pic"><img src="/assets/img/how2.jpg" width="256" height="186" alt="Choosing a rule for an app: Always allowed, Set times or Needs approval."></div><h3>Set your rules</h3><p>Choose which apps are always allowed, and which have set times.</p></li>
    <li><div class="pic"><img src="/assets/img/how3.jpg" width="242" height="186" alt="The parent app: Sam asked for 30 minutes, with Decline and Approve."></div><h3>Allow extra time</h3><p>If your child asks for longer, you can say yes at the PC with your PIN, or from your phone.</p></li>
  </ol>
</div></section>
<section class="tint"><div class="wrap">
  <h2 class="center">What can FocusCollie do?</h2>
  <div class="cards does">
    <div class="card">{I_HAND}<h3>Block games on the PC</h3><p>FocusCollie recognises games such as Roblox, Minecraft and Fortnite, along with games from Steam and Epic Games, and puts them in one group. You choose when that group is allowed.</p></div>
    <div class="card">{I_CLOCK}<h3>Set daily time limits</h3><p>You can give games a daily limit, such as an hour, with a different one at weekends. Your child sees a countdown before anything closes, so there is time to save.</p></div>
    <div class="card">{I_HOME}<h3>Start homework mode</h3><p>During homework, only the apps and websites you have allowed will open. You can start it yourself, or have it start at the same times each week.</p></div>
    <div class="card">{I_GLOBE}<h3>Block websites</h3><p>Website rules work in Chrome, Edge, Brave and Firefox. There are ready-made groups for porn, gambling, social media and more, so you don’t have to list every site.</p></div>
    <div class="card">{I_INFO}<h3>Keep AI out of homework</h3><p>When website rules are on, ChatGPT, Gemini, Copilot and other AI websites are off in homework mode unless you allow them.</p></div>
    <div class="card">{I_CAL}<h3>Set hours for the PC</h3><p>You can choose the hours your child’s Windows account can be used, and it is locked outside them. Your own account isn’t affected.</p></div>
  </div>
</div></section>
<section id="family-safety"><div class="wrap">
  <h2>How is FocusCollie different from Microsoft Family Safety?</h2>
  <p class="intro">Microsoft Family Safety is a good place to start, and it covers Xbox and Android as well. I made FocusCollie for a Windows PC, for families where Family Safety doesn’t quite fit.</p>
  <table class="groups-table versus">
    <thead><tr><th scope="col"><span class="sr-only">What you need to know</span></th><th scope="col">FocusCollie</th><th scope="col">Microsoft Family Safety</th></tr></thead>
    <tbody>
      <tr><th scope="row">Your child’s Windows account</th><td>A local account or a Microsoft account</td><td>A Microsoft account</td></tr>
      <tr><th scope="row">Website rules work in</th><td>Chrome, Edge and Brave, and in Firefox once you allow it. Other browsers are blocked until you allow them</td><td>Edge. Other browsers are blocked while its filter is on, unless you unblock them</td></tr>
      <tr><th scope="row">If your child is an administrator</th><td>It still works, with an extra option in Setup. A standard account is safer</td><td>Microsoft suggests a standard account, as an administrator can change its settings</td></tr>
      <tr><th scope="row">Devices it can limit</th><td>Windows 10 and 11 PCs only</td><td>Windows, Xbox and Android</td></tr>
    </tbody>
  </table>
  <p class="small">Checked in December 2026 against Microsoft’s own pages on <a href="https://support.microsoft.com/en-gb/family-safety/filter-websites-and-searches-using-microsoft-family-safety">website filters</a>, <a href="https://support.microsoft.com/help/e1fb76e6-a320-4496-beeb-bb363378c6d8">administrator accounts</a> and <a href="https://support.microsoft.com/en-us/family-safety/set-app-and-game-limits">app limits</a>.</p>
</div></section>
<section class="tint"><div class="wrap faq2">
  <div><h2>Questions parents ask</h2><a class="arrow-link" href="/help.html">More questions and answers →</a></div>
  <div class="faq">
    <details open><summary>Does FocusCollie cost anything?</summary><p>No, FocusCollie is free and will stay free. There are no adverts and no subscriptions. If you would like to help with the hosting costs you can <a href="/donate.html">make a donation</a>, but please don’t feel you have to.</p></details>
    <details><summary>Who made FocusCollie?</summary><p>I did. I’m Mark Smeed, a parent in the UK, and I made FocusCollie for my own family. It seemed a shame not to share it, so other families are welcome to use it too. It is open source, so anyone can <a href="{REPO}">see how it is made on GitHub</a>.</p></details>
    <details><summary>Does my child need a Microsoft account?</summary><p>No. FocusCollie works with any Windows 10 or 11 account, including a local one that has no email address.</p></details>
    <details><summary>Can my child just close FocusCollie?</summary><p>Not easily. FocusCollie runs as two Windows services, and if one is stopped the other starts it again within a few seconds. Changing the rules or removing FocusCollie needs your PIN. If your child’s account is an administrator, there is an extra option to tick during setup. <a href="/help.html#administrator">More about administrator accounts</a>.</p></details>
    <details><summary>Does FocusCollie block websites as well as apps?</summary><p>Yes, in Chrome, Edge, Brave and Firefox. You can always allow a site, allow it at set times or block it. A list of school, video, game and social sites is there to start you off, and there are ready-made groups for things like porn, gambling and social media, updated every day. Firefox and other browsers such as Opera are blocked until you allow them.</p></details>
    <details><summary>Do I need the phone app?</summary><p>No. Everything can be done at the PC with your PIN. That said, with the parent app on your phone you can say yes to extra time without getting up from the sofa.</p></details>
    <details><summary>Where is my family’s data stored?</summary><p>On your own PC. That includes your rules, the list of apps and the activity history. The <a href="/privacy.html">privacy page</a> explains the few things that do go over the internet, and why.</p></details>
  </div>
</div></section>
<section class="cta-band"><div class="wrap">
  <div><h2>Would you like to give it a try?</h2><p>FocusCollie is free, and nothing is blocked until you turn it on.</p></div>
  <div class="center">{DL_BTN}<p class="small">Windows 10 &amp; 11</p></div>
</div></section>
'''

HOW = f'''
<div class="page-head"><div class="wrap"><h1>How FocusCollie works</h1><p>You sort the apps into groups, and FocusCollie closes the ones that aren’t allowed at that time.</p></div></div>
<section><div class="wrap">
  <h2>What can I do with each app?</h2>
  <table class="groups-table">
    <thead><tr><th scope="col">Group</th><th scope="col">When it can be used</th><th scope="col">For example</th></tr></thead>
    <tbody>
      <tr><td><span class="pill ok">Always allowed</span></td><td>At any time</td><td>Word, Chrome for homework</td></tr>
      <tr><td><span class="pill warn">Set times</span></td><td>At the times you choose, with a daily limit if you like</td><td>Games after 6pm on a school day</td></tr>
      <tr><td><span class="pill stop">Blocked</span></td><td>Only when you say yes</td><td>An app you’d rather they didn’t use</td></tr>
    </tbody>
  </table>
  <div class="cards old-cards">
    <div class="card"><span class="pill ok">Always allowed</span><h3 style="margin-top:12px">Can be used at any time</h3><p class="muted">This is for the things your child needs for homework, such as Word or Chrome.</p></div>
    <div class="card"><span class="pill warn">Set times</span><h3 style="margin-top:12px">Can be used at the times you choose</h3><p class="muted">This suits games and videos, for example after 6pm on a school day. You can add a daily limit as well, such as an hour of games a day.</p></div>
    <div class="card"><span class="pill stop">Blocked</span><h3 style="margin-top:12px">Closed unless you say yes</h3><p class="muted">Your child can still ask, and you can allow the app for as long as you think is right.</p></div>
  </div>
  <p class="muted" style="margin-top:16px">Any app you haven’t sorted is blocked. If you find that too strict, there is a setting to allow everything except the apps you block.</p>
</div></section>
<section class="tint"><div class="wrap cards two with-pics">
  <div>
    <img class="side-pic" src="/assets/img/how1.jpg" width="250" height="186" alt="FocusCollie listing the apps on the PC." loading="lazy">
    <h2>Will it block things straight away?</h2>
    <p>No, not unless you ask it to. FocusCollie spends up to 7 days learning about the PC first, and only closes what you have blocked or given times. It then tells you what each program does and suggests what to do with it, as most of us have no idea what half of them are for. Blocking only starts when you press the button, and you can skip the learning if you would rather start straight away.</p>
  </div>
  <div>
    <img class="side-pic" src="/assets/img/how-countdown.png" width="444" height="295" alt="The message your child sees: Roblox closes in 24 seconds, with buttons to ask a parent for more time or to close it." loading="lazy">
    <h2>What will my child see?</h2>
    <p>When an app isn’t allowed, a message appears with a 30 second countdown, so there is a chance to save any work before it closes. Your child can ask for 15 minutes, 30 minutes or an hour more. If you are there you can type your PIN and allow it. Otherwise the request waits for you in the Parent panel.</p>
  </div>
</div></section>
<section><div class="wrap phone-row">
  <img class="side-pic" src="/assets/img/how3.jpg" width="242" height="186" alt="The parent app: a request for 30 minutes, with Decline and Approve." loading="lazy">
  <div>
  <p class="soon-label">Optional</p>
  <h2>Can I approve requests from my phone?</h2>
  <p class="prose">Yes. The FocusCollie parent app works on iPhone and Android, and you connect it to the PC by scanning a QR code. It is optional, as everything can be done at the PC with your PIN. <a href="/parent-app.html">Read more about the parent app</a>.</p>
  <p style="margin-top:28px"><a class="btn btn-primary" href="/download.html#start">{WIN}Download free</a></p>
  </div>
</div></section>
'''

DOWNLOAD = f'''
<section class="dl-hero"><div class="wrap">
  <div class="dl-grid">
    <div>
      <h1>Download FocusCollie</h1>
      <p class="lead">FocusCollie is free, and works on Windows 10 and Windows 11.</p>
      <a class="btn btn-primary btn-big" href="/download/FocusGuard-Setup.exe" data-autostart>{WIN}Download for Windows</a>
      <p class="meta" data-version>Windows 10 and 11 · Free</p>
      <p class="signed">{SHIELD_O}{SIGNED_LINE}</p>
    </div>
    <img src="/assets/img/dl-laptop.jpg" width="340" height="140" alt="" class="dl-pic">
  </div>
  <ul class="reqs"><li>{I_PC}Windows 10 or 11</li><li>{I_KEY}Administrator access</li><li>{I_PHONE}No phone needed</li></ul>
  <div class="info-box" id="smartscreen">{I_INFO}<div>{SIGNED_BOX}</div></div>
</div></section>
<section><div class="wrap">
  <h2>How do I set up FocusCollie?</h2>
  <ol class="steps4 timeline">
    <li><div><h3>Open the installer</h3><p>Find FocusCollie Setup in your Downloads folder and open it.</p></div><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3v11M7.5 9.5 12 14l4.5-4.5"/><path d="M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4"/></svg></span></li>
    <li><div><h3>Choose your child’s account</h3><p>This is the one they use to sign in to Windows. Yours isn’t limited.</p></div><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="8" r="4"/><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"/></svg></span></li>
    <li><div><h3>Set a parent PIN</h3><p>Use 4 to 12 digits. Add your email too, in case you forget it.</p></div><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="5" y="10" width="14" height="10" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/><path d="M9.5 15h.01M12 15h.01M14.5 15h.01"/></svg></span></li>
    <li><div><h3>Press Install</h3><p>FocusCollie starts by learning about the PC, so it only closes what you block.</p></div><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><path d="m8 12.5 2.8 2.8L16.5 9.5"/></svg></span></li>
  </ol>
  <h2 style="margin-top:40px">What should I do next?</h2>
  <ul class="after">
    <li>{I_CAL}<p><strong>Look at what it found, then start blocking.</strong><span>FocusCollie tells you when it is ready, which is often the same day and at most 7 days. Right-click the FocusCollie shield by the clock, choose Parent, then <strong>Apps</strong> and <strong>Unsorted</strong>. Press <strong>Accept all</strong>, then <strong>Start blocking</strong>.</span></p></li>
    <li>{I_PHONE}<p><strong>There is also a parent app for your phone.</strong><span>It works on iPhone and Android and is optional, as everything can be done at the PC. <a href="/parent-app.html">Read about the parent app →</a></span></p></li>
  </ul>
</div></section>
'''

PARENT = '''
<div class="page-head with-art"><div class="wrap"><div><p class="soon-label">Optional</p><h1>The FocusCollie parent app</h1><p>With the parent app you can answer requests for more time from your phone, give extra time, start homework mode, sort new apps into groups and choose which websites are allowed.</p></div><img class="head-art" src="/assets/img/parent-phones.webp" width="440" height="517" alt="The parent app on two phones, asking whether to allow 15 more minutes."></div></div>
<section><div class="wrap">
  <h2>How do I put it on my phone?</h2>
  <p class="prose">You won’t need an app store, as it is a web app that you add to your home screen.</p>
  <div class="cards two">
  <div class="card"><h3 style="font-size:1.5rem">iPhone</h3><ol><li>Open <strong>focusguard.uk/app</strong> in Safari.</li><li>Tap the Share button, then <strong>Add to Home Screen</strong>.</li><li>Open FocusCollie from your home screen, and then connect it to the PC. Alerts only work from the home screen, so please do this first.</li></ol></div>
  <div class="card"><h3 style="font-size:1.5rem">Android</h3><ol><li>Open <strong>focusguard.uk/app</strong> in Chrome.</li><li>Tap the menu, then <strong>Add to Home screen</strong> or <strong>Install app</strong>.</li><li>Open FocusCollie, and then connect it to the PC.</li></ol></div>
  </div>
</div></section>
<section class="tint"><div class="wrap prose">
  <h2>How do I connect it to the PC?</h2>
  <div class="pair-row"><ol><li>On the PC, open the FocusCollie Parent panel and enter your PIN.</li><li>Open <strong>Phones</strong> and press <strong>Connect a phone</strong>, and a QR code will appear.</li><li>Point your phone’s camera at the code and tap the link, which opens the parent app. On iPhone, the page then shows you how to add it to your Home Screen, and you carry on from there.</li><li>Choose a PIN for the app, so that nobody else can use it if they pick up your phone. After that you can also open it with Face ID or a fingerprint.</li></ol>
  <img src="/assets/img/pair-qr.webp" width="520" height="362" alt="A laptop showing an example pairing code." loading="lazy"></div>
  <p>A second parent can join by scanning a QR code from the first parent’s phone.</p>
  <h2>Are the messages private?</h2>
  <p>Yes. Messages between your phone and your PC are encrypted, and only your own devices have the keys. They pass through the FocusCollie server, but it can’t read them.</p>
</div></section>
'''

def ideas_list(status):
    # The list lives in static/ideas.json: "progress" is being worked on, "done" is in the released version.
    ideas = json.loads((ROOT / "static" / "ideas.json").read_text(encoding="utf-8"))
    return "".join(f'<li>{TICK if status == "done" else I_CLOCK}<p><strong>{i["title"]}</strong><span>{i["note"]}</span></p></li>' for i in ideas if i["status"] == status)

IDEAS = f'''
<div class="page-head with-art"><div class="wrap"><div><h1>Ideas for FocusCollie</h1><p>If something would make FocusCollie more useful for your family, I would love to hear about it.</p></div><img class="head-art small-art" src="/assets/img/ideas-bulb.webp" width="360" height="364" alt=""></div></div>
<section><div class="wrap cards two">
  <div class="ideas-col">
    <h2>Share an idea</h2>
    <form id="idea-form" action="/api/idea.php" method="post">
      <div class="field"><label for="idea">Your idea</label><input id="idea" name="idea" required maxlength="200" placeholder="For example, a weekly summary by email"></div>
      <div class="field"><label for="why">How would it help?</label><textarea id="why" name="why" maxlength="2000" placeholder="How would this help your family?"></textarea></div>
      <div class="field"><label for="email">Email (optional)</label><input id="email" name="email" type="email" maxlength="200" autocomplete="email" placeholder="you@example.com" aria-describedby="email-hint"><p class="hint" id="email-hint">Only if you’d like a reply.</p></div>
      <div class="hp" aria-hidden="true"><label for="website">Leave this empty</label><input id="website" name="website" tabindex="-1" autocomplete="off"></div>
      <button class="btn btn-primary btn-wide" type="submit">Send idea</button>
      <p class="form-msg" role="status"></p>
    </form>
  </div>
  <div class="ideas-col">
    <h2>What am I working on now?</h2>
    <ul class="idea-notes">{ideas_list("progress")}</ul>
    <h2>What has been added so far?</h2>
    <p class="muted">All of these are in FocusCollie now. If yours isn’t here, please do send it to me.</p>
    <ul class="idea-notes done">{ideas_list("done")}</ul>
  </div>
</div></section>
'''

DONATE = f'''
<div class="page-head warm-head"><div class="wrap"><img class="family-art" src="/assets/img/donate-family.webp" width="720" height="654" alt="A drawing of a parent and child at a laptop."><h1>Support FocusCollie</h1><p>FocusCollie is free, and will stay free whether or not you donate.</p></div></div>
<section><div class="wrap prose">
  <p>I made FocusCollie for my own family and I’m happy to share it with yours. There are no adverts and I don’t sell anyone’s data, so I pay the running costs myself. If FocusCollie has been a help and you would like to put something towards them, thank you. It is very much appreciated.</p>
  <div class="donate-box">
    <h2>Choose an amount</h2>
    <div class="amounts" role="group" aria-label="Donation amount">
      <button type="button" data-amount="5">£5</button><button type="button" data-amount="10" aria-pressed="true">£10</button><button type="button" data-amount="20">£20</button><button type="button" data-amount="">Other</button>
    </div>
    <a class="btn btn-primary btn-wide" id="donate-go" href="{STRIPE_LINK}?__prefilled_amount=1000" data-base="{STRIPE_LINK}" rel="noopener">Donate £10 with Stripe</a>
    <p class="muted small-note">{LOCK_S}You choose the final amount on Stripe’s page.</p>
  </div>
  <h2>What do donations pay for?</h2>
  <ul class="pays-for"><li>{I_CLOUD}Hosting for this website, for updates, and for the parent app.</li><li>{I_HEART}Time to work on the ideas that parents send in.</li></ul>
  <p class="muted">Stripe takes the payment on its own secure page, so this website never sees your card details.</p>
</div></section>
'''

PRIVACY = f'''
<div class="page-head tint-head"><div class="wrap"><h1>Your family’s data stays at home</h1><p>FocusCollie keeps your rules, apps list and activity on your own PC. This page explains what does go over the internet, and why.</p>
  <div class="flow"><div class="flow-row"><div class="flow-node"><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="12" rx="1.5"/><path d="M8 20h8M12 16v4"/></svg></span><strong>Your PC</strong><span>Keeps the rules, apps and history</span></div><span class="flow-arrow" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="10" width="14" height="10" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/></svg></span><div class="flow-node"><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M7 18a4 4 0 0 1-.6-8A5.5 5.5 0 0 1 17 8.5a4.5 4.5 0 0 1 .5 9z"/></svg></span><strong>Our server</strong><span>Relays encrypted messages</span></div><span class="flow-arrow" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="10" width="14" height="10" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/></svg></span><div class="flow-node"><span class="inst-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="7" y="2.5" width="10" height="19" rx="2"/><path d="M11 18.5h2"/></svg></span><strong>Your phone</strong><span>Runs the optional parent app</span></div></div>
  <p class="flow-note">{LOCK_S}Only your devices can read the messages.</p></div>
</div></div>
<section><div class="wrap">
  <h2>What happens to my family’s data?</h2>
  <div class="cards two">
    <div class="card row">{I_PC}<p><strong>What stays on your PC</strong><span>Your rules, the list of apps, 30 days of activity, including when each account signed in and out and when its screen was locked, the names of websites opened in the last 30 days with when and roughly how long (not the pages; you can turn that list off), words searched for on Google, Bing and YouTube if you turn that on, how long each group of apps was open on each of the last 14 days, and your email address if you add one. Your PIN is stored as a hash, so the PIN itself isn’t saved. If you connect your phone, it gets the lists of apps and websites, the times and limits you have set, including homework times, rewards and holidays, the activity history and the time in each group, encrypted. If you give several PCs the same rules, your phone also shows you what is different and carries the rules from one PC to the other. Otherwise these only leave the PC if you choose to send me a report, or say yes to sending the names of programs or websites FocusCollie doesn’t know.</span></p></div>
    <div class="card row">{I_CLOUD}<p><strong>What passes through the server</strong><span>If you use the parent app, its requests, approvals and updates pass through the server encrypted. What your phone sends is deleted once the PC has it, or after about 10 minutes. The one exception is when you give several PCs the same rules and one of them is switched off, as the new rules then wait for it for up to 14 days, encrypted. The latest update from the PC is kept, still encrypted, until a newer one replaces it. If alerts are on, the server also keeps where to send them and two encrypted alerts, to use if the PC goes quiet or is off for two days.</span></p></div>
    <div class="card row">{I_ID}<p><strong>What the server keeps</strong><span>For the parent app, a pairing ID for each device and the time it last checked in. There are no accounts and it doesn’t ask for names.</span></p></div>
    <div class="card row">{I_EYE}<p><strong>What I will never do</strong><span>I won’t sell or share your data, show adverts, or use tracking cookies or analytics that identify you.</span></p></div>
  </div>
  <h2 style="margin-top:44px">When does FocusCollie use the internet?</h2>
  <dl class="details">
    <div>{I_GLOBE}<dt>Checking for updates</dt><dd>The PC checks focusguard.uk for new versions of FocusCollie, and for an updated list of common apps.</dd></div>
    <div>{I_MAIL}<dt>Resetting your PIN</dt><dd>If you forget your PIN, the PC makes a one-time code and sends it to the server with your email address, so the code can be emailed to you. The server doesn’t store your address. It keeps a scrambled count of recent requests for a short time, to prevent misuse.</dd></div>
    <div>{I_GLOBE}<dt>Sorting new apps</dt><dd>When a new Microsoft Store app is installed, the PC asks the Microsoft Store what kind of app it is, so it can go in the right group. Only the app’s package name is sent, and you can turn this off on the Apps page, under Rules for apps.</dd></div>
    <div>{I_GLOBE}<dt>Website groups</dt><dd>While website rules are on, the PC downloads lists of websites, such as gambling and social media, once a day from <a href="https://www.ipfire.org/dbl/">the IPFire project</a>. Each website is checked against them on the PC itself. If a website is on none of them, FocusCollie opens its front page from your PC to see whether it says it is for adults, and I am told nothing about it. The name of a website is only sent to me if you say yes to that, as explained next.</dd></div>
    <div>{I_GLOBE}<dt>Finding out what unknown websites are</dt><dd><p>Setup asks whether you would like FocusCollie to look up websites that aren’t on its lists. Nothing is sent unless you say yes. If you do, FocusCollie sends me the name of each one, such as example.com, and nothing else: not the page, not what was searched for, and nothing about you, your child or your PC. School, NHS, police and government websites are left out, and so is any name that has the name of an account on this PC in it.</p><p>My server asks Cloudflare’s family filter about the name, and I use Claude, an AI assistant made by Anthropic, to look up the rest. They see the website’s name, but not who asked. Once there is an answer the name is deleted, and only a code for it is kept, with the kind of website it is. A name without an answer is deleted after 30 days.</p><p>That being said, like any website, my hosting keeps a log of internet addresses and times. Someone with that log could work out that a PC at your address sent a name at a certain time, but the log doesn’t say which name. I do not do this. You can turn it off at any time in Settings.</p></dd></div>
    <div>{I_GLOBE}<dt>Showing your child’s homework</dt><dd><p>FocusCollie can show your child their homework, so that they know what needs doing before the games come out. It is switched off until you decide to turn it on.</p><p>To do this, your child signs in to GO 4 Schools on its own page, inside FocusCollie. I never see their password, and FocusCollie does not keep it either. Your child stays signed in on that PC, so that they are not asked every time. If GO 4 Schools signs your child out, FocusCollie may sign them in again through Microsoft, if Microsoft still remembers them on that PC.</p><p>FocusCollie then looks at the homework page about once an hour while your child is using the PC, and more often while they have the list open, so that it stays up to date. GO 4 Schools will see this as your child visiting the page.</p><p>The only things it keeps are the subject, the task, when it is due, what your child ticks off, the times, subjects and rooms of their lessons and, if you add more than one child, the names you type for them. That being said, all of this stays on your PC and I do not receive any of it. If you connect your phone, it can show those names too, in the activity history, which is sent to it encrypted.</p><p>The page is shown using a part of Windows made by Microsoft, called WebView2, which sends Microsoft some technical information about itself. If your child’s school uses Microsoft accounts, Microsoft will also see them signing in, as it does in any web browser.</p><p>Sparx Maths works differently, as FocusCollie does not read anything from it. You choose a day, and your child gets a reminder with a button to open the website.</p><p>If you change your mind, please do turn it off. FocusCollie will delete the homework straight away, and the sign-in as well, or the next time your child signs in to Windows if they are not signed in at the time.</p></dd></div>
    <div>{I_MAIL}<dt>Sending a report</dt><dd>If FocusCollie closes something your PC needs, you can press <strong>Send a report</strong> on the Activity page, or in the phone app. It lists the programs that were closed, and any that are open until you sort them, where they are on the PC, who made them and how often they were closed, along with your FocusCollie version, your Windows edition and version, and the name of your antivirus and whether it is on. You see all of it first, and nothing is sent unless you press Send. It can include games you haven’t sorted yet. It leaves out websites, Windows account names, and apps you have blocked or given times. The report is kept on the server and emailed to my FocusCollie mailbox, with your note and email address if you add them.</dd></div>
    <div>{I_GLOBE}<dt>Finding out what unknown programs do</dt><dd><p>Setup asks whether you would like to send me the names of programs FocusCollie doesn’t know, so I can find out what they are. Nothing is sent unless you say yes. After that, names are sent within a few minutes, so that you can have an answer soon. You can read the list and take off any name that hasn’t gone yet. If you said yes in a version before 0.8.0, each name still waits a day, unless you press “Send them now” or turn sending off and on again. After that, new names are sent within a few minutes too. For each program it sends the name, the company that made it, the version, the product name and original file name written in the file, the kind of folder it is in (such as Program Files), up to four folder names inside it (such as HP, Telemetry), the program that opens it if we know the company that signed it, and the file’s fingerprint, which is usually the same on every PC. If I couldn’t find out what a program is before FocusCollie sent all of these, it is sent once more. It never sends the full folder path, websites, games it recognises, documents, account names, or what your child did and when. Programs that no company has signed are left out, and so is anything with an account name, the PC’s name or an email address in it.</p><p>When FocusCollie finds a program it doesn’t recognise, it sends me the details of that program, but nothing about you, your child or your PC. They go into one list for everyone, which also shows how many times each program has been sent and the day it first appeared.</p><p>That being said, like any website, my hosting keeps a log of internet addresses and times. As a PC sends its programs about a minute apart, someone with that log could work out that a group of them came from the same address. I do not do this.</p><p>I use Claude, an AI assistant made by Anthropic, to look up each program and write the description you see. If it suggests that a program should be left open or blocked on every PC, I check that myself first.</p><p>How long the hosting’s log is kept is under “This website” below. As the list doesn’t say whose PC a name came from, I can’t find or remove yours afterwards. You can turn it off at any time in Settings.</p></dd></div>
    <div>{I_MAIL}<dt>Telling me a suggestion isn’t right</dt><dd>If you press <strong>Not right?</strong> beside a program, FocusCollie shows you a short message with the program’s name, who made it and what FocusCollie said about it, along with your FocusCollie version and your Windows edition and version. It is only sent if you press Send, along with your note and email address if you add them, and it is kept in the same place as reports.</dd></div>
    <div>{I_GLOBE}<dt>Telling the PC to check</dt><dd>If you use the parent app, your PC keeps a connection open to Cloudflare, which tells it straight away when a message is waiting on the FocusCollie server. Cloudflare sees your PC’s internet address, but none of the messages.</dd></div>
    <div>{I_GLOBE}<dt>The browser extension</dt><dd>No AI Answers for Google Search is a separate, optional extension. It asks Google for its plain list of websites, and does all of this in your browser. It doesn’t read, keep or send your searches or the websites you open. The only thing it saves is whether you have switched it on or off.</dd></div>
  </dl>
  <h2 style="margin-top:44px">Other things you may want to know</h2>
  <dl class="details">
    <div>{I_GLOBE}<dt>This website</dt><dd>It doesn’t use cookies, so there is no cookie message to click. The company that hosts it keeps a log of visits and update checks, including internet addresses, for up to about two months. It also keeps monthly visitor statistics, which include internet addresses too and have no set end date. I use the log to count how many homes and PCs use FocusCollie and how often it is downloaded, and I count how many PCs have a phone connected. I only save the totals, so they don’t say who anyone is. If you send me a message or an idea, it is kept on the server and emailed to my FocusCollie mailbox, along with your name and email address if you gave them. I only use your address to reply to you. If you open the contact page from the app, your FocusCollie version is sent too. If you would like a message deleted, please ask me on the contact page.</dd></div>
    <div>{I_EYE}<dt>Counting visits</dt><dd><p>I use Google Analytics on this website to see how often each page is opened, which websites people come from, roughly where they are, what kind of device they use and how often FocusCollie is downloaded. This helps me see which pages are useful and which need more work.</p><p>I have set it up without cookies, so it can’t tell whether you have been here before, and it counts each page you open separately. Google receives your internet address to work out your rough area, but says that it doesn’t keep it. I have switched off the advert features, and Google’s use of the numbers for its own products. The separate records are deleted after two months, which leaves only the totals.</p><p>It is only on this website. It isn’t in FocusCollie on your PC or in the parent app. That said, if you would rather not be counted, please press the button below. Your browser will remember that, and nothing will be sent to Google from this website.</p><p><button class="btn btn-quiet" id="count-toggle" type="button" hidden>Don’t count my visits</button> <span id="count-note" role="status"></span></p></dd></div>
    <div>{I_BIN}<dt>Deleting your data</dt><dd>When you remove FocusCollie, untick “Keep my settings and apps list” and everything it saved on the PC is deleted. Disconnecting your phone removes its ID and its messages from the server.</dd></div>
    <div>{I_PERSON}<dt>Who runs FocusCollie</dt><dd>I do. I’m Mark Smeed, in the UK, and you can send me a message on the <a href="/contact.html">contact page</a>.</dd></div>
  </dl>
</div></section>
'''

HELP = f'''
<div class="page-head"><div class="wrap"><h1>FocusCollie help</h1><p>These are the questions that tend to come up. If yours isn’t here, please do <a href="/contact.html">send me a message</a>.</p></div></div>
<section><div class="wrap prose faq">
  <details open><summary>What do I do if I forget my PIN?</summary><p>Choose <strong>Forgot PIN?</strong> on the PIN screen. If you have added your email address, you will be sent a 6-digit code that lets you set a new PIN. The code works for 15 minutes. If you have connected a phone, you will also be asked to allow the new PIN in the phone app, in case your child can open your email. If you would rather not use the phone app, you can set up Google Authenticator or a similar app in Settings and use a code from that instead. If you have set up either of those but can’t use it, choose <strong>I can’t use my phone</strong> to start a 24 hour wait, after which the emailed code will work by itself. You can also choose a memorable word in Settings, which will set a new PIN even if you have lost your phone and your email. I can’t reset your PIN for you, as I would have no way of knowing that it was you asking. Running Setup again won’t reset the PIN, as otherwise your child could do the same.</p></details>
  <details><summary>How do I remove FocusCollie?</summary><p>Run FocusCollie Setup again, or find FocusCollie in the list of apps in Windows Settings. Choose <strong>Remove FocusCollie</strong> and enter your PIN. Your settings are kept in case you install it again, so untick that option if you would like them deleted too. If Windows Settings can’t find the uninstaller, download FocusCollie Setup from this website and run that.</p></details>
  <details id="administrator"><summary>What if my child’s account is an administrator?</summary><p>FocusCollie still works. During setup, tick <strong>Stop anyone turning FocusCollie off, even administrators</strong>. That said, someone who knows Windows very well and has administrator access could still find a way round it, so a standard account is safer if you are able to use one.</p></details>
  <details><summary>Why did an app close when it should be allowed?</summary><p>It probably hasn’t been sorted yet, as apps that aren’t on a list are blocked once FocusCollie has finished learning. Open the Parent panel, go to <strong>Apps</strong>, find the app and choose <strong>Always allow</strong>.</p></details>
  <details><summary>What if FocusCollie closes something my PC needs?</summary><p>FocusCollie leaves Windows and your antivirus alone, along with common graphics, sound and touchpad programs, but every PC is different. Open the Parent panel, go to <strong>Activity</strong> and choose <strong>Send a report</strong>, or do it from the phone app. You can read the list before you send it, and I will use it to put the problem right. In the meantime, find the program under <strong>Apps</strong> and choose <strong>Always allow</strong>.</p></details>
  <details><summary>What is learning mode?</summary><p>For up to 7 days on a new PC, FocusCollie watches which programs run and only closes the ones you have blocked or given times. Afterwards the <strong>Apps</strong> page in the Parent panel says, under <strong>Unsorted</strong>, what each program does and suggests whether to leave it open, set times or block it. You can change any of them before you accept. Homework mode works during those days too, and closes programs FocusCollie doesn’t recognise as well, but leaves open the ones it knows your PC needs. You can end learning early from the <strong>Now</strong> page, or start it again under <strong>Rules for apps</strong> on the <strong>Apps</strong> page, and both need your PIN.</p></details>
  <details><summary>Can I limit how long my child plays each day?</summary><p>Yes. Open the Parent panel, go to <strong>Group times</strong> and choose a group such as Games. You can set the times it is allowed and a daily limit, with a different one at weekends if you like. Choose a ready-made time or type your own. The limit is shared by all the apps in that group.</p></details>
  <details><summary>Can homework mode start by itself?</summary><p>Yes. Open the Parent panel, go to <strong>Homework</strong>, paint the times you want on the week chart, switch them on and choose <strong>Save changes</strong>. The same page lists everything that works during homework, and you can add or remove apps, websites and groups there. You can still start or end homework mode yourself at any time.</p></details>
  <details><summary>Which browsers does FocusCollie work with?</summary><p>Website rules work in Chrome, Edge, Brave and Firefox. Firefox stays blocked until you allow it on the Apps page, so that an update never opens it by itself, and it needs to be version 140 or later. Other browsers such as Opera are blocked unless you allow them, because the rules can’t reach the sites inside them. You can turn that off under <strong>Rules for websites</strong> on the Websites page.</p></details>
  <details><summary>Can FocusCollie block porn and gambling sites?</summary><p>Yes. The <strong>Websites</strong> page has ready-made groups with hundreds of thousands of sites in them, and porn, gambling, dating, violence, piracy and VPN sites start out blocked. They stay blocked in free time too. No list has every site, so the safest choice for younger children is to keep unsorted websites blocked. The lists come from the <a href="https://www.ipfire.org/dbl/">IPFire Domain Blocklist</a> (CC BY-SA 4.0).</p></details>
  <details><summary>Why do websites stop opening in every browser?</summary><p>If FocusCollie has been damaged or partly deleted, Chrome, Edge, Brave and Firefox may wait for it and open nothing. Run <strong>FocusCollie Setup</strong> again to repair it, or use Setup to remove it properly. Your settings are kept.</p></details>
  <details><summary>Can my child get round FocusCollie with a VPN?</summary><p>No, a VPN makes no difference to which apps are allowed, because FocusCollie checks the apps on the PC itself. You can also block the VPN app if you would rather it wasn’t used.</p></details>
  <details><summary>Does FocusCollie work without the internet?</summary><p>Yes. The rules are kept on the PC, so blocking carries on as normal. You only need the internet for updates, for sorting new Store apps and for PIN reset emails.</p></details>
  <details><summary>Why does Windows say “Windows protected your PC”?</summary>{SIGNED_HELP}</details>
  <div class="stuck">{I_MAIL}<div><h2>Still stuck?</h2><p>Send me a message and I will do my best to help.</p></div><a class="btn btn-primary" href="/contact.html">Contact me</a></div>
</div></section>
'''

CONTACT = '''
<div class="page-head"><div class="wrap"><h1>Contact me</h1><p>If you have a question, a problem or an idea, please send me a message and I will reply by email.</p></div></div>
<section><div class="wrap narrow">
    <form id="contact-form" action="/api/contact.php" method="post">
      <div class="field"><label for="name">Name (optional)</label><input id="name" name="name" maxlength="100" autocomplete="name"></div>
      <div class="field"><label for="email">Your email</label><input id="email" name="email" type="email" required maxlength="200" autocomplete="email" placeholder="you@example.com" aria-describedby="email-hint"><p class="hint" id="email-hint">I will only use this to reply to you.</p></div>
      <div class="field"><label for="topic">What is it about?</label><select id="topic" name="topic"><option value="help">Help with FocusCollie</option><option value="idea">An idea</option><option value="other">Something else</option></select></div>
      <div class="field"><label for="message">Your message</label><textarea id="message" name="message" required maxlength="5000" rows="7"></textarea></div>
      <input type="hidden" name="v" id="app-version">
      <div class="hp" aria-hidden="true"><label for="website">Leave this empty</label><input id="website" name="website" tabindex="-1" autocomplete="off"></div>
      <button class="btn btn-primary btn-wide" type="submit">Send message</button>
      <p class="form-msg" role="status"></p>
    </form>
</div></section>
'''

COPYRIGHT = f'''
<div class="page-head"><div class="wrap"><h1>Copyright and licence</h1><p>© {YEARS} {OWNER}</p></div></div>
<section><div class="wrap prose">
  <h2>Who owns FocusCollie?</h2>
  <p>I do. I’m {OWNER}, and the copyright in FocusCollie, and in the words and design of this website, belongs to me. That said, I would like other families to get some use out of it, so I have made it open source.</p>
  <h2>Can I use, copy or change FocusCollie?</h2>
  <p>Yes, please do. FocusCollie is free software under the <a href="{REPO}/blob/main/LICENSE">GNU General Public License, version 3</a>, which is usually shortened to GPL-3.0. You can use it, give copies to other people and change it to suit yourself. The <a href="{REPO}">source code is on GitHub</a>, along with the files for this website.</p>
  <p>If you pass on a copy, or your own version of it, the licence asks you to keep the copyright notice and the licence with it. You also need to make your source code available under the same licence, so that the next person can do the same.</p>
  <p>As with most free software, FocusCollie comes without a warranty, and the licence explains what that means.</p>
  <h2>Which parts belong to other people?</h2>
  <p>The ready-made website groups use lists from the <a href="https://www.ipfire.org/dbl/">IPFire Domain Blocklist</a>, which is © the IPFire Team and shared under the <a href="https://creativecommons.org/licenses/by-sa/4.0/">CC BY-SA 4.0 licence</a>. FocusCollie also uses some smaller pieces made by other people, such as the <a href="{REPO}/tree/main/phone/vendor">lettering and the QR code reader in the parent app</a>, and each of those has a licence of its own.</p>
  <p>Windows, Chrome, iPhone, Android and the other product names on this website are trade marks of the companies that own them. I only mention them to explain what FocusCollie works with, and those companies have nothing to do with FocusCollie.</p>
  <h2>What if I have a question about copyright?</h2>
  <p>Please do <a href="/contact.html">send me a message</a>. If you think I have used something of yours without permission, I would like to know, so that I can put it right.</p>
</div></section>
'''

PAGES = [
    ("index.html", "FocusCollie: free parental control app for Windows", "FocusCollie is a free parental control app for Windows that keeps games closed while your child does their homework. You choose which apps they can use, and when.", HOME),
    ("how-it-works.html", "How FocusCollie limits apps and games on a Windows PC", "Sort the apps on your child’s PC into always allowed, set times or blocked. FocusCollie closes the ones that aren’t allowed at that time.", HOW),
    ("download.html", "Download FocusCollie, free for Windows 10 and 11", "Download FocusCollie free for Windows 10 and Windows 11, and see how to set it up on your child’s PC.", DOWNLOAD),
    ("parent-app.html", "The FocusCollie parent app for iPhone and Android", "The FocusCollie parent app lets you answer requests for more time from an iPhone or Android phone. It is free and optional.", PARENT),
    ("ideas.html", "Ideas for FocusCollie", "Suggest something that would make FocusCollie more useful for your family, and see what I am working on and what has been added so far.", IDEAS),
    ("donate.html", "Support FocusCollie", "FocusCollie is free and will stay free. If you would like to help with the hosting costs, you can make a donation.", DONATE),
    ("privacy.html", "FocusCollie and your privacy", "FocusCollie keeps your rules, apps list and activity on your own PC. See what does go over the internet, and why.", PRIVACY),
    ("contact.html", "Contact FocusCollie", "Send me a question, a problem or an idea about FocusCollie, and I will reply by email.", CONTACT),
    ("help.html", "FocusCollie help: PINs, browsers, limits and VPNs", "Help with a forgotten PIN, removing FocusCollie, administrator accounts, daily limits, VPNs and Windows warnings.", HELP),
    ("copyright.html", "FocusCollie copyright and licence", f"FocusCollie is © {OWNER}, and free to use, share and change under the GPL-3.0 licence. See what that means, and which parts belong to others.", COPYRIGHT),
]

if __name__ == "__main__":
    if DIST.exists(): shutil.rmtree(DIST)
    shutil.copytree(ROOT / "assets", DIST / "assets")
    shutil.copytree(ROOT / "static", DIST, dirs_exist_ok=True)
    made = []
    for f, t, d, b in PAGES:
        for lang in LANGUAGES:
            if lang != "en" and f in ONLY_ENGLISH: continue
            html = page(f, t, d, b, lang)
            (DIST / ("" if lang == "en" else lang)).mkdir(exist_ok=True)
            (DIST / ("" if lang == "en" else lang) / f).write_text(html if lang == "en" else translated(html, lang), encoding="utf-8")
            made.append(url(f, lang))
    (DIST / "robots.txt").write_text(f"User-agent: *\nAllow: /\n\nSitemap: {SITE}/sitemap.xml\n", encoding="utf-8")
    urls = "".join(f"  <url><loc>{u}</loc><lastmod>{UPDATED}</lastmod></url>\n" for u in made)
    (DIST / "sitemap.xml").write_text(f'<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n{urls}</urlset>\n', encoding="utf-8")
    print("Built", len(made), "pages into", DIST)
    # Both wordings about the signature must be there in every language, whichever is switched on.
    for lang in list(used): translated("<head></head><body>" + "".join(f"<div>{words}</div>" for pair in SIGNED_WORDS for words in pair) + "</body>", lang)
    wrong = {lang: list(dict.fromkeys(texts)) for lang, texts in missing.items()}
    for lang in used:
        file = ROOT / "words" / f"{lang}.json"
        words = json.loads(file.read_text(encoding="utf-8")) if file.exists() else {}
        # Left over, or with other tags or {0} than the English.
        wrong[lang] = wrong.get(lang, []) + [k for k, v in words.items() if k not in used[lang] or sorted(re.findall(r"<\d>|\{\d\}", k)) != sorted(re.findall(r"<\d>|\{\d\}", v))]
    for lang, texts in wrong.items():
        if texts: print(lang, "has", len(texts), "texts to put right")
    if "missing" in sys.argv: print(json.dumps(wrong, ensure_ascii=False, indent=1)); sys.exit(any(wrong.values()))
