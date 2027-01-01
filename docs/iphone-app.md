# The iPhone app

An app for parents, for the App Store. It shows the same screens as the phone app on the website (`phone/`), and controls the
same PCs in the same way (`docs/phone-link.md`). It doesn't limit the iPhone it is on.

## How it is put together

| Part | What it does |
| --- | --- |
| `phone/` | The screens, shared with the website. `window.device.app` in `app.js` marks what only the iPhone app does |
| `ios/Web/` | Takes the place of `link.js`, `lock.js` and `manifest.js`, and asks the app instead. Also the made-up PC, and the slides for the first opening (`slides.js`, the same in the Android app) |
| `ios/build-web.mjs` | Puts both together into the page inside the app, each time it is built |
| `ios/App/` | The app: the page, the link to the PC, alerts, Face ID and the scanner |
| `ios/AlertService/` | Opens a sealed alert when it arrives, even when the app is closed |
| `ios/Shared/` | Sealing, the Keychain and the saved alerts, for both of those |

Nothing in the page comes from a website, and it may only connect to the Worker that says when there is news.

## What differs from the phone app on the website

- The keys are in the iPhone's Keychain. The page never sees them, and they don't go into backups or to another phone.
- Face ID and Touch ID don't accept the iPhone's passcode. When a face or fingerprint is added or removed, the phone PIN is needed again.
- The list of open apps shows a cover, not what is on the page.
- Whoever controls the website's hosting can't change what the app does.
- Deleting the app deletes everything it kept. The PC still lists the phone until it is removed there.

## Alerts

The app gives the PC an address at Apple and a key, in the same `setPush` message as a browser. The PC seals each alert for that
key (RFC 8291), so PCs need no new version. `relay.php` sees that the address is for the app, and sends Apple the sealed alert inside general
words: "Open the app to see what's new". The app opens it on the phone and shows what it says. If it can't, the general words show.

Apple sees when an alert was sent, and to which iPhone. It can't read it. An alert that would be longer than Apple's 4096 bytes goes without
the sealed part.

The relay needs three more settings before this works: `apple_key` (the text of the key file made in Apple's developer account),
`apple_key_id` and `apple_team`. The hosting's curl must be able to use HTTP/2.

## Opening the app with the PC's code

The app has its own scanner. For the iPhone's camera app to open it as well, focusguard.uk needs the file
`/.well-known/apple-app-site-association`, which names the app and the Apple account it belongs to. Without it, the camera app opens the website's phone app.

## Building and testing

There is no need for a Mac. `.github/workflows/ios.yml` builds the app on one of GitHub's, and runs it in the simulator against the PC's
own code (`tools/FakePc`) and a real relay. On any computer with Node and Playwright, `node ios/Tests/page.mjs` checks the page with a stand-in for the app.

These can only be tried on a real iPhone: alerts from Apple, Face ID with a real face, the camera, and opening the app from the camera app.

## Sending a test copy to TestFlight

`.github/workflows/testflight.yml` does this on GitHub when the number in `ios/build-number.txt` goes up. Apple takes each number once.
The copy goes only to the testers named in App Store Connect. It needs these secrets in the repository's `app-store` environment, which only the
branch named in the workflow may use:

| Secret | What it is |
| --- | --- |
| `APPLE_KEY` | The text of the key file from App Store Connect (Users and Access, Integrations, Team Keys, with the Admin role) |
| `APPLE_KEY_ID` | That key's ID |
| `APPLE_ISSUER` | The Issuer ID, above the list of keys |
| `APPLE_TEAM` | The Team ID, on the Membership page of the developer account |

Apple keeps the signing certificate, which is why the key needs the Admin role. The first run registers the app's ids and then stops, until the app has
been made on App Store Connect.

## Before it can go in the App Store

- The relay's settings for Apple, and the file on focusguard.uk.
- The privacy page has to cover the app, and `PrivacyInfo.xcprivacy` has to say the same.
- The licence: the GPL needs an added permission for the App Store, from everyone who owns the code.
