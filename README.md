# FocusCollie

FocusCollie limits which apps and websites can be used on a Windows 10 or 11 PC, and when. A parent controls it
with a PIN at the PC, or from a phone web app (iPhone or Android). It's free, and your family's data stays on your PC.

FocusCollie is written and maintained by Mark Smeed, a parent in the UK.

**To install it, download it from [focuscollie.uk](https://focuscollie.uk/download.html).** The rest of this page is for
people who want to know how it works or build it themselves.

The program files, folders, services and code use the name FocusGuard, so that is what you will see in the paths below.

Every app and website is in one of three groups:

| Group | When it is allowed |
| --- | --- |
| Always | Always, and in homework mode unless a parent takes it out on the Homework page |
| Scheduled | Inside its time windows, e.g. weekdays 18:00 to 19:30 |
| Blocked | Only while a parent override is active |

Apps and sites that aren't on any list are **blocked by default**. The Parent panel can switch this to
**allow everything except what I block** (`defaultGroup` in the settings).

**Learning mode.** A fresh install learns about the PC for up to 7 days (`learning` in the settings). Apps the parent has
blocked or timed follow their rules, and apps on no list stay open. The **Apps** page, under **Unsorted**, says what each program
does (the `guide` part of `known-programs.json`) and suggests what to do with it; nothing changes until the parent
accepts. Blocking of unsorted apps never starts by itself. Once every unknown program has an answer, or after the 7 days,
FocusCollie tells the parent on the PC and on their phone that it is **ready to start blocking**, and reminds them every 3
days. They can also let the days run. Programs nobody could say anything about stay open until a parent decides. A parent can skip learning in Setup, or end it at any time with the PIN. Either way the running
programs are checked first, and ones FocusCollie doesn't know stay open until they are sorted.

**Unknown programs.** If the parent says yes in Setup, the PC sends the names of programs it doesn't know to
`server/api/programs.php` within minutes: name, maker, version, kind of folder, file fingerprint, product name, original file name, folder names and what opens it, one program at a
time, with nothing that says whose PC it is. A name nobody has looked up starts a Claude scheduled task (`server/api/lookups.php`,
with limits), which finds out what the program does and hands its answers to `server/api/lookup.php`. PCs collect them from
`server/api/answers.php`. They are signed with a key that is only good for descriptions, and never leave a program open.
`php server/lookup-test.php` checks this. Without a settings file on the server nothing is looked up by itself.

**Unknown websites.** A question of its own in Setup and Settings. If the parent says yes, the PC sends the name of a website that is on
no list, such as example.com, to `server/api/sites.php`, one at a time and at most 30 a day. School, NHS and government websites, home network
addresses, personal pages and names that hold the name of an account on the PC are never sent. The server asks Cloudflare's family filter at once, and
the same scheduled task looks up the rest (`server/api/site-lookups.php`, only once the empty file `fg-programs/sites-on` is there). It then deletes the name and keeps a code and
one word from a fixed list. PCs collect those from `server/api/site-answers.php`, signed. An answer can close a website or ask the parent about it, never open one.
`php server/sites-test.php` checks the server's part.

Parent overrides, all with an end time:

- **Free time:** everything is allowed.
- **Homework mode:** only always-allowed apps work, even inside scheduled windows, plus any app group the parent has ticked on the Homework page (its time still counts towards its daily limit, but doesn't close it until homework mode ends). An always-allowed group without the tick is closed in homework mode. The Homework page sets this for single apps and websites too, and the times homework mode runs by itself each week.
- **Unlock one item:** one app or site (or everything unlisted) is allowed.

## Status

FocusCollie is new and being tested by families. Releases come from the `stage-1-pc-blocker` branch, and `main` holds
the latest release.

## How it works

- `FocusGuard.Service.exe` runs as two Windows services under the SYSTEM account:
  - **FocusGuard** (enforcer) checks every program in a signed-in user's session once a second and closes
    ones the rules don't allow right now. Running programs are re-checked, so a game closes when its time ends.
  - **FocusGuardGuard** only watches the enforcer. Each service restarts the other within about 3 seconds
    if it stops, and re-creates it if it is deleted.
- With `-Harden`, the services lock their own permissions so administrators can't stop or delete them from
  Services, Task Manager or `sc`. An administrator who takes ownership of the services can still get round
  this, but the phone is told if the PC goes quiet.
- `FocusGuard.Tray.exe` shows the current mode, pops up a message when something is closed, lets the child
  **Ask for more time**, and opens the **Parent** panel. Every parent action is checked against the PIN
  inside the service, with a 5 minute lockout after 5 wrong PINs.
- Windows itself (anything under `C:\Windows`), Microsoft Defender and FocusCollie are never closed.
- Apps that aren't always allowed are stopped from starting with the PC, using the same switches as Task Manager's Startup
  page (`StartupApproved`, and the Store's own for Store apps). How each one was is noted and put back when the app is
  allowed, the setting is turned off, or FocusCollie is removed. Scheduled tasks aren't covered: those apps still open and
  are closed. Entries shared by every account are turned back on while only a parent is using the PC.

## Website rules

Website rules are off until a parent turns them on from the **Websites** page. While they are on:

- The service writes `URLBlocklist` and `URLAllowlist` policies for Chrome, Edge and Brave under
  `HKLM\SOFTWARE\Policies` and checks them every second. The browser refuses blocked pages itself, so a VPN or
  another DNS server makes no difference. FocusCollie owns those two lists: anything already in them is replaced.
- Sites on no list are blocked, or allowed if the parent chooses (`siteDefaultGroup`, separate from apps). Well-known
  proxy sites stay blocked either way. The most specific name wins, so `sites.google.com` can be blocked while
  `google.com` is allowed.
- Policies don't touch pages that are already open. The tray reads the address bar through Windows' accessibility
  features, shows the usual countdown, then reloads the tab so the browser blocks it. If a page resists, it closes the
  tab, then the window, then the browser. The service restarts the tray if it is closed.
- Firefox only reads its own block list when it starts, so it can't follow set times. Instead FocusCollie puts its own
  extension into it (`extension/firefox`, installed and locked by Firefox's policies), which asks about every page before it
  opens and says which are open. The questions go to `FocusGuard.Service.exe`, started by Firefox, and from there to the
  service (`FirefoxLink`). Without an answer nothing opens, and a Firefox in which the extension isn't working is closed after
  half a minute. Safe search is done by changing the search address. This needs Firefox 140 or later, and an extension signed
  by Mozilla: run `tools/pack-firefox.sh`, have the file signed as an add-on that isn't listed, and save it as
  `extension/firefox-signed/firefox.xpi`. In a build without that file, Firefox counts as one of the other browsers.
- Other browsers (Opera, ...) are blocked unless a parent has listed them, and so is Firefox, so that an update never opens it by itself. That has a switch of its own on the
  Websites page (`otherBrowsersBlocked`, on to start with), which works with website rules off too.
- "School and homework" is a ready-made group of about 270 websites that schools set work on, allowed unless a parent changes
  it. The list is `src/FocusGuard.Core/school-sites.json`; newer copies come signed from focusguard.uk, so a missing site
  doesn't need a new version (raise its "version", then `tools/sign-list.sh`). Sign-in checks those sites use stay allowed.
- Safe search is a switch on the Websites page, on to start with, and works while website rules are on, in free time too.
  Google, YouTube and Bing in Edge have a browser setting for it. Bing elsewhere and DuckDuckGo are connected to their own
  safe addresses. Most other search engines (`SafeSearch.NotCovered`) are blocked while it's on, unless a parent has listed them.
- A switch on the Websites page blocks the browsers' own games, including the dinosaur Chrome shows with no internet
  (`AllowDinosaurEasterEgg`, and `AllowSurfGame` in Edge). Off to start with, and separate from the website rules. The
  browsers read it when they start.
- The policies apply to the whole PC, so they are taken out while someone the rules don't cover is signed in.
- Site names (never pages) opened by the child are kept in `seen-sites.json` for 30 days, for the parent to sort.
- Every account signing in to Windows and out, and locking and unlocking its screen, is noted on the Activity page
  (`SignInService`). Sleep is only noted when it locks the screen. `signed-in.json` holds who was signed in at the last look, so a
  restart isn't taken for signing in again.
- Websites visited, with when and roughly how long they were showing, are kept in `site-visits.jsonl` for 30 days, for the
  parent to read on the Activity page. Names only, never pages, and never sent with a report. A parent can also have the words
  searched for on Google, Bing and YouTube kept (off to start with); nothing else in an address ever is. On unless a parent
  turns it off; the child's menu by the clock says when it's on. Private windows are included, because the browser's own
  address bar is read. Firefox's come from the extension. Other browsers can't be seen, and are blocked to start with.
- Ready-made groups (porn, gambling, dating, violence, piracy, VPNs, games, video and music, social media) cover sites a
  parent hasn't listed. Each PC downloads the lists once a day from the [IPFire Domain Blocklist](https://www.ipfire.org/dbl/)
  (CC BY-SA 4.0). There are far too many sites for the browsers' own lists, so when sites on no list are allowed the
  browsers get a proxy script (`ProxySettings`) that sends likely matches to a checker inside the service. It passes
  allowed sites straight through, still encrypted, and refuses the rest. The names of sites opened only go to a parent's connected phone, encrypted.
  A proxy the PC already uses is skipped while the script is on. The browsers wait for FocusCollie rather than go without
  the check, so if it is broken, run Setup again or uninstall it to get them working.

Known limits: browsers built into other apps (such as Steam's), and what an allowed page shows inside itself without
opening a new page. An administrator who removes FocusCollie's services by force also stops the website rules.

## Account hours

A parent can set when the child's account can be used, on the Parent panel's **Account hours** page. It is off until then, and works only while blocking is on.

- Outside those times, the session of every account FocusCollie limits is disconnected, which shows Windows' sign-in screen. Nobody is
  signed out, so open programs and unsaved work stay as they were. Parents' own accounts aren't affected and can sign in as usual.
- The child is warned 10 minutes and 1 minute before, and can ask for more time. As with apps, the time left also shows in a bar
  in the bottom right corner, over a full-screen game. A game that has the screen to itself can hide it, so then it is spoken too. If the time ends without notice (a parent ends free
  time early, say), there is a minute to save first.
- After signing in outside the hours, a screen with a clock and the next opening time covers everything for a minute, then it locks
  again. A parent can press **Parent is here** there and type the PIN to allow more time, or allow it from a phone. After three of these in half an hour parents' phones are told, and it locks at once except for
  half a minute every five minutes, so a parent can still get in.
- If every account on the PC is limited, the Parent panel says so and asks before account hours are turned on.
- If Windows can't lock the session, apps that aren't always allowed are closed in it instead.
- Free time also opens the account. Unlocking one app doesn't.

### Locking it now, and turning off the PIN

- **Lock the PC now** in the phone app locks the same accounts at once, with no notice, until a parent unlocks them. It needs no
  account hours, and holds while blocking is off and after a restart. Signing in again gives the same covered screen, where the PIN unlocks it.
- **Turn off the PC PIN** in the phone app stops the PC taking the parent PIN, for when a child is trying to guess it. The PIN isn't even
  checked, so guesses say nothing. Only a phone can turn it off or back on. For a parent without their phone, **Forgot PIN** still
  works, and a new PIN set that way turns it back on. So does disconnecting the last phone.

## Website limits and rewards

On the Parent panel's **Website limits** page a parent gives a website its own daily time, such as an hour of YouTube, with a different one at weekends.
It counts as well as the website's other rules. When it's used up the website closes until the next day, and the child can ask for more.

On the **Rewards** page, time spent on the websites a parent chooses, such as GO 4 Schools, earns extra time in one app group. Only the time is
counted, while the page is in front and in use: nothing is read from the website. There is a most for each day, and a parent says yes to each reward
unless they choose otherwise. The child starts the time from their own page, that day or the next, and homework mode still comes first.
Both need the website rules to be on.

## The child's day and holidays

Clicking the shield icon opens a page with the child's day: the mode, the time left in each group, what changes next, and what a parent can see.
It needs no PIN, so it never names blocked or unsorted apps. **Ask for more time** and **Parent sign-in** are on it.

On the Parent panel's **Holidays** page a parent can add school holidays or a single day off. On those days Saturday's times and limits
apply, Account hours included, and homework mode doesn't start by itself. Blocked apps and websites stay blocked, and the usual rules come back afterwards.

## Install from a build

Most people should use **FocusGuard-Setup.exe** from [focuscollie.uk](https://focuscollie.uk/download.html). To try a
build instead:

1. Download the `FocusGuard` artifact from the latest successful **Build** run in the Actions tab and unzip it.
2. Double-click **Install.cmd** and say yes to the administrator prompt. It asks which Windows account to apply
   to and for a parent PIN, then installs. Blocking starts off, so nothing is closed yet.
3. Let your child use the PC as normal for a day or two, then click the shield icon in the taskbar, press
   **Parent sign-in**, sort the apps it has seen, and turn blocking on.

Advanced: `install.ps1` can be run directly from an administrator PowerShell, e.g.
`.\install.ps1 -Pin 4821 -EnforceUser Sam -StartEnabled -Harden`. `-Harden` stops even administrators from
stopping the services; leave it out until you're happy everything works.

To update, double-click **Install.cmd** from the new build and enter your PIN. It swaps the files in place and keeps
your settings and apps list. To remove it, double-click **Uninstall.cmd** and enter your PIN.

### If it is removed without the PIN

A scheduled task, **FocusGuard Startup Check**, runs when Windows starts and every five minutes. If FocusCollie's services or
program files were removed or turned off without the parent PIN, it puts them back with the same settings and tells the
parent. It runs from a second copy of the program in `C:\Program Files\FocusGuard Recovery` (about 170 MB), which the service
keeps up to date and locked.

Removing FocusCollie with the PIN removes the task and that folder too. If an older uninstaller leaves them behind, the
startup check sees that the PIN was used and removes itself within a few minutes; the last few files go at the next restart.

## Settings

Settings live in `C:\ProgramData\FocusGuard\config.json`. Change them in the Parent panel or the phone
app: the FocusCollie service is the only thing allowed to read or change the files in this folder, and it undoes changes
made to the settings from outside, noting them on the Activity page. It keeps two more copies in the registry, with the
connected phones, so deleting the files loses neither the settings nor the PIN. For reference, a rule looks like this:

```json
{
  "id": "minecraft",
  "name": "Minecraft",
  "kind": "App",
  "group": "Scheduled",
  "exeNames": ["Minecraft.Windows.exe", "MinecraftLauncher.exe"],
  "pathContains": ["\\.minecraft\\"],
  "publishers": [],
  "domains": [],
  "schedule": [
    { "days": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"], "start": "18:00:00", "end": "19:30:00" }
  ]
}
```

An app matches a rule by program file name, by part of its folder path, or by the publisher on its code
signature. Rules are checked in order and the first match wins. Window ends at or before the start run past
midnight.

To find a program's file name, open Task Manager, right-click it and choose **Open file location**.

## Phone app

In the Parent panel, open **Phones**, press **Connect a phone** and scan the code. The phone app (`phone/`) is a web page at
`https://focusguard.uk/app/` that can be added to the Home Screen on iPhone (iOS 16.4 or later for alerts) and Android. The PC and
the phone talk through `server/api/relay.php`, which can't read their messages. [docs/phone-link.md](docs/phone-link.md) explains how
it works. Connecting a phone includes choosing a PIN for the app on that phone, which Face ID or a fingerprint can stand in for.

Commands arrive in about a second through `cloudflare/worker.js`, which is optional ([cloudflare/README.md](cloudflare/README.md)).

To put it on a server: copy `phone/` to `public_html/app` (`sw.js` last: phones only fetch the other files again when it changes, so give `CACHE` in it a new number each time), `server/api/relay.php` to `public_html/api/`, make a MySQL database, and run
`server/relay-setup.php` once with PHP 8.1 or later. Run `php public_html/api/relay.php watch` every 5 minutes with cron, for
the alert when a PC goes quiet. `server/relay-test.php` checks the relay against an empty test database, and
`tools/FakePc` runs the service's phone code without Windows, so the app can be tried in a browser.

## Counting users and downloads

`server/stats.php` is a private page for whoever runs the server. It shows roughly how many homes use FocusCollie, how often Setup
is downloaded and how many PCs have a phone connected. It counts from the hosting's own access logs and saves only a total for each
day. The top of the file says how to put it on a server, and `php server/stats-test.php` checks it.

## Build

Needs the .NET 8 SDK. `dotnet test` runs the rule engine tests on any OS; the service and tray build for
Windows (`win-x64`). GitHub Actions builds, tests and packages everything on each push.

## Automatic updates

From version 0.2.0 the FocusCollie service checks `https://focusguard.uk/updates/latest.json` about 3 minutes
after it starts and then every 6 hours (or straight away with **Check for updates** in the Parent panel; **Check lists now** there looks for newer lists only).
If a newer version is listed it downloads the zip, checks it, and installs it, keeping all settings:

- `latest.json` must be signed (`latest.json.sig`, ECDSA P-256) with the release key whose public half is
  built into `Updates.PublicKey`. A feed with a bad signature is ignored.
- The zip must match the size and SHA-256 in the signed feed.
- The new version installs itself (`FocusGuard.Service.exe apply-update`): it pauses the watchdogs, stops the
  tray icons and both services, backs up `C:\Program Files\FocusGuard` to `C:\ProgramData\FocusGuard\updates\backup`,
  copies the new files in and starts everything again. If the new version doesn't stay running, the backup is put back.
  A log is kept at `C:\ProgramData\FocusGuard\updates\update.log`.
- Automatic updates are on by default (`autoUpdate` in the settings).
- A parent can also ask for the check from their phone, under Settings.

### Beta versions

With **Get beta versions** on (About page, off by default, needs the PIN) a PC also looks at `updates/beta.json` every 5 minutes.
It is signed and checked in the same way, and says `"channel": "beta"`. Each feed refuses the other's kind of version.

- The PC installs whichever of the two is higher. A beta has a fourth number above the last full version (`0.9.6.1`), so
  the next full version (`0.9.7`) replaces it.
- Turning the switch off never goes back a version. The PC keeps the beta until a higher full version is out.
- A beta that doesn't work out never holds back the full version. One that can't be fetched is tried again after an hour. One that
  didn't install, or whose zip doesn't match its feed, waits for a new beta or for a parent to press **Check for updates**.
- `tools/make-release.sh --beta` makes one. Upload the zip, then `beta.json.sig`, then `beta.json`. When the full version is out,
  delete `beta.json` first, then its `.sig` and the zip, so that no PC is sent to a missing zip.
- Never give a beta number out twice, even if its upload was broken. A PC with part of the old zip would join it to the new one and then leave that beta alone.
- **Never upload a beta's feed as `latest.json`.** Version 0.9.5 and older don't look at `channel`, so every family on them would get it.

### Publishing a release

1. Bump `<Version>` in `Directory.Build.props`.
2. `tools/make-release.sh <signing-key.pem> "What changed"` builds `out/release/` with the zip, `latest.json` and `latest.json.sig`.
   To sign it for Windows as well, use its `--step` option and run `tools/sign-windows.ps1` on the PC with the certificate
   between the steps. The top of `make-release.sh` says how. FocusCollie's own signature on Setup is always made first.
3. Upload those three files to `public_html/updates/` on the focusguard.uk hosting.

The private signing key is not in this repository. Anyone holding it can push software to the PCs, so keep it private.

## Setup wizard

`FocusGuard-Setup-<version>.exe` (built by `tools/make-release.sh`) is the normal way to install. It's a small
.NET Framework 4.8 program (built into Windows 10 and 11) with the app's zip inside. It asks for administrator rights, then:

- **New PC:** which account is the child's, a parent PIN, whether to learn about the PC for 7 days or start blocking now, and whether to send
  the names of unknown programs, and of unknown websites (yes or no to each, with neither chosen).
- **Settings kept from before:** the old PIN, then reinstalls with those settings.
- **Already installed:** update in place (PIN), or remove it, with the choice to keep settings.

It also adds FocusCollie to Settings > Apps, so it can be removed from there. `Install.cmd` still works as a fallback.
