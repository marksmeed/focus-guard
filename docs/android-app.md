# The Android app

An app for parents with an Android phone. It shows the same screens as the phone app on the website (`phone/`) and the iPhone app
(`docs/iphone-app.md`), and controls the same PCs in the same way (`docs/phone-link.md`). It doesn't limit the phone it is on.

## How it is put together

| Part | What it does |
| --- | --- |
| `phone/` | The screens, shared with the website. `window.device.app` in `app.js` marks what only the apps do |
| `ios/Web/` | What the iPhone app puts in place of some of those files. This app uses the same ones |
| `android/Web/bridge.js` | Lets them ask this app instead of the iPhone's, and answers the phone's Back button |
| `android/build-web.mjs` | Puts them together into the page inside the app, with Android's words, each time it is built |
| `android/app/` | The app: the page, the link to the PC, alerts, and fingerprint or face |

It uses nothing but Android and Kotlin. Nothing in the page comes from a website, and it may only connect to the Worker that says when there is news.

It needs Android 10 or later, and an Android System WebView from 2022 or later (Google Play keeps that up to date). An older one gets a message that says what to do.

## What differs from the phone app on the website

- The keys are in files that only this phone can open (Android's Keystore). The page never sees them, and they don't go into backups or to another phone.
- Fingerprint or face doesn't accept the phone's own PIN or pattern. When one is added or removed on the phone, Android destroys the
  key behind it, and the phone PIN is needed again.
- The list of open apps doesn't show what is on the page.
- Whoever controls the website's hosting can't change what the app does.
- Deleting the app deletes everything it kept. The PC still lists the phone until it is removed there.

The code is scanned by the page itself, as in Chrome.

## Alerts

Alerts come through Google's push service, in the same way as for a website in Chrome: the app asks Google Play services for an address, with
the relay's own key as the sender, and gives the PC that address and a key made on the phone. The PC seals each alert (RFC 8291). So neither the
PC nor `relay.php` needs a change, and there is no Google account or Firebase project behind it. Google sees when an alert was sent, and to
which phone. It can't read it.

Google can answer that a new address is gone for the first seconds (5 were measured). So the PC keeps trying a new address for 2 minutes
before it takes that as an answer (`PhoneLink.cs`). This is the same for a browser that uses Google's push service.

Google documents this for browsers, not for apps, although other open source apps (UnifiedPush) use it too. If Google ever stopped it, the
app would need a Firebase project, and the relay a key for that. A phone without Google Play services gets no alerts.

## Opening the app with the PC's code

For the phone's camera app to open this app, focusguard.uk needs the file `/.well-known/assetlinks.json`, which names the app and the key it
is signed with. Without it, the camera app opens the website's phone app.

## Building and testing

`cd android && ./gradlew assembleDebug` needs the Android SDK and Node. `.github/workflows/android.yml` does it on GitHub, and leaves the
test copy (an APK) on the run's page. It then runs the app in emulators against the PC's own code (`tools/FakePc`) and a real relay, with a
real alert through Google. `node android/Tests/page.mjs` checks the page on any computer with Node and Playwright.

## A copy for Google Play

Each run of `android.yml` prints the bundle (AAB) in the log of its `build` job, unsigned. Put the lines that start with `BUNDLE` back together
(base64), check the sum, sign it with `jarsigner` and the upload key, and upload it in the Play Console. `versionCode` in
`android/app/build.gradle.kts` has to go up each time. An internal test reaches up to 100 chosen people and needs no finished store page.

## Before anyone else gets it

- Google makes and keeps the key that signs the app on people's phones, unless it is changed before the first open test. We sign the bundle with an
  upload key, which isn't in this repository. Google can replace that one if it is lost.
- `assetlinks.json` on focusguard.uk.
- The privacy page has to cover the app, and Google Play's Data safety form has to say the same.
- For Google Play: a developer account, and the tests with other people that Google asks of new ones.
