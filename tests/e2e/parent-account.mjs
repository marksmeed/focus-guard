// Part of parent-account.ps1: the PC's pipe, the emails it asks for, and the phone app in Chrome.
import net from 'node:net';
import { createServer } from 'node:http';
import { execFileSync } from 'node:child_process';
import { readFileSync, rmSync, writeFileSync } from 'node:fs';

const PIN = '4821', PHONE_PIN = '5678', WORD = 'three odd kettles', FIRST = 'Blue kettle 42', SECOND = 'Green ladder 57', THIRD = 'Quiet lemon 63';
const withPhone = !process.env.FG_NO_PHONE, child = process.env.FG_CHILD_PASSWORD, folder = 'C:\\FgAccounts';
let failed = 0;
const check = (name, ok, more = '') => { console.log(ok ? 'PASS ' : 'FAIL ', name, ok ? '' : more); if (!ok) failed++; };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

/** One request to the PC, as the tray sends it. This runs as an administrator, like Setup. */
const ask = request => new Promise((resolve, reject) => {
  let text = '';
  const pipe = net.connect('\\\\.\\pipe\\FocusGuard', () => pipe.write(`${JSON.stringify({ pin: PIN, ...request })}\n`));
  pipe.setTimeout(30000, () => pipe.destroy(new Error('no answer from the PC')));
  pipe.on('data', d => { text += d; if (text.includes('\n')) { pipe.end(); resolve(JSON.parse(text.slice(0, text.indexOf('\n')))); } });
  pipe.on('error', reject);
});
const info = async () => (await ask({ command: 'parentAccountInfo' })).parentAccount;
// Without PowerShell 7's own modules, which this was started from.
const { PSModulePath: _, ...env } = process.env;
const ps = script => execFileSync('powershell.exe', ['-NoProfile', '-Command', `$ErrorActionPreference = 'Stop'; ${script}`], { encoding: 'utf8', env }).trim();
const administrators = () => ps("(Get-LocalGroupMember -SID 'S-1-5-32-544').Name").split(/\r?\n/).map(n => n.split('\\').pop());
/** Runs something as someone else, with their password, and gives what it wrote, or null when Windows refuses the password. */
function as(user, password, script) {
  rmSync(`${folder}\\out.txt`, { force: true });
  writeFileSync(`${folder}\\run.ps1`, `& { ${script} } *>&1 | Out-File -Encoding utf8 ${folder}\\out.txt`);
  try {
    ps(`$p = Start-Process powershell.exe '-NoProfile -ExecutionPolicy Bypass -File ${folder}\\run.ps1' -Credential ([pscredential]::new("$env:COMPUTERNAME\\${user}", (ConvertTo-SecureString '${password}' -AsPlainText -Force))) -LoadUserProfile -WorkingDirectory ${folder} -PassThru; $null = $p.WaitForExit(60000); Start-Sleep 1`);
    return readFileSync(`${folder}\\out.txt`, 'utf8').replace(/^\uFEFF/, '').trim();
  } catch (e) { if (!/user name or password/i.test(e.message)) console.log('NOTE  as', user, e.message.replaceAll(password, '***').slice(0, 300)); return null; }
}
/** A request from someone else's account. */
const askAs = (user, password, request) => JSON.parse(as(user, password, `
  $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', 'InOut'); $pipe.Connect(10000)
  $w = New-Object System.IO.StreamWriter($pipe); $w.AutoFlush = $true; $r = New-Object System.IO.StreamReader($pipe)
  $w.WriteLine('${JSON.stringify({ pin: PIN, ...request })}'); $r.ReadLine()`) ?? '{"ok":false,"error":"could not sign in"}');
const works = (user, password) => as(user, password, 'whoami')?.toLowerCase().endsWith(`\\${user.toLowerCase()}`) ?? false;
const activity = async () => (await ask({ command: 'activity' })).activity;
async function told(words, seconds = 75) {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(2000)) if ((await activity()).some(a => words.test(`${a.itemName} ${a.detail}`))) return true;
  return false;
}

// The website, which emails codes and tells the time.
const emails = [];
let ahead = 0;
createServer(async (req, res) => {
  let body = '';
  for await (const part of req) body += part;
  if (req.method === 'POST') emails.push(Object.fromEntries(new URLSearchParams(body)));
  res.writeHead(200, { Date: new Date(Date.now() + ahead).toUTCString(), 'Content-Type': 'application/json' }).end(req.method === 'HEAD' ? undefined : '{"ok":true}');
}).listen(8090);

let browser, page;
const pinSheet = async (...more) => { await page.fill('input[name=now]', PHONE_PIN); for (const [name, value] of more) await page.fill(`input[name=${name}]`, value); await page.click('form button.primary'); };
try {
  // ---- What would change, and what stops it
  let now = await info();
  check('Only the administrator child would change', now.children.join() === 'fgsam' && !now.name, JSON.stringify(now));
  check('A parent needs a way to set a new password first', /connect a phone/.test(now.cannot), now.cannot);
  const make = { command: 'makeParentAccount', accountName: 'Mum', password: FIRST };
  check('It is refused until then', !(await ask(make)).ok && administrators().includes('fgsam'));
  if (withPhone) {
    const { chromium } = await import('playwright-core');
    const offer = await ask({ command: 'pairPhone' });
    check('The PC gives a code for the phone', offer.ok, offer.error);
    browser = await chromium.launch({ channel: 'chrome' });
    page = await (await browser.newContext({ viewport: { width: 390, height: 844 } })).newPage();
    page.setDefaultTimeout(30000);
    page.on('pageerror', e => check('No error in the phone app', false, e.message));
    await page.goto(offer.phoneOffer.link);
    await page.fill('input[name=name]', "Mum's phone");
    await page.fill('input[name=a]', PHONE_PIN);
    await page.fill('input[name=b]', PHONE_PIN);
    await page.click('button.primary');
    for (let i = 0; i < 60 && !await page.locator('button[data-key=lock-pc]').count(); i++) {
      for (const words of ['Not now', 'Just use the PIN', 'Skip']) if (await page.locator(`text=${words}`).count()) await page.click(`text=${words}`);
      await wait(500);
    }
    check('A connected phone is enough', !(await info()).cannot, (await info()).cannot);
  }
  await ask({ command: 'setParentEmail', email: 'parent@example.com' });
  check('A memorable word is set', (await ask({ command: 'setWord', word: WORD })).ok);
  check('An email and a memorable word are enough', !(await info()).cannot, (await info()).cannot);

  // ---- Making it
  for (const [what, more] of [['the PIN', { password: PIN }], ['a short password', { password: 'abc12' }], ['a name Windows refuses', { accountName: 'a/b' }], ["the child's name", { accountName: 'fgsam' }], ['a wrong PIN', { pin: '0000' }]])
    check(`Refused with ${what}`, !(await ask({ ...make, ...more })).ok && administrators().includes('fgsam'));
  const ordinary = askAs('fgben', child, make);
  check('Refused from an ordinary account, even with the PIN', !ordinary.ok && /administrator/.test(ordinary.error), ordinary.error);
  let made = await ask(make);
  if (withPhone) {
    const answer = async () => ['Waiting', 'Allowed', 'Refused', 'Gone'][(await ask({ command: 'parentAccountAnswer', code: made.accountAskId, pin: undefined })).pinAnswer];
    const id = made.accountAskId;
    check('With a phone connected, making it needs a yes from there', made.ok && !!id && !administrators().includes('Mum'), made.error);
    check('The PC cannot say yes itself', !(await ask({ command: 'allowParentAccount', code: id })).ok && !(await ask({ ...make, code: id })).ok && !administrators().includes('Mum'));
    await page.click('button[data-key=refuse-account]');
    for (let i = 0; i < 40 && await answer() === 'Waiting'; i++) await wait(500);
    check('The phone can turn it down', await answer() === 'Refused' && !(await ask({ ...make, code: id })).ok && !administrators().includes('Mum'));
    made = await ask(make);
    await page.click('button[data-key=allow-account]');
    await pinSheet();
    for (let i = 0; i < 40 && await answer() === 'Waiting'; i++) await wait(500);
    check('The phone can allow it', await answer() === 'Allowed', await answer());
    check('The yes is only for that password', !(await ask({ ...make, password: SECOND, code: made.accountAskId })).ok && !administrators().includes('Mum'));
    made = await ask({ ...make, code: made.accountAskId });
  }
  check('The parent account is made', made.ok, made.error);
  check('It is an administrator, and the child no longer is', administrators().includes('Mum') && !administrators().includes('fgsam'), administrators().join());
  check('The child is still an ordinary user', ps("(Get-LocalGroupMember -SID 'S-1-5-32-545').Name").includes('fgsam'));
  check("The parent's password works", works('Mum', FIRST));
  check("The child's account and password still work", works('fgsam', child));
  now = await info();
  check('FocusGuard knows it', now.name === 'Mum' && now.children.join() === 'fgsam' && !now.noEmailWay, JSON.stringify(now));
  check('It cannot be made twice', !(await ask({ ...make, accountName: 'Dad' })).ok);
  // Only Windows itself can read them all.
  writeFileSync(`${folder}\\look.ps1`, `$f = @(Get-ChildItem $env:ProgramData\\FocusGuard -Recurse -File); "$($f.Count -gt 3) $(@($f | Where-Object { try { [IO.File]::ReadAllText($_.FullName).Contains('${FIRST}') } catch { $false } }).Count)" | Set-Content ${folder}\\look.txt`);
  ps(`$ErrorActionPreference = 'Continue'; schtasks.exe /create /tn fg-look /ru SYSTEM /sc once /st 00:00 /f /tr 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File ${folder}\\look.ps1' 2>$null | Out-Null; schtasks.exe /run /tn fg-look | Out-Null; foreach ($i in 1..40) { if (Test-Path ${folder}\\look.txt) { break }; Start-Sleep -Milliseconds 500 }; Start-Sleep 1`);
  const found = readFileSync(`${folder}\\look.txt`, 'utf8').trim();
  check('The password is in none of its files', found === 'True 0', found);

  // ---- What the child can do with the PIN
  check('The PIN alone cannot set the password', !askAs('fgsam', child, { command: 'setParentPassword', password: SECOND }).ok && works('Mum', FIRST));
  let undo = askAs('fgsam', child, { command: 'undoParentAccount' });
  check('The PIN alone cannot make the child an administrator', !undo.ok && !administrators().includes('fgsam'), undo.error);
  undo = askAs('fgsam', child, { command: 'undoParentAccount', password: 'not the password' });
  check('Nor can a wrong password', !undo.ok && !administrators().includes('fgsam'), undo.error);
  check('The parent is told of that', await told(/wrong password for Mum/, 5));

  // ---- A forgotten password, with a phone
  let current = FIRST;
  if (withPhone) {
    await page.click('nav button:has-text("Settings")');
    await page.click('button[data-key=account-password]');
    await pinSheet(['a', SECOND], ['b', SECOND]);
    check('The phone sets a new password', await told(/New password for Mum set from Mum's phone/, 30));
    check('The new one works and the old one does not', works('Mum', SECOND) && !works('Mum', FIRST));
    current = SECOND;
  }

  // ---- A forgotten password, without a phone
  check('A wrong memorable word is refused', !(await ask({ command: 'startParentPassword', word: 'nothing like it' })).ok);
  const start = await ask({ command: 'startParentPassword', word: WORD });
  check('The wait starts', start.ok && !start.codeSent && !!start.parentAccount.resetAt && !start.parentAccount.resetReady, start.error ?? JSON.stringify(start.parentAccount));
  check('The parent is emailed', emails.at(-1)?.about === 'account' && !emails.at(-1).code, JSON.stringify(emails));
  check('Nothing can be set during the wait', !(await ask({ command: 'setParentPassword', word: WORD, code: '123456', password: THIRD })).ok && !(await ask({ command: 'startParentPassword', word: WORD })).codeSent);
  if (withPhone) {
    await page.click('nav button:has-text("Home")');
    await page.click('button[data-key=stop-account]');
    for (let i = 0; i < 40 && (await info()).resetAt; i++) await wait(500);
    check('The phone can stop it', !(await info()).resetAt);
    await browser.close();
    check('It can be started again', (await ask({ command: 'startParentPassword', word: WORD })).ok);
  }
  // Kept out in the two ways that aren't turning it off.
  ps("Set-LocalUser Mum -AccountExpires (Get-Date).AddDays(-2); net.exe user Mum '/times:' | Out-Null");
  check('Windows can keep the parent out', !works('Mum', current));
  // The relay still tells the real time, so nothing slow until the password is set.
  ahead = 25 * 3600_000;
  const over = await ask({ command: 'startParentPassword', word: WORD });
  const code = emails.at(-1)?.code;
  check('A day later a code is emailed', over.codeSent && emails.at(-1).about === 'account-code' && /^\d{6}$/.test(code), over.error ?? JSON.stringify(emails.at(-1)?.about));
  check('A wrong code is refused', !(await ask({ command: 'setParentPassword', word: WORD, code: code === '000000' ? '111111' : '000000', password: THIRD })).ok);
  check('The code without the word is refused', !(await ask({ command: 'setParentPassword', code, password: THIRD })).ok);
  const reset = await ask({ command: 'setParentPassword', word: WORD, code, password: THIRD });
  check('The code and the word set a new password', reset.ok, reset.error);
  check('That one works and the old one does not', works('Mum', THIRD) && !works('Mum', current));
  check('The code works once', !(await ask({ command: 'setParentPassword', word: WORD, code, password: FIRST })).ok);
  await ask({ command: 'setWord', word: 'another odd ladder' });
  const fresh = await ask({ command: 'startParentPassword', word: 'another odd ladder' });
  check('A new memorable word has to wait a week', !fresh.ok && /7 days/.test(fresh.error), fresh.error);

  // ---- Changes made outside FocusGuard
  ps(`Add-LocalGroupMember -SID 'S-1-5-32-544' -Member fgsam; Add-LocalGroupMember -SID 'S-1-5-32-544' -Member fgben`);
  check('The parent is told the child is an administrator again', await told(/fgsam is an administrator again/));
  check('The parent is told of a new administrator', await told(/fgben is now an administrator/, 5));
  await wait(12_000); // One that comes within seconds of FocusGuard's own can't be told from it.
  ps(`Set-LocalUser Mum -Password (ConvertTo-SecureString '${SECOND}' -AsPlainText -Force)`);
  check('The parent is told the password was changed in Windows', await told(/password of the parent account Mum was changed in Windows/));
  ps("Remove-LocalGroupMember -SID 'S-1-5-32-544' -Member fgsam, fgben");

  // ---- Putting it back, by the parent and with the password
  undo = askAs('fgsam', child, { command: 'undoParentAccount', password: SECOND });
  check("The parent's password puts it back", undo.ok && administrators().includes('fgsam') && administrators().includes('Mum'), undo.error);
  const wrong = await ask({ ...make, password: 'not the password' });
  check('An account that is there already needs its own password', !wrong.ok && /isn't the password of Mum/.test(wrong.error) && administrators().includes('fgsam'), wrong.error);
  if (withPhone) {
    for (const phone of (await ask({ command: 'status' })).status.phones) await ask({ command: 'removePhone', phoneId: phone.id });
    const early = await ask({ ...make, password: SECOND });
    check('Removing the phone first is no way round its yes', !early.ok && !early.accountAskId && /removed on this PC less than 7 days ago/.test(early.error) && administrators().includes('fgsam'), early.error);
    // After a restart it asks the website for the time, which is over a week later now.
    ahead = 9 * 24 * 3600_000;
    ps('Stop-Service FocusGuardGuard, FocusGuard -Force; Start-Service FocusGuard; Start-Service FocusGuardGuard');
    for (let i = 0; i < 30 && !await ask({ command: 'status' }).then(r => r.ok, () => false); i++) await wait(500);
  }
  const again = await ask({ ...make, password: SECOND });
  check('It can be done again with the same account', again.ok && !administrators().includes('fgsam'), again.error);
} catch (e) { check('The checks ran to the end', false, e.stack); }
console.log(failed ? `${failed} failed` : 'All passed');
process.exit(failed ? 1 : 0);
