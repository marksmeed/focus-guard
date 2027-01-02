// The app's words in the language of the phone. English is in the code itself. Every other language is one file in words/, with the
// English as the key, so anything it doesn't have shows in English. tests/phone-words.mjs says what is missing.

/** What can be chosen, each by its own name. The file is words/<key>.js. */
export const LANGUAGES = { en: 'English', de: 'Deutsch', es: 'Español', fr: 'Français', it: 'Italiano', pl: 'Polski', tr: 'Türkçe' };
const LOCALES = { en: 'en-GB', de: 'de-DE', es: 'es-ES', fr: 'fr-FR', it: 'it-IT', pl: 'pl-PL', tr: 'tr-TR' };

const known = key => Object.hasOwn(LANGUAGES, key ?? '');
/** What the parent chose in this app, or null to go by the phone. */
export const chosen = (() => { try { return known(localStorage.language) ? localStorage.language : null; } catch { return null; } })();
const phones = (navigator.languages ?? [navigator.language]).map(l => l.slice(0, 2).toLowerCase()).find(known) ?? 'en';
export let lang = chosen ?? phones;
let words = {};
// Everything that shows words waits for this. Without the file, the app still opens, in English.
if (lang !== 'en') try { words = (await import(`./words/${lang}.js`)).default; } catch { lang = 'en'; }
export const locale = LOCALES[lang];
document.documentElement.lang = locale;

const plural = new Intl.PluralRules(locale);
const put = (text, values) => text.replace(/\{(\d)\}/g, (_, n) => values[n]);

/**
 * Words in the phone's language: tr('Not now'), or tr`Ends at ${time}.`, which is "Ends at {0}." in the files. Spaces at either end
 * are kept and aren't in the files. What a language needs to say differently in two places gets a note, which is never shown:
 * tr('Next||holiday').
 */
export function tr(text, ...values) {
  const key = typeof text === 'string' ? text : text.reduce((all, part, n) => `${all}{${n - 1}}${part}`);
  const [, before, middle, after] = key.match(/^(\s*)([^]*?)(\s*)$/);
  return before + put(Object.hasOwn(words, middle) ? words[middle] : middle.split('||')[0], values) + after;
}
/** The same for a number: many(3, '{0} app', '{0} apps'). A language has as many forms as it needs under the second. */
export function many(n, one, more, ...values) {
  const forms = Object.hasOwn(words, more) ? words[more] : null;
  return put(!forms ? (n === 1 ? one : more).split('||')[0] : typeof forms === 'string' ? forms : forms[plural.select(n)] ?? forms.other, [n, ...values]);
}

const lists = new Intl.ListFormat(locale, { type: 'conjunction' });
/** "Games, Music and Videos". */
export const list = names => lists.format(names.map(String));
export const date = (d, how) => new Date(d).toLocaleDateString(locale, how);
const LONG = { weekday: 'long', day: 'numeric', month: 'long' };
export const weekday = d => date(d, { weekday: 'long' });
export const fullDay = d => date(d, LONG);
/** The days of the week from Sunday, as 'long', 'short' or 'narrow'. */
export const dayNames = how => Array.from({ length: 7 }, (_, d) => date(new Date(2026, 1, 1 + d, 12), { weekday: how }));
/** A word of ours in the middle of a sentence. German writes its nouns with a capital there too. */
export const inside = word => lang === 'de' ? word : word.toLocaleLowerCase(locale);
/** Starting a sentence or a line with a capital. */
export const sentence = words => words[0].toLocaleUpperCase(locale) + words.slice(1);

/** Uses another language from now on, or the phone's own for null. */
export function choose(key) {
  if (key) localStorage.language = key; else localStorage.removeItem('language');
  location.reload();
}
