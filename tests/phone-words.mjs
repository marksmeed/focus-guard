// Checks the languages of the phone app: nothing missing, nothing left over, and the same {0} in each.
// node tests/phone-words.mjs [list]     "list" prints every English text, as the start of a new language.
import { readFileSync } from 'node:fs';

const FILES = ['app.js', 'times.js', 'rules.js', 'lock.js'];
const LANGUAGES = [...readFileSync(new URL('../phone/words.js', import.meta.url), 'utf8').match(/LANGUAGES = \{([^}]+)\}/)[1].matchAll(/(\w+):/g)].map(m => m[1]).filter(l => l !== 'en');

/** Where a string or template that starts here ends, with what is in it. */
function read(code, at) {
  const quote = code[at];
  let text = '', n = 0, i = at + 1;
  const inner = [];
  while (code[i] !== quote) {
    if (code[i] === '\\') { text += JSON.parse(`"${code[i + 1] === "'" || code[i + 1] === '`' ? code[i + 1] : `\\${code[i + 1]}`}"`); i += 2; }
    else if (quote === '`' && code.startsWith('${', i)) {
      let depth = 1, from = i += 2;
      while (depth) {
        if (`'"\``.includes(code[i])) { i = read(code, i).end; continue; }
        if (code[i] === '{') depth++; else if (code[i] === '}') depth--;
        i++;
      }
      inner.push(code.slice(from, i - 1));
      text += `{${n++}}`;
    } else text += code[i++];
  }
  return { text, end: i + 1, inner };
}
const english = new Set(), counted = new Map();
function find(code) {
  for (const m of code.matchAll(/(?<![\w.$])tr(\()?(?=['`])/g)) {
    const { text } = read(code, m.index + m[0].length);
    english.add(text.trim());
  }
  for (const m of code.matchAll(/(?<![\w.$])many\(/g)) {
    // many(number, 'one', 'more', ...): past the number, which can have commas in brackets.
    let i = m.index + m[0].length, depth = 0;
    while (depth || code[i] !== ',') { if (`'"\``.includes(code[i])) { i = read(code, i).end; continue; } if ('([{'.includes(code[i])) depth++; if (')]}'.includes(code[i])) depth--; i++; }
    i = code.indexOf("'", i);
    const one = read(code, i), more = read(code, code.indexOf("'", one.end));
    counted.set(more.text, one.text);
  }
}
for (const f of FILES) find(readFileSync(new URL(`../phone/${f}`, import.meta.url), 'utf8').replace(/^\s*\/\/.*$/gm, '').replace(/^\s*\/\*\*.*$/gm, ''));

if (process.argv[2] === 'list') {
  console.log(JSON.stringify({ texts: [...english], counted: Object.fromEntries(counted) }, null, 1));
  process.exit();
}

let bad = 0;
const fail = (...words) => { bad++; console.log('FAIL', ...words); };
const holes = text => [...new Set(text.match(/\{\d\}/g) ?? [])].sort().join();
for (const lang of LANGUAGES) {
  const words = (await import(`../phone/words/${lang}.js`)).default;
  const rules = new Intl.PluralRules(lang);
  const forms = new Set(['other', ...Array.from({ length: 200 }, (_, n) => rules.select(n))]); // Not the one for millions.
  for (const key of english) {
    if (!Object.hasOwn(words, key)) fail(lang, 'has no', JSON.stringify(key));
    else if (typeof words[key] !== 'string') fail(lang, 'has several forms for', JSON.stringify(key));
    else if (holes(words[key]) !== holes(key)) fail(lang, 'has other {0} in', JSON.stringify(key));
  }
  for (const [key, one] of counted) {
    const has = Object.hasOwn(words, key) ? words[key] : null;
    if (has === null) { fail(lang, 'has no', JSON.stringify(key)); continue; }
    if (typeof has === 'string') { if (holes(has) !== holes(key)) fail(lang, 'has other {0} in', JSON.stringify(key)); continue; }
    for (const form of forms) if (!has[form]) fail(lang, 'has no form', form, 'for', JSON.stringify(key));
    for (const [form, text] of Object.entries(has)) {
      // "1" can be left out of the form that is only for one.
      const without = s => holes(s).replace(/\{0\},?/, '');
      if (without(text) !== without(key) || (form === 'other' && holes(text) !== holes(key))) fail(lang, 'has other {0} in', form, 'of', JSON.stringify(key));
    }
  }
  for (const key of Object.keys(words)) if (!english.has(key) && !counted.has(key)) fail(lang, 'has words that aren’t in the app:', JSON.stringify(key));
  for (const [key, text] of Object.entries(words)) if (/—/.test(JSON.stringify(text)) || /^\s|\s$/.test(key.startsWith(',') || typeof text !== 'string' ? '' : text)) fail(lang, 'has a dash or a space too many in', JSON.stringify(key));
}
console.log(bad ? `${bad} to put right` : `ok: ${english.size + counted.size} texts in ${LANGUAGES.length} languages`);
process.exit(bad ? 1 : 0);
