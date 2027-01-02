// The Times page and the pages under it: when each group of apps can be used, homework, rewards, holidays, account hours and
// limits for one website. They change a copy of the PC's rules, which is sent once the parent saves it (saveRules in app.js).

import { busy, certain, child, closeSheet, confirm, drawTabs, h, icon, leaving, line, long, lookOfGroup, lower, notReady, now, openRules, pc, pcName, pcTime, saveRules, sheet, show, subpage, sure, switchRow, tell, tile, title, toast } from './app.js';
import { date, dayNames as daysOfWeek, fullDay, list, many, sentence, tr } from './words.js';

const SCHOOL = [1, 2, 3, 4, 5], WEEKEND = [6, 0], WEEK = [...SCHOOL, ...WEEKEND];
const DAYS = daysOfWeek('long'), SHORT_DAYS = daysOfWeek('short'), LETTERS = daysOfWeek('narrow');
const ON_DAYS = [tr('Sundays'), tr('Mondays'), tr('Tuesdays'), tr('Wednesdays'), tr('Thursdays'), tr('Fridays'), tr('Saturdays')];
const ALL = 1440, STEP = 15;
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const who = () => child() ?? tr('Your child'), whoInside = () => child() ?? tr('your child');

// ---------- Times of the week ----------

const minutesOf = t => Number(t.slice(0, 2)) * 60 + Number(t.slice(3, 5));
const clock = m => `${String(Math.floor(m % ALL / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`;
const clockWords = m => m % ALL === 0 ? tr('midnight') : clock(m);

/** The PC's list of times as one list for each day, in minutes. A time that runs past midnight ends after 1440. */
export function toWeek(schedule) {
  const week = DAYS.map(() => []);
  for (const w of schedule) {
    const from = minutesOf(w.start), until = minutesOf(w.end);
    for (const d of new Set(w.days)) week[d].push([from, until <= from ? until + ALL : until]);
  }
  return week.map(tidy);
}
/** In order, with times that touch made into one. */
function tidy(times) {
  const out = [];
  for (const [from, until] of [...times].sort((a, b) => a[0] - b[0])) {
    const last = out.at(-1);
    if (last && from <= last[1]) last[1] = Math.max(last[1], until); else out.push([from, until]);
  }
  return out.map(([from, until]) => [from, Math.min(until, from + ALL)]);
}
/** And back, with the days that have the same time together. */
export function toSchedule(week) {
  const times = new Map();
  for (const d of WEEK) for (const [from, until] of tidy(week[d])) times.set(`${clock(from)}-${clock(until)}`, [...(times.get(`${clock(from)}-${clock(until)}`) ?? []), d]);
  return [...times].map(([key, days]) => ({ days: [...days].sort((a, b) => a - b), start: `${key.slice(0, 5)}:00`, end: `${key.slice(6)}:00` }));
}
/** What is left of these times outside the others. */
export const without = (times, others) => others.reduce((left, [a, b]) => left.flatMap(([from, until]) => [[from, Math.min(until, a)], [Math.max(from, b), until]].filter(([x, y]) => y > x)), times);

const span = ([from, until]) => from === 0 && until === ALL ? tr('all day') : tr('{0} to {1}||times', clock(from), clockWords(until));
const spans = times => times.length ? list(times.map(span)) : tr('closed all day');
function dayNames(days) {
  const has = some => some.every(d => days.includes(d));
  if (days.length === 7) return tr('Every day');
  if (days.length === 5 && has(SCHOOL)) return tr('School days');
  if (days.length === 2 && has(WEEKEND)) return tr('Weekends');
  return list(WEEK.filter(d => days.includes(d)).map(d => SHORT_DAYS[d]));
}
/** "School days 16:00 to 19:30", "Weekends 10:00 to 19:00": one line for the days that are the same. */
function weekLines(schedule) {
  const week = toWeek(schedule), lines = new Map();
  for (const d of WEEK) { const key = spans(week[d]); lines.set(key, [...(lines.get(key) ?? []), d]); }
  if (lines.size === 1) return [week[0].length ? tr`Every day ${spans(week[0])}` : tr('Closed every day')];
  return [...lines].map(([words, days]) => `${dayNames(days)} ${words}`);
}
const limitOn = (x, weekend) => (weekend ? x.weekendLimitMinutes ?? x.dailyLimitMinutes : x.dailyLimitMinutes) || 0;
function limitLine(x) {
  const [school, weekend] = [limitOn(x, false), limitOn(x, true)];
  if (school === weekend) return school ? sentence(tr`${long(school)} a day`) : null;
  return sentence([school && tr`${long(school)} on school days`, weekend && tr`${long(weekend)} at weekends`].filter(Boolean).join(', '));
}
/** The two limits as the PC keeps them: none at weekends is 0, because nothing there means the same as on school days. */
const limits = (school, weekend) => ({ dailyLimitMinutes: school || null, weekendLimitMinutes: weekend === school ? null : weekend });

const dayOf = d => new Date(`${d}T12:00:00`);
const dateWords = (d, year) => date(dayOf(d), { day: 'numeric', month: 'long', ...(year && { year: 'numeric' }) });
const holidayWords = d => d.from === d.to ? fullDay(dayOf(d.from)) : tr`${dateWords(d.from)} to ${dateWords(d.to)}`;
const isoDay = at => { const d = new Date(at); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
const today = () => isoDay(pcTime());
const current = holidays => holidays.filter(d => d.to >= today()).sort((a, b) => a.from < b.from ? -1 : 1);

// ---------- The Times page ----------

export function times() {
  const top = [title(tr('Times')), h('p', { class: 'lead' }, tr`What ${child() ?? tr('your child')} can do, and when.`)];
  const problem = notReady();
  if (problem) return [...top, problem];
  const { groups, homework, rewards, holidays, hours, siteLimits } = openRules().now;
  const open = (name, prepare) => () => { prepare(); show(name); };
  const holiday = current(holidays)[0];
  const paid = rewards?.on && groups.find(g => g.id === rewards.groupId);
  return [...top,
    h('section', { class: 'card list' }, groups.map(g => line(`group-${g.id}`, tile(...lookOfGroup(g)), g.name,
      g.alwaysAllowed ? tr('At any time') : [...weekLines(g.schedule), limitLine(g)].filter(Boolean), open('group', () => editGroup(g)))),
      line('new-group', tile('add', 'grey'), tr('Add a group'), tr('Such as Music, with times of its own'), nameGroup)),
    h('section', { class: 'card list' },
      line('homework-times', tile('book', 'blue'), tr('Homework'), homework?.on ? weekLines(homework.schedule).filter(l => !l.endsWith(tr('closed all day'))) : tr('Only when you start it'), open('homework', editHomework)),
      line('rewards', tile('star', 'amber'), tr('Rewards'), paid ? tr`${long(rewards.earnMinutes)} of revision earns ${long(rewards.rewardMinutes)} of ${lower(paid.name)}` : tr('Extra time for revision, off'), open('rewards', editRewards)),
      line('holidays', tile('sun', 'orange'), tr('Holidays'), holiday ? `${holiday.from <= today() ? tr('Now||holiday') : tr('Next||holiday')}: ${holiday.name}, ${holidayWords(holiday)}` : tr('None yet'), () => show('holidays'))),
    h('section', { class: 'card list' },
      line('hours', tile('pc', 'teal'), tr('When the PC can be used'), hours?.on ? weekLines(hours.schedule) : tr('At any time'), open('hours', editHours)),
      line('limits', tile('globe', 'grey'), tr('Limits for one website'), siteLimits.length ? list(siteLimits.slice(0, 3).map(l => l.name)) + (siteLimits.length > 3 ? tr(' and more') : '') : tr('None yet'), () => show('limits')))];
}

// ---------- Editing ----------

/** What is being changed: a copy, so news from the PC doesn't touch it. Kept while another tab is asked about. */
let draft = null;
const begin = (kind, more) => {
  draft = { kind, base: openRules(), sel: 'school', picked: new Set([new Date(pcTime()).getDay()]), ...more };
  draft.before = JSON.stringify(result());
};
/** Whether leaving the page would lose something. */
export const edited = () => !!draft && JSON.stringify(result()) !== draft.before;
export const forgetDraft = () => { draft = null; };

/** The parts of the rules as the parent has made them. */
function result() {
  const { groups } = draft.base.now;
  if (draft.kind === 'group') {
    const g = { ...draft.group, schedule: toSchedule(draft.week), ...limits(draft.school, draft.weekend) };
    const all = groups.some(o => o.id === g.id) ? groups.map(o => o.id === g.id ? g : o) : [...groups, g];
    return { groups: all.map(o => draft.copies.has(o.id) ? { ...o, schedule: g.schedule, dailyLimitMinutes: g.dailyLimitMinutes, weekendLimitMinutes: g.weekendLimitMinutes } : o) };
  }
  if (draft.kind === 'homework') return {
    homework: { on: draft.on, schedule: toSchedule(draft.week) },
    groups: groups.map(g => draft.works.has(g.id) ? { ...g, allowInHomework: draft.works.get(g.id) } : g),
  };
  if (draft.kind === 'hours') return { hours: { on: draft.on, schedule: toSchedule(draft.week) } };
  return { rewards: draft.plan };
}

/** Draws the page again after a tap, without moving it. */
const redraw = () => { const at = scrollY, key = document.activeElement?.dataset.key; show(draft.screen, false); scrollTo(0, at); if (key) document.querySelector(`[data-key="${CSS.escape(key)}"]`)?.focus({ preventScroll: true }); };
const change = act => () => { act(); redraw(); };

/** When these were changed at the PC while the page was open, saving them would be refused every time. */
function startAgain(mine, parts) {
  const there = mine.base.pc.data.rules?.prints;
  if (draft !== mine || !there || Object.keys(parts).every(key => there[key] === mine.base.prints[key])) return;
  forgetDraft();
  show('times');
  toast(tr`These times were changed on ${pcName(mine.base.pc)} while you had them open, so nothing was saved. This is how they are now.`, true, 9000);
}

const saveBar = (done, problem) => h('div', { class: 'save' }, h('button', { class: 'primary', 'data-key': 'save', onclick: busy(async () => {
  if (!edited()) { forgetDraft(); show('times'); return; }
  const wrong = problem?.();
  if (wrong) { toast(wrong, true); return; }
  const now = result(), parts = Object.fromEntries(Object.entries(now).filter(([key, value]) => !same(value, draft.base.now[key])));
  if (!await sure(tr('Save these times?'), tr`They count on ${pcName()} straight away.`, tr('Save'), false)) return;
  const mine = draft;
  if (!await saveRules(mine.base, parts, done())) { startAgain(mine, parts); return; }
  if (draft === mine) { forgetDraft(); show('times'); }
}) }, tr('Save')));

const stepper = (key, label, value, less, more) => h('div', { class: 'step', role: 'group', 'aria-label': label }, h('b', {}, label), h('div', {},
  h('button', { class: 'round', 'aria-label': tr`${label}: less`, 'data-key': `${key}-less`, disabled: !less, onclick: less && change(less) }, icon('minus')),
  typeof value === 'string' ? h('output', {}, value) : value,
  h('button', { class: 'round', 'aria-label': tr`${label}: more`, 'data-key': `${key}-more`, disabled: !more, onclick: more && change(more) }, icon('plus'))));
const shortTime = m => m < 60 ? tr`${m} min` : m % 60 ? tr`${Math.floor(m / 60)}h ${m % 60}m` : tr`${m / 60}h`;
const down = (m, by = STEP) => Math.ceil(m / by) * by - by, up = (m, by = STEP) => Math.floor(m / by) * by + by;

const chosenDays = () => draft.sel === 'school' ? SCHOOL : draft.sel === 'weekend' ? WEEKEND : WEEK.filter(d => draft.picked.has(d));
const onDays = () => draft.sel === 'school' ? tr('On school days') : draft.sel === 'weekend' ? tr('At weekends') : sentence(tr('On {0}||days', list(chosenDays().map(d => ON_DAYS[d]))));

/** The days, and the times on them. Every chosen day gets what is changed here. */
function weekEditor(closedWords) {
  const days = chosenDays();
  const tab = (key, label) => h('button', { class: draft.sel === key ? 'chip on' : 'chip', 'aria-pressed': String(draft.sel === key), 'data-key': `days-${key}`, onclick: change(() => { draft.sel = key; }) }, label);
  const top = [h('div', { class: 'chips even', role: 'group', 'aria-label': tr('Which days') }, tab('school', tr('School days')), tab('weekend', tr('Weekends')), tab('pick', tr('Pick days'))),
    draft.sel === 'pick' && h('div', { class: 'chips even week-days', role: 'group', 'aria-label': tr('Days') }, WEEK.map(d => h('button', { class: draft.picked.has(d) ? 'chip on' : 'chip', 'aria-pressed': String(draft.picked.has(d)), 'aria-label': DAYS[d], 'data-key': `day-${d}`,
      onclick: change(() => { if (!draft.picked.delete(d)) draft.picked.add(d); }) }, LETTERS[d])))];
  if (!days.length) return [...top, h('p', { class: 'quiet' }, tr('Choose one or more days.'))];
  const first = draft.week[days[0]];
  if (days.some(d => !same(draft.week[d], first))) return [...top, h('section', { class: 'card list' }, h('p', { class: 'quiet' }, tr('These days aren’t all the same. Tap one to change it.')),
    days.map(d => line(`only-${d}`, null, DAYS[d], spans(draft.week[d]), change(() => { draft.sel = 'pick'; draft.picked = new Set([d]); }))),
    h('button', { class: 'secondary', 'data-key': 'make-same', onclick: change(() => { for (const d of days) draft.week[d] = structuredClone(first); }) }, tr`Use ${DAYS[days[0]]}’s times for all of them`))];
  const set = times => { for (const d of days) draft.week[d] = structuredClone(times); };
  const edit = (i, at, value) => () => set(first.map((t, n) => n === i ? t.map((m, side) => side === at ? value : m) : t));
  const typed = (i, at) => h('input', { type: 'time', value: clock(first[i][at]), 'aria-label': at ? tr('Until') : tr('From'), 'data-key': `t${i}-${at}`, onchange: e => {
    const value = e.target.value && minutesOf(e.target.value), [from, until] = first[i];
    const next = at && value === 0 ? ALL : at && until > ALL && value <= from ? value + ALL : value;
    if (e.target.value && (at ? next > from : next < until)) edit(i, at, next)(); else if (e.target.value) toast(tr('“Until” has to be later than “From”.'), true);
    redraw();
  } });
  return [...top,
    first.length === 0 && h('section', { class: 'card' }, h('p', {}, closedWords)),
    first.map(([from, until], i) => h('section', { class: 'card steps-card', 'data-key': `time-${i}` },
      stepper(`from${i}`, tr('From'), typed(i, 0), from > 0 && edit(i, 0, down(from)), up(from) < until && edit(i, 0, up(from))),
      stepper(`until${i}`, tr('Until'), typed(i, 1), down(until) > from && edit(i, 1, down(until)), until < ALL && edit(i, 1, Math.min(ALL, up(until)))),
      until > ALL && h('p', { class: 'quiet' }, tr('It ends the next day.')),
      (first.length > 1 || draft.kind === 'group') && h('button', { class: 'link danger', 'data-key': `remove-${i}`, onclick: change(() => set(first.filter((_, n) => n !== i))) }, tr('Remove this time')))),
    roomFor(first) && h('button', { class: 'secondary', 'data-key': 'add-time', onclick: change(() => set([...first, roomFor(first)].sort((a, b) => a[0] - b[0]))) }, icon('plus'), first.length ? tr('Add another time') : tr('Add a time'))];
}
/** An hour that is still free, after the last time where there is room. */
function roomFor(times) {
  if (!times.length) return [960, 1080];
  for (const from of [Math.max(...times.map(t => t[1])) + 60, 450, 720, 960, 0]) if (from % STEP === 0 && from + 60 <= ALL && times.every(([a, b]) => from + 60 < a || from > b)) return [from, from + 60];
  return null;
}
const toAdd = times => times.map(([from, until]) => from === 0 && until === ALL ? tr('all day') : tr`from ${clock(from)} to ${clockWords(until)}`);

// ---------- One group ----------

const editGroup = g => begin('group', { screen: 'group', group: g, week: toWeek(g.schedule), school: limitOn(g, false), weekend: limitOn(g, true), copies: new Set() });

function checkName(name, id) {
  const { groups } = openRules().now;
  return !name ? tr('Give the group a name.') : name.length > 40 ? tr('Keep the name under 40 letters.') : groups.some(g => g.id !== id && g.name.toLowerCase() === name.toLowerCase()) ? tr('There is already a group with that name.') : null;
}
function askName(heading, value, yes, done) {
  const error = h('p', { class: 'error', role: 'alert' });
  sheet(heading, h('form', { onsubmit: e => {
    e.preventDefault();
    const name = e.target.elements.name.value.trim().replace(/\s+/g, ' ');
    error.textContent = checkName(name, draft?.group?.id) ?? '';
    if (error.textContent) return;
    closeSheet();
    done(name);
  } }, h('label', { class: 'field' }, tr('Name'), h('input', { name: 'name', value, maxlength: '40', autocomplete: 'off' })), error, h('button', { class: 'primary' }, yes)));
}
function nameGroup() {
  forgetDraft();
  askName(tr('Add a group'), '', tr('Next'), name => {
    const { groups } = openRules().now, base = name.toLowerCase().replace(/[^a-z0-9]/g, '-').replace(/^-+|-+$/g, '') || 'group';
    let id = base;
    for (let n = 2; groups.some(g => g.id === id); n++) id = `${base}-${n}`;
    begin('group', { screen: 'group', isNew: true, group: { id, name, schedule: [], dailyLimitMinutes: null, weekendLimitMinutes: null, alwaysAllowed: false, allowInHomework: false }, school: 0, weekend: 0, copies: new Set(),
      week: toWeek([{ days: SCHOOL, start: '16:00:00', end: '19:30:00' }, { days: WEEKEND, start: '09:00:00', end: '20:00:00' }]) });
    draft.before = ''; // Nothing is saved yet.
    show('group');
  });
}

/** What the choices come to, so that nobody has to work it out. Homework mode closes the group, so its times are left out. */
function groupWords() {
  const { group: g, week, base } = draft, use = g.id === 'games' ? tr('play games') : tr`use ${lower(g.name)}`;
  if (g.alwaysAllowed) return tr`${who()} can ${use} at any time.`;
  const days = chosenDays();
  if (!days.length) return tr('Choose the days to change.');
  if (days.some(d => !same(week[d], week[days[0]]))) return tr`${onDays()} the times aren’t the same each day.`;
  const on = onDays(), all = week[days[0]];
  if (!all.length) return tr`${on} ${whoInside()} can’t ${use}, unless you give more time.`;
  const homework = base.now.homework?.on && !(g.allowInHomework ?? g.alwaysAllowed) ? toWeek(base.now.homework.schedule) : null;
  const left = homework ? days.map(d => without(all, homework[d])) : [all];
  const alike = left.every(l => same(l, left[0])), open = alike ? left[0] : all, cut = homework && (!alike || !same(left[0], all));
  const most = draft.sel === 'pick' ? 0 : draft.sel === 'weekend' ? draft.weekend : draft.school;
  if (!open.length) return tr`${on} homework mode takes up all of this time, so ${whoInside()} can’t ${use}.`;
  const after = cut && alike && homework[days[0]].some(([, until]) => open.some(([from]) => from === until));
  const times = toAdd(open).join(tr(', then '));
  return `${after ? tr`${on} ${whoInside()} can ${use} ${times} when homework is done.` : tr`${on} ${whoInside()} can ${use} ${times}.`}${cut && !alike ? tr(' Homework mode closes it on the days it runs.') : ''}${most ? tr` ${long(most)} at most.` : ''}`;
}

export function group() {
  if (draft?.kind !== 'group') return times();
  const { group: g, base, copies } = draft, others = base.now.groups.filter(o => o.id !== g.id && !o.alwaysAllowed);
  const key = draft.sel === 'weekend' ? 'weekend' : 'school', most = draft[key];
  const set = (name, value) => change(() => { draft.group = { ...draft.group, [name]: value }; });
  return [subpage('times', g.name, tile(...lookOfGroup(g))),
    h('p', { class: 'sum', 'aria-live': 'polite' }, groupWords()),
    !g.alwaysAllowed && [weekEditor(tr('Closed all day. You can still give more time.')),
      draft.sel === 'pick' ? h('p', { class: 'quiet' }, tr('The daily limit is under School days and Weekends.'))
        : h('section', { class: 'card steps-card' }, switchRow('limit', draft.sel === 'weekend' ? tr('Daily limit at weekends') : tr('Daily limit on school days'), most ? tr('However much of the time above is left.') : tr('No limit in the times above.'), !!most, change(() => { draft[key] = most ? 0 : 90; })),
          most > 0 && stepper('most', tr('At most'), shortTime(most), most > STEP && (() => { draft[key] = down(most); }), most < ALL && (() => { draft[key] = Math.min(ALL, up(most)); })))],
    h('section', { class: 'card list' },
      switchRow('always', tr('Allowed at any time'), tr('Its times and limits don’t count then.'), g.alwaysAllowed, change(() => { const on = !g.alwaysAllowed; draft.group = { ...g, alwaysAllowed: on, allowInHomework: g.allowInHomework ?? g.alwaysAllowed }; })),
      switchRow('in-homework', tr`${g.name} during homework`, (g.allowInHomework ?? g.alwaysAllowed) ? tr('Works in homework mode too.') : tr('Closed in homework mode.'), g.allowInHomework ?? g.alwaysAllowed, set('allowInHomework', !(g.allowInHomework ?? g.alwaysAllowed))),
      !g.alwaysAllowed && others.length > 0 && line('copy', null, tr('Use these times for another group'), copies.size ? tr`Also for ${list(others.filter(o => copies.has(o.id)).map(o => lower(o.name)))}` : null, () => chooseCopies(others)),
      line('rename', null, tr('Change the name'), null, () => askName(tr('Change the name'), g.name, tr('Use this name'), name => { draft.group = { ...draft.group, name }; redraw(); })),
      !draft.isNew && base.now.groups.length > 1 && h('button', { class: 'link danger', 'data-key': 'delete-group', onclick: busy(() => remove(g)) }, tr`Delete ${g.name}`)),
    saveBar(() => tr`${draft.group.name} times saved.`)];
}

function chooseCopies(others) {
  sheet(tr('Use these times for'), h('form', { onsubmit: e => {
    e.preventDefault();
    draft.copies = new Set(others.filter(o => e.target.elements[`g-${o.id}`].checked).map(o => o.id));
    closeSheet();
    redraw();
  } }, h('p', { class: 'quiet' }, tr('Their own times and daily limits are replaced when you save.')),
    others.map(o => h('label', { class: 'radio' }, h('input', { type: 'checkbox', name: `g-${o.id}`, checked: draft.copies.has(o.id) }), h('b', {}, o.name))), h('button', { class: 'primary' }, tr('Done'))));
}

async function remove(g) {
  const mine = draft, { base } = mine;
  if (!await certain(tr`Delete ${g.name}?`, base.now.groups.find(o => o.id === g.id).alwaysAllowed ? tr('Apps and websites in it stay allowed at any time.') : tr('Apps and websites in it are blocked until you put them in another group.'), tr('Delete it'))) return;
  if (await saveRules(base, { groups: base.now.groups.filter(o => o.id !== g.id) }, tr`${g.name} is deleted.`)) { forgetDraft(); show('times'); } else startAgain(mine, { groups: 1 });
}

// ---------- Homework ----------

const editHomework = () => {
  const own = openRules().now.homework;
  begin('homework', { screen: 'homework', on: !!own?.on, week: toWeek(own?.schedule ?? [{ days: SCHOOL, start: '16:00:00', end: '18:00:00' }]), works: new Map() });
};
export function homework() {
  if (draft?.kind !== 'homework') return times();
  const { on, week, works, base } = draft, days = chosenDays(), at = days.length && week[days[0]];
  const words = !on ? tr('Homework mode only runs when you start it.') : !days.length ? tr('Choose the days to change.') : days.some(d => !same(week[d], at)) ? tr`${onDays()} the times aren’t the same each day.`
    : at.length ? tr`${onDays()} homework mode starts by itself ${toAdd(at).join(tr(', then '))}.` : tr`${onDays()} homework mode doesn’t start by itself.`;
  return [subpage('times', tr('Homework'), tile('book', 'blue')),
    h('p', { class: 'sum', 'aria-live': 'polite' }, words),
    h('section', { class: 'card list' }, switchRow('homework-on', tr('Start at set times'), tr('It doesn’t start by itself in holidays. You can always start it on Home.'), on, change(() => { draft.on = !on; }))),
    on && weekEditor(tr('No homework time on these days.')),
    h('section', { class: 'card list' }, h('h2', {}, tr('What works during homework')), h('p', { class: 'quiet' }, tr('Always-allowed apps do. For one app or website, open it under Apps & sites.')),
      base.now.groups.map(g => { const yes = works.get(g.id) ?? g.allowInHomework ?? g.alwaysAllowed; return switchRow(`works-${g.id}`, g.name, yes ? tr('Works') : tr('Closed'), yes, change(() => { works.set(g.id, !yes); if (!yes === (g.allowInHomework ?? g.alwaysAllowed)) works.delete(g.id); })); })),
    saveBar(() => tr('Homework times saved.'), () => draft.on && !draft.week.some(d => d.length) ? tr('Add a homework time, or turn the set times off.') : null)];
}

// ---------- When the PC can be used ----------

const editHours = () => {
  const own = openRules().now.hours;
  begin('hours', { screen: 'hours', on: !!own?.on, week: toWeek(own?.schedule ?? [{ days: WEEK, start: '09:00:00', end: '21:00:00' }]) });
};
export function hours() {
  if (draft?.kind !== 'hours') return times();
  const { on, week } = draft, days = chosenDays(), at = days.length && week[days[0]];
  const words = !on ? tr`${who()} can use the PC at any time.` : !days.length ? tr('Choose the days to change.') : days.some(d => !same(week[d], at)) ? tr`${onDays()} the times aren’t the same each day.`
    : at.length ? tr`${onDays()} ${whoInside()} can use the PC ${toAdd(at).join(tr(', then '))}. Outside that, the account is locked.` : tr`${onDays()} ${whoInside()} can’t use the PC, unless you give more time.`;
  return [subpage('times', tr('When the PC can be used'), tile('pc', 'teal')),
    h('p', { class: 'sum', 'aria-live': 'polite' }, words),
    h('section', { class: 'card list' }, switchRow('hours-on', tr('Only at set times'), tr('For the accounts FocusCollie limits. Games and work that are open stay open behind the lock.'), on, change(() => { draft.on = !on; }))),
    on && weekEditor(tr('Locked all day.')),
    saveBar(() => tr('The times for the PC are saved.'), () => draft.on && !draft.week.some(d => d.length) ? tr('Add at least one time when the PC can be used.') : null)];
}

// ---------- Rewards ----------

const READY = [['GO 4 Schools', ['go4schools.com']], ['Sparx', ['sparx-learning.com', 'sparxmaths.uk', 'sparxmaths.com', 'sparxreader.com', 'sparxscience.com', 'sparxhomework.uk', 'sparx.co.uk']]]; // As Rewards.Websites.
const editRewards = () => {
  const { rewards: own, groups } = openRules().now;
  begin('rewards', { screen: 'rewards', plan: own ?? { on: false, sites: [], earnMinutes: 60, rewardMinutes: 20, maxMinutesADay: 60, groupId: groups.find(g => !g.alwaysAllowed)?.id ?? '', automatic: false } });
};
export function rewards() {
  if (draft?.kind !== 'rewards') return times();
  const { plan, base } = draft, groups = base.now.groups.filter(g => !g.alwaysAllowed), paid = groups.find(g => g.id === plan.groupId);
  const set = more => () => { draft.plan = { ...draft.plan, ...more }; };
  const ready = READY.filter(([, sites]) => sites.every(s => plan.sites.includes(s))), single = plan.sites.filter(s => !ready.some(([, sites]) => sites.includes(s)));
  const step = (key, label, name, by, least, most) => stepper(key, label, shortTime(plan[name]), plan[name] > least && set({ [name]: Math.max(least, down(plan[name], by)) }), plan[name] < most && set({ [name]: Math.min(most, up(plan[name], by)) }));
  const siteRow = (name, sites) => h('div', { class: 'line' }, h('span', { class: 'grow' }, h('b', {}, name)), h('button', { class: 'link danger', 'aria-label': tr`Remove ${name}`, 'data-key': `not-${sites[0]}`, onclick: change(set({ sites: plan.sites.filter(s => !sites.includes(s)) })) }, tr('Remove')));
  return [subpage('times', tr('Rewards'), tile('star', 'amber')),
    h('p', { class: 'sum', 'aria-live': 'polite' }, plan.on && paid ? `${tr`${long(plan.earnMinutes)} on revision websites earns ${long(plan.rewardMinutes)} of ${lower(paid.name)}, up to ${long(plan.maxMinutesADay)} a day.`} ${plan.automatic ? tr`${who()} gets it without asking you.` : tr('You say yes each time.')}` : tr('Revision doesn’t earn extra time.')),
    h('section', { class: 'card list' }, switchRow('rewards-on', tr('Extra time for revision'), now().enabled && base.now.websites.on ? tr('FocusCollie only counts the time, not what was done.') : tr('It needs the website rules to be on, under Settings, Safer browsing.'), plan.on, change(set({ on: !plan.on })))),
    plan.on && [h('section', { class: 'card steps-card' }, step('earn', tr('Revision'), 'earnMinutes', 15, 5, 480), step('get', tr('Earns'), 'rewardMinutes', 5, 5, 240), step('cap', tr('At most a day'), 'maxMinutesADay', 10, 10, 720)),
      h('fieldset', { class: 'chips' }, h('legend', {}, tr('Extra time for')), groups.map(g => h('button', { class: g.id === plan.groupId ? 'chip on' : 'chip', 'aria-pressed': String(g.id === plan.groupId), 'data-key': `for-${g.id}`, onclick: change(set({ groupId: g.id })) }, g.name))),
      h('section', { class: 'card list' }, h('h2', {}, tr('Websites that count')), !plan.sites.length && h('p', { class: 'quiet' }, tr('None yet. Add at least one.')),
        ready.map(([name, sites]) => siteRow(name, sites)), single.map(s => siteRow(s, [s])),
        line('add-revision', tile('add', 'grey'), tr('Add a website'), null, addRevision)),
      h('section', { class: 'card list' }, switchRow('automatic', tr('Give it without asking me'), plan.automatic ? tr('Extra time is ready as soon as it’s earned.') : tr('You get a request to say yes to.'), plan.automatic, change(set({ automatic: !plan.automatic }))))],
    saveBar(() => tr('Rewards saved.'), () => !draft.plan.on ? null : !draft.plan.sites.length ? tr('Choose at least one website that counts as revision.') : !groups.some(g => g.id === draft.plan.groupId) ? tr('Choose what the extra time is for.')
      : draft.plan.maxMinutesADay < draft.plan.rewardMinutes ? tr('The most in a day is less than one reward.') : null)];
}
function addRevision() {
  const error = h('p', { class: 'error', role: 'alert' });
  const add = sites => { closeSheet(); draft.plan = { ...draft.plan, sites: [...new Set([...draft.plan.sites, ...sites])] }; redraw(); };
  const offer = READY.filter(([, sites]) => !sites.every(s => draft.plan.sites.includes(s)));
  sheet(tr('Add a website'), [offer.length > 0 && h('ul', { class: 'pick' }, offer.map(([name, sites]) => h('li', {}, h('button', { onclick: () => add(sites) }, name)))),
    h('form', { novalidate: true, onsubmit: e => {
      e.preventDefault();
      const site = siteTyped(e.target.elements.site.value);
      if (!site) { error.textContent = tr('Type a website, such as bbc.co.uk/bitesize.'); return; }
      add([site]);
    } }, siteField(tr('Another website'), 'bbc.co.uk/bitesize'), error, h('button', { class: 'primary' }, tr('Add it')))]);
}
const siteField = (label, example) => h('label', { class: 'field' }, label, h('input', { name: 'site', inputmode: 'url', autocomplete: 'off', autocapitalize: 'none', autocorrect: 'off', spellcheck: 'false', placeholder: example }));
/** "bbc.co.uk/bitesize" from a pasted address. The PC checks it again. */
const siteTyped = text => { const site = text.trim().toLowerCase().replace(/^https?:\/\//, '').replace(/^www\./, '').replace(/[?#].*$/, '').replace(/\/+$/, ''); return /^[^\s./]+(\.[^\s./]+)+(\/\S*)?$/.test(site) ? site : null; };

// ---------- Holidays ----------

const MOST_DAYS = 70; // SpecialDays.MaxLength.
export function holidays() {
  const problem = notReady();
  const top = [subpage('times', tr('Holidays'), tile('sun', 'orange')), h('p', { class: 'sum' }, tr('On these days the weekend times count, and homework mode doesn’t start by itself.'))];
  if (problem) return [...top, problem];
  const days = current(openRules().now.holidays);
  return [...top,
    h('section', { class: 'card list' }, !days.length && h('p', { class: 'quiet' }, tr('None yet. Add the next school holiday, or one day such as a birthday.')),
      days.map(d => h('div', { class: 'line' }, h('span', { class: 'grow' }, h('b', {}, d.name), h('small', {}, holidayWords(d))), h('button', { class: 'link danger', 'aria-label': tr`Remove ${d.name}`, 'data-key': `holiday-${d.id}`, onclick: busy(async () => {
        const base = openRules();
        if (await confirm(tr`Remove ${d.name}?`, tr('The usual times count on those days again.'), tr('Remove it')) && await sure(tr('Remove it?'), tr('This changes the times on those days.'), tr('Remove it'), false)) await saveRules(base, { holidays: base.now.holidays.filter(o => o.id !== d.id) }, tr`${d.name} is removed.`);
      }) }, tr('Remove'))))),
    h('button', { class: 'primary', 'data-key': 'add-holiday', onclick: addHoliday }, tr('Add a holiday'))];
}
function addHoliday() {
  const error = h('p', { class: 'error', role: 'alert' });
  const field = (name, label, more) => h('label', { class: 'field' }, label, h('input', { name, autocomplete: 'off', ...more }));
  sheet(tr('Add a holiday'), h('form', { novalidate: true, onsubmit: async e => {
    e.preventDefault();
    const base = openRules(), { from, to } = Object.fromEntries(new FormData(e.target)), last = to || from;
    const name = e.target.elements.name.value.trim().replace(/\s+/g, ' ') || (from === last ? tr('Day off') : tr('Holiday'));
    const kept = base.now.holidays.filter(d => d.to >= isoDay(pcTime() - 7 * 86_400_000)), clash = kept.find(d => d.from <= last && from <= d.to);
    error.textContent = !from ? tr('Choose the first day.') : last < from ? tr('The last day is before the first day.') : last < today() ? tr('Those days are already over.')
      : (dayOf(last) - dayOf(from)) / 86_400_000 >= MOST_DAYS ? many(MOST_DAYS, 'Choose up to {0} days at a time.', 'Choose up to {0} days at a time.') : dayOf(from) - pcTime() > 2 * 366 * 86_400_000 ? tr('Choose a day in the next two years.') : clash ? tr`Some of those days are already in “${clash.name}”. Remove that one first.` : '';
    if (error.textContent) return;
    closeSheet();
    if (!await sure(tr`Add ${name}?`, tr('The weekend times count on those days.'), tr('Add it'), false)) return;
    const day = { id: [...crypto.getRandomValues(new Uint8Array(4))].map(b => b.toString(16).padStart(2, '0')).join(''), name, from, to: last };
    await saveRules(base, { holidays: [...kept, day].sort((a, b) => a.from < b.from ? -1 : 1) }, tr`${name} is added.`);
  } }, field('name', tr('Name'), { maxlength: '40', placeholder: tr('February half-term') }), h('div', { class: 'two' }, field('from', tr('First day'), { type: 'date', min: today() }), field('to', tr('Last day'), { type: 'date', min: today() })),
    h('p', { class: 'quiet' }, tr('Leave the last day empty for one day.')), error, h('button', { class: 'primary' }, tr('Add it'))));
}

// ---------- Limits for one website ----------

export function limitsPage() {
  const top = [subpage('times', tr('Limits for one website'), tile('globe', 'grey')), h('p', { class: 'sum' }, tr('How long one website can be used each day, whatever group it’s in.'))];
  const problem = notReady();
  if (problem) return [...top, problem];
  const { siteLimits, websites } = openRules().now;
  return [...top, !websites.on && h('p', { class: 'note warn' }, tr('The website rules are off, so these limits don’t count. Turn them on under Settings, Safer browsing.')),
    siteLimits.length > 0 && h('section', { class: 'card list' }, siteLimits.map(l => line(`limit-${l.site}`, null, l.name, limitLine(l), () => limitSheet(l.site, l.name, l)))),
    h('button', { class: 'primary', 'data-key': 'add-limit', onclick: () => {
      const error = h('p', { class: 'error', role: 'alert' });
      sheet(tr('Which website?'), h('form', { novalidate: true, onsubmit: e => {
        e.preventDefault();
        const site = siteTyped(e.target.elements.site.value);
        if (!site) { error.textContent = tr('Type a website, such as youtube.com.'); return; }
        const known = (pc.data.sites?.sites ?? []).find(s => s.site === site || s.domains?.split(', ').includes(site));
        limitSheet(site, known?.name ?? site, siteLimits.find(l => l.site === site));
      } }, siteField(tr('Website'), 'youtube.com'), error, h('button', { class: 'primary' }, tr('Next'))));
    } }, tr('Add a website'))];
}

/** Sets, changes or removes a limit. Also opened from the website itself. */
export function limitSheet(site, name, own) {
  const target = pc;
  let [school, weekend] = own ? [limitOn(own, false), limitOn(own, true)] : [60, 60];
  const body = h('div', { class: 'limit' });
  const step = (key, label, value, set) => {
    const button = (glyph, words, to) => h('button', { type: 'button', class: 'round', 'aria-label': words === 'less' ? tr`${label}: less` : tr`${label}: more`, 'data-key': `${key}-${words}`, disabled: to < 0 || to > ALL, onclick: () => { set(to); fill(`${key}-${words}`); } }, icon(glyph));
    return h('div', { class: 'step', role: 'group', 'aria-label': label }, h('b', {}, label), h('div', {}, button('minus', 'less', down(value)), h('output', {}, value ? shortTime(value) : tr('No limit')), button('plus', 'more', up(value))));
  };
  const fill = focus => {
    body.replaceChildren(step('s', tr('School days'), school, v => { school = v; }), step('w', tr('Weekends'), weekend, v => { weekend = v; }),
      h('button', { class: 'primary', 'data-key': 'save-limit', onclick: busy(async () => {
        if (!school && !weekend) { toast(tr('Choose how long it can be used each day.'), true); return; }
        closeSheet();
        if (await sure(tr('Save this limit?'), tr`It counts on ${pcName(target)} straight away.`, tr('Save'), false)) await tell({ do: 'setSiteLimit', site, minutes: school, weekendMinutes: weekend === school ? undefined : weekend }, tr`The limit for ${name} is saved.`, target);
      }) }, tr('Save')),
      ...(own ? [h('button', { class: 'link danger centred', 'data-key': 'remove-limit', onclick: busy(async () => {
        closeSheet();
        if (await sure(tr('Remove this limit?'), tr`${name} then only goes by its group.`, tr('Remove it'))) await tell({ do: 'removeSiteLimit', site: own.site }, tr`${name} has no limit of its own now.`, target);
      }) }, tr('Remove the limit'))] : []));
    if (focus) body.querySelector(`[data-key="${focus}"]`)?.focus();
  };
  fill();
  sheet(tr`Time limit for ${name}`, body);
}
