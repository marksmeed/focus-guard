# Phone link: pairing, encryption and the relay

A parent's phone controls FocusGuard through `https://focusguard.uk`. Rules, the PIN and the list of apps stay on the
PC. The website passes sealed messages along and can't read them.

```
phone web app  <--- https --->  /api/relay.php  <--- https --->  FocusGuard service (PC)
      \____________ AES-256-GCM, keys known only to the two ends ____________/
```

## Pairing

1. A parent opens **Phones** in the Parent panel (PIN needed) and presses **Connect a phone**, or presses
   **Add another parent's phone** on a phone that is already connected, which asks for the phone PIN first.
2. The PC makes a fresh P-256 ECDH key and a random 16-byte secret, both held in memory for 15 minutes. It shows a QR code:

   `https://focusguard.uk/app/#1.<pcId>.<secret>.<pcPublicKey>.<pcName>`

   Each part is base64url. Everything after `#` stays in the browser: it is never sent to the website.
3. The PC registers the offer with the relay under `pairId = HKDF(secret, "focusguard/pair-id/v1")`, so the relay can
   check that the offer exists without learning the secret.
4. The phone makes its own ECDH key, seals `{pub, name, tokenHash}` with `HKDF(secret, "focusguard/pair/v1")` and sends it.
   An offer works once.
5. Both ends work out two keys from the ECDH result, with the secret as the HKDF salt:
   - `up` (phone to PC): info `focusguard/up/v1|pcId|phoneId`
   - `down` (PC to phone): info `focusguard/down/v1|pcId|phoneId`

The public key in the QR code and the seal made with the secret stop the relay from putting itself in the middle.
Both ECDH private keys are thrown away once the keys are made.

On iPhone, a Home Screen app can't see what was saved in Safari. The page therefore asks the parent to add it to the Home
Screen first. The icon it makes opens with the scanned code (`phone/manifest.js`), so one scan is enough. The code stays
after the `#`, works once and runs out as usual, and the app ignores it once it has been used. If iPhone doesn't carry it
over, the app asks for a scan.

The code ends with the PC's name, which the page suggests for the icon. The parent can change it and pick a colour. iPhone
fixes both when the icon is added, so the page loads again with them before it says how to add it. PCs before 0.7.8 send no
name.

## Sealed messages

`base64url(nonce[12] || AES-256-GCM ciphertext || tag[16])`, with a random nonce. The associated data ties a message to its place:

| Message | Associated data |
| --- | --- |
| Pairing | `pair\|pcId\|phoneId` |
| Phone to PC | `up\|pcId\|phoneId` |
| PC to phone | `down\|pcId\|phoneId\|<slot>` |

- **Phone to PC** messages hold `n`, a number that always rises (the phone's clock in milliseconds, corrected to the relay's, or the last `n` + 1).
  The PC saves the highest `n` it has accepted and ignores anything not above it, so a message can't be repeated.
  It also refuses messages whose `n` is more than 10 minutes from the relay's clock, so an old "allow 30 minutes" does
  nothing. Only rules from another PC can wait for longer (see One set of rules). The relay's clock is used because the child can change the PC's.
- **PC to phone** messages are snapshots, one per slot (`now`, `apps`, `activity`, `sites`, `rules` with the times and limits, and `report` or `preview` when one was asked for). A newer one replaces the older one.
  Each holds `v`, the relay's time in milliseconds, which only rises, and the phone ignores an older one. Results of recent commands travel in `now`.

## What the relay stores

| Stored | For how long |
| --- | --- |
| Random id and token hash for each PC and phone, and when each last connected | Until removed, or a year unused |
| The latest sealed snapshots | Until replaced |
| Sealed messages waiting for the PC | 10 minutes, or up to 14 days for rules from another PC |
| Where to send each phone an alert if its PC goes quiet, and that alert, sealed for the phone | Until replaced, or alerts or blocking are turned off |
| The same for a PC that said goodbye and isn't heard from for two days | The same, or this alert is turned off |
| Hashed connection address, for rate limits | About an hour |

It holds no names, email addresses, PINs, rules, app lists or website names.

## Alerts

The phone sends its push subscription to the PC in a sealed message. The PC encrypts each alert for that phone (RFC 8291) and
gives it to the relay, which signs it with the website's VAPID key and passes it to Apple, Google, Mozilla or Microsoft.
The child decides when to ask, so there is at most one alert per app every 5 minutes, and 6 in 10 minutes. Apps asked for in one go (when several open together) share one alert. Neither the relay nor the push service can read the alert, and the relay doesn't store it or where it goes, except as below.

News about FocusGuard itself (`Alert` and `Protected` in Activity) goes out as it happens. The same words aren't sent to a phone again for 6 hours after it was told,
except where every time counts, such as Forgot PIN and wrong PINs. Activity still lists each one. Apps that couldn't be closed share one alert.
The PC sends `activity` just before such an alert. The phone keeps the alerts it is sent for 7 days, at most 50 (`sw.js`), so tapping one shows its words at the top of Activity.

Something in `activity` that was closed, or couldn't be, carries `rule`: what to send with `startOverride` to allow it. It is worked out when the list
is sent (`ClosedItems`), because the app may have been sorted since, or its rule deleted. `ruleName` is what that
allows, when it isn't the name on the line: a rule can cover more than what was closed. `open` says that it is always allowed by now, and `unsure` that no single
rule would open it, so the parent picks. Outside the account hours it is `*pc*`, because only more time on the account helps then. The app opens a
menu from such a line, and from an alert about an app that couldn't be closed, with how long to allow it. One alert about several apps has a tick for each,
and none is ticked beforehand. PCs before 0.9.9 only send the name, so the app looks for the one app or website with that name, and shows the whole list
when it can't be certain.
"Not heard from" alerts are listed there too, because the PC couldn't note them itself.

### What FocusGuard changed by itself

When FocusGuard sorts an app, uses a newer list or updates itself, each phone gets one notification that covers all the changes no parent has looked at.
It is sent at most once a day, between 9:00 and 20:00, once there has been no other change for 10 minutes. When it was sent is kept with the phone (`changesToldAt`),
so a restart doesn't send it again, and it doesn't count towards the limit on requests. Each phone can turn it off (`setChangeAlerts`).
`now` holds how many changes nobody has looked at (`changes`). Looking at them on any phone (`changesSeen`) or on the PC clears that everywhere.

### The weekly summary

On Sunday from 18:00 each phone gets one alert about the week (Monday to Sunday): time in each app group, how many apps and websites were closed, and requests.
If the PC is off then, it goes out when it is next on, from Monday to Wednesday between 9:00 and 21:00. Which week a phone was told about is kept with the phone
(`weekTold`), so a restart doesn't send it again. Each phone can turn it off (`setWeekAlerts`). Nothing is sent for a week in which nothing happened, or while blocking is off.

`now` holds `weeks`: this week so far and the last one, for the Week screen. It gives the names of the apps closed most often, but only counts websites.
Time in a group is kept on the PC for 14 days (`openTime` in state.json). It counts whatever allowed it, free time too, so it can be more than the time that goes towards the daily limit.
It isn't in the status that the child's own page gets.

### When the PC goes quiet

The PC can't send an alert about itself once it has stopped, so it leaves one at the relay beforehand, sealed for each phone that takes alerts.
`php relay.php watch`, run every 5 minutes, sends it when a PC hasn't asked for anything for 15 minutes. The PC says goodbye (`pc.bye`) when Windows
sleeps or shuts down and when FocusGuard is being removed with the PIN, and then nothing is sent. Its next contact cancels the goodbye.
The PC says it as soon as Windows is asked to turn off, while the network still works (Windows' log says so, or the icon by the clock
when its account is being closed), and again when Windows suspends or stops its services.
A laptop can stay half awake with its lid shut. Contact it makes with the screen still off is marked `asleep` and leaves the goodbye standing.

- A power cut or lost internet connection looks the same as FocusGuard being stopped, so the alert says so.
- One alert for each time it goes quiet, and at most one an hour. None while blocking is off.
- The push service keeps it for 24 hours for a phone that is off. If it refuses the alert, the relay tries again an hour later.
- A PC that said goodbye and then isn't heard from for two days gets another alert (`pc.away`), once for each time away. It says that all is well if the
  PC has only been off. Each phone can turn it off, for holidays (`setAwayAlerts`). Removing FocusGuard with the PIN takes it away.
- If the relay itself hasn't been running for the last 15 minutes, it waits, because then every PC looks quiet.

### When an alert can't be sent

Warnings (Activity's "alert" and "protected" entries) wait in the phone link's file until they have been sent, for a week at most and up to 20 for each phone,
so a restart doesn't lose them. One sent more than 10 minutes late starts with its time, and more than three late ones share one alert.
Requests for time still go within 30 minutes or not at all.

When the relay can be reached again after at least 15 minutes in which Windows said the PC was online, the PC tells the parent from when to when it was cut off.
An answer from the relay, even an error, doesn't count as being cut off, and neither does time asleep.

The main service normally sends everything. If it can't start, the guard service sends one alert about that itself (`BackupAlert`), or says from when to when it was if it could only get through afterwards. It only reads the list of phones.

### How FocusGuard checks itself

Every 10 minutes the main service starts and closes a copy of its own program that does nothing, replaces a test file in its own folder, and looks whether the guard
service, the icon by the clock and the website rules are in place and whether focusguard.uk could be reached. `now` holds the result as `check`, and a phone can ask
for another check (`checkSelfNow`). The child's page doesn't get it. A thing that fails twice in a row is told as an alert.

When something is refused, FocusGuard looks in the last 5 minutes of Windows' logs for Microsoft Defender or an app rule that stopped it, and after being cut off for a
firewall rule against it from the last week, and says so in the alert.
Otherwise the alert names the antivirus on the PC. None of this is in reports.

## How often the PC connects

The PC keeps one connection open to a small Cloudflare Worker (`cloudflare/worker.js`), and so does the phone app while it is on
screen. When something is waiting, `relay.php` has the Worker send the word `check` down it, and the PC or phone then collects its sealed
messages from the relay. A command normally arrives in about a second, and nobody has to keep asking.

- The relay hands out the address, signed with a secret it shares with the Worker, and good for an hour. The PC and phone ids are hashed in it.
  Cloudflare sees that hash, the connection's internet address and when it was used. It never gets a message, sealed or not.
- Both ends ping, so a connection that was cut is noticed within about two minutes. The PC also drops it after the computer has been asleep.
- The PC still asks by itself every 5 minutes, or every 15 seconds while a phone has the app open or a code is showing. The app asks every 30 seconds.

- If a nudge fails, the relay tells PCs to go back to the ordinary times below until one works again (or 10 minutes pass), and
  doesn't try another for a minute. Cloudflare's free plan has a daily limit that anyone could use up, so this has to work without it.

Without that connection (it isn't set up, is blocked, or Cloudflare is down) everything still works, more slowly. The relay tells the PC to
ask every 2 seconds while a code is showing, every 3 while a phone has the app open, otherwise every 30 (`IDLE_SECONDS`). The app asks
every 10 seconds, or 1.5 while it waits for an answer.

The app stops when it is locked or out of sight. A request from the child is sent straight away.
A PC with no phone connected and no code showing never contacts the relay or Cloudflare.

## Pictures of websites

When a child asks for one website, the phone app can ask the PC for a picture of its front page (`previewSite`). FocusGuard on the PC
opens the page in a hidden browser with nothing saved in it, takes a picture of at most 100 KB, and sends it sealed in the `preview` slot. The PC
takes it away again after two minutes. The relay can't see the picture or which website it is. A website FocusGuard doesn't know is blurred until the
parent taps it, and one that is known to be for adults has no picture.

## What a phone can do

The same things as the Parent panel, through the same code in the service, without the PIN: start or end free time, homework
mode and unlocks, allow more time on the account (an unlock with the rule `*pc*`), or on a whole group (`group:` and its id), lock the limited accounts until a parent unlocks them (`setParentLock`), stop the PC taking the parent PIN (`setPinAtPc`, which only a phone can send), answer requests, move apps between groups, turn blocking on or off, choose what happens to unlisted apps, turn
website rules on or off, answer "Allow it?" about a website that was looked up, move websites and ready-made groups between groups, add or remove a website, choose what happens to unlisted
websites, set a limit for one website (`setSiteLimit`, `removeSiteLimit`), choose what works during homework (`setHomeworkItem`), sort new apps by themselves or not (`setAutoSort`), set a new PIN, and add or remove phones. A phone can be removed from the Parent panel or from another phone, and its keys are deleted
from the PC at once. If the relay no longer knows a phone (it was disconnected on the phone itself), the PC forgets it too.
If the relay loses all its data, the PC registers again and puts its phones back.

Connecting or removing a phone, changing the PIN, turning blocking or website rules on or off and changing what happens to unlisted apps or websites are all noted in Activity, and the other connected
phones get an alert. Smaller changes made from a phone (moving an app or website, taking a website off the list, ending extra time) are noted
in Activity too, with the phone's name.

A phone can also ask for the report of closed programs (`makeReport`), which the PC makes in the background and sends as the `report` snapshot.
`sendReport` names the report the parent read, and the PC sends exactly that text to focusguard.uk. It is taken back after sending, or after 30 minutes.

Entries in `activity` that can be undone carry `undo`, the id to send back with `undoChange`. It takes an app out of the group FocusGuard put it in, and
FocusGuard doesn't sort that app again. The app asks for the phone PIN first, because it can let an app work that was limited.

Requests made in one go carry exactly the same time (`at`). The app shows them as one card with a tick for each, and answers them with
one message (`rules`, and `notRules` for the ones left out). Older PCs never send two with the same time, so they aren't affected.

### Times and limits

The Times page (`phone/times.js`) sets when each group can be used and for how long, homework times, rewards, holidays, when the PC can be used, and limits for one
website. Settings has safe search, AI answers, the browsers' own games and the warning before closing.

- They use the same message as rules from another PC: `useRules`, with only the parts that changed. A PC that shares no rules takes it without a `set`.
- Each part goes with the fingerprint of what the phone showed (`saw`). If it was changed at the PC meanwhile, the PC changes nothing and the parent looks again.
- On PCs that share rules, the others get the change too if that part was the same there. One that was different already is left alone, and the parent is asked about it as usual.
- It isn't kept for a PC that is off, unless it shares rules.
- `settings` in `now` says that a PC can do this. For an older one the page says that it needs an update first.
- Saving times needs the phone PIN, unless it was typed in the last 5 minutes. News from the PC doesn't redraw a page with something unsaved on it.

### Forgot PIN

On a PC with neither a phone nor an authenticator app, the 6-digit code emailed to the parent is enough to set a new PIN. Someone at home may be able to
open that email, so otherwise a second step is needed as well. Any one of these will do:

- **Allow it on a phone.** After the right code, the new PIN waits, as a hash in memory, for up to 15 minutes. The snapshot has it as `pinAsk`, and the phones
  are alerted. `allowPinReset` carries that id in `ask`, so it can't allow a different PIN. The app always asks for the phone PIN first, even if it was typed a moment ago.
  `cancelPinReset` turns it down. Only a phone can allow it: the PC's own command isn't accepted.
- **A code from an authenticator app** (RFC 6238), if one was set up in Settings. A wrong one counts as one of the five tries for that emailed code.
- **A 24 hour wait**, for a parent who can use neither. The parent is emailed and the phones are told when it starts, halfway and when it ends. Then, for
  48 hours, an emailed code is enough by itself. The wait goes by the website's clock, not Windows' own. Any phone (`cancelPinReset`) or the Parent panel can stop it.

This stays in force if a phone disconnects itself, and ends when the last phone is removed at the PC with the PIN and no authenticator app is set up. When the
last phone disconnects itself, the parent is told by email, because no phone is left to alert.

The **memorable word**, if a parent sets one, changes the PIN by itself, for someone who has lost both their phone and their email. Only its hash is kept.
The snapshot's `pinWays` says whether there is one, along with the masked email and whether an authenticator app is set up, and a phone can remove the word (`setWord`)
but not choose one. Changing the parent email is told to the phones and emailed to the old address. Three wrong tries lock it for an hour, then two, up to a day, and each wrong try goes to the phones. There is no way for FocusGuard's makers to reset a PIN.

### The parent's own Windows account

A parent can choose, in Settings, to have a Windows account of their own and an ordinary one for the child. The snapshot then has `parentAccount`: its name,
the accounts that became ordinary ones, `from` when this phone was connected too recently to set its password, and `resetAt` while a wait is running.

- With a phone connected, making the account also needs a yes from a phone. The snapshot has it as `accountAsk` for up to 15 minutes. `allowParentAccount` carries its
  id in `ask`, after the phone PIN, and `refuseParentAccount` turns it down. The yes only counts for the name and password that were typed at the PC. The phone that
  was connected first can allow it, and others once they have been connected for 7 days; `from` says when.
  For 7 days after that first phone is removed at the PC or by another phone, only a phone that has been connected for 7 days can, and with none the account can't be made yet.
- `setParentPassword` sets a new password (`password`), without the old one. Only a phone that was connected before the account was made, or at least 7 days ago,
  can. The app always asks for the phone PIN first. The password is only in that one sealed message: the PC gives it to Windows, and never keeps, logs or sends it back.
- Without a phone it takes the parent PIN, the memorable word and a code emailed after a 24 hour wait. The phones and the parent's email are told, and
  `cancelParentPassword` stops it. An email address or word that was changed less than 7 days ago can't be used. That week goes by the website's clock.
- The PC's parent PIN by itself can neither set that password nor make the child an administrator again.

## One set of rules

A child's PCs can have the same rules. The PCs never talk to each other: a parent's phone that is connected to all of them carries the rules, and nothing changes
on a PC until a parent has seen what does and said yes.

- **Shared:** the times and limits of app groups, websites, daily limits for websites, extra time for revision, account hours, homework times, holidays and the warning before closing.
  **Each PC's own:** which of its apps are in which group, the PIN, the phones, and the time used. So a limit of an hour is an hour on each PC.
- `shareRules` gives a PC the random id of the set and the names of the others. From then on it keeps `rules` up to date for each of its phones: every shared part, a
  fingerprint of each, and which were changed at that PC and when. A PC that isn't in a set sends `rules` too, for the Times page, while a phone is looking.
- The phone compares the PCs itself (`phone/rules.js`), puts every difference in words, and lets the parent choose which PC's rules to use for each part.
  Rules it can't put in words, from a newer version for example, can't be used.
- `useRules` takes the chosen parts to each PC that has something else, with the fingerprints of what the parent saw there. If any of it has changed since, or anything in it is
  unknown or couldn't have been chosen by a parent, the PC changes nothing and says why.
- `useRules` can wait 14 days for a PC that is off. How long is inside the seal. Only the last one from each phone counts.
- Free time, homework mode and website changes made on the phone go to every PC of the set that is on. They aren't kept for one that is off, because
  free time for one evening isn't for another.
- What is changed at a PC stays there until a parent uses it on the others from the phone. The phones get one alert, 2 minutes after the last change.
- Groups are the same if they have the same name, whatever their ids. Today's time goes along when an id changes.
- If account hours would lock every account on a PC, the phone asks about that, as the Parent panel does.
- Stop sharing, on a phone or with the PIN at the PC, leaves the rules as they are. It also stops when the last phone is removed.
- Raise `SharedRules.Format`, and `FORMAT` in `phone/rules.js`, whenever a shared record changes. A test fails until then. PCs with different formats can't exchange rules until they are updated.

## Languages

Everything the PC saves and decides with is in English. Each phone tells the PC its language (`setPhoneLanguage`, kept as `Language` with the phone), and the PC then writes that phone's alerts, activity, self-check and error messages in it, with the words of the Windows app ([languages.md](languages.md)). `now.language` is what the PC has noted, and shows the app that the PC can be told. In the activity, `name` and `detail` stay in English, because the app goes by them, and `shownName` and `shownDetail` are what it shows. An alert in another language carries the English under `english` for the same reason. The PC sends the names of its first four groups in English, and the phone app translates those itself and sends them back in English.

The phone app is in English, French, German, Italian, Polish, Spanish and Turkish. It follows the phone, or the choice under Settings, Language. English is in the code, and each other language is one file in `phone/words/` with the English as the key. How to write a text so that it can be translated is in `phone/words.js`.

After changing a text, run `node tests/phone-words.mjs`. It says what each language is missing or no longer needs, and GitHub runs it too. What is missing shows in English. To add a language, start from `node tests/phone-words.mjs list`, add the file, and then its name in `LANGUAGES` in `words.js` and in `FILES` in `sw.js`.

Where a text names a button or page on the PC, it uses the PC app's own words in that language, from `src/FocusGuard.Core/Words/`. Change these together.

## The phone app's own lock

Connecting a phone includes choosing a **phone PIN**. It opens the app on that phone and is separate from the PC PIN. The app
locks when it is opened and after a minute out of sight. Face ID, Touch ID or a fingerprint (WebAuthn) can be turned on as a
quicker way in. Changing either PIN from the phone, or turning Face ID on, needs the phone PIN.
Changing times and limits, turning blocking, website rules or alerts off, allowing everything or whatever is on no list (also for a while, or when the child asks for it), and removing another phone need it too,
unless it was typed in the last 5 minutes since the app was opened. Opening the app with Face ID doesn't count as typing it.

- The PIN is kept only on the phone, as a PBKDF2-SHA256 hash beside the connection keys. It is never sent to the PC or the website.
- After five wrong PINs there is a wait of 1, 2, then 5 minutes for each further try. Closing the app or changing the phone's clock
  doesn't shorten it.
- A forgotten phone PIN means disconnecting the phone and scanning a new code, which needs the PC PIN.
- Phones let their own passcode stand in for Face ID, and a web page can't tell which was used. The app says so when Face ID is turned on.
- It is a lock on the app's screens. It doesn't encrypt the keys, so it isn't meant to stop someone who can read the phone's storage.

## Limits

- The keys on the PC are in `C:\ProgramData\FocusGuard\phone`, which only SYSTEM can open. A child whose account is an administrator
  could still get to them by taking ownership, so this makes it harder but can't rule it out.
- The relay can delay or drop messages, and could hide the delay by lying about the time. It can't read, change or repeat them.
- The website serves the phone app's code, so whoever controls the hosting could change what the app does.
