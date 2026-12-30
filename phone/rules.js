// Several PCs with the same rules: finds what is different between two PCs and puts it in words, and packs rules for a PC.
// The PCs' own words are never relied on for this, because a child can have changed what one of them sends.

import { encode } from './link.js';

const FORMAT = 1; // SharedRules.Format.
/** In the order they are shown. The same names as in SharedRules.cs. */
const PARTS = [['groups', 'Times for app groups'], ['websites', 'Websites'], ['siteLimits', 'Daily limits for websites'], ['rewards', 'Extra time for revision'],
  ['hours', 'Account hours'], ['homework', 'Homework times'], ['holidays', 'Holidays'], ['notice', 'Warning before closing']];

/** Whether this app understands all of what a PC sent. If not, it can't show a parent what they would be saying yes to. */
export const understood = rules => rules?.format === FORMAT && !!rules.parts && PARTS.every(([key]) => key in rules.parts) && Object.keys(rules.parts).length === PARTS.length;

// ---------- Words ----------

const DAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
const list = words => words.length < 2 ? words[0] ?? '' : `${words.slice(0, -1).join(', ')} and ${words.at(-1)}`;
const long = m => m < 60 ? `${m} minutes` : [`${Math.floor(m / 60)} hour${m < 120 ? '' : 's'}`, m % 60 && `${m % 60} minutes`].filter(Boolean).join(' ');
const clock = t => t.slice(0, 5);
const onOff = on => on ? 'on' : 'off';

/** "Mon to Fri" or "Sat and Wed". */
function days(which) {
  const order = [...new Set(which)].map(d => (d + 6) % 7).sort((a, b) => a - b); // Monday first.
  const name = d => DAYS[(d + 1) % 7];
  if (order.length === 7) return 'every day';
  return order.length > 2 && order.at(-1) - order[0] === order.length - 1 ? `${name(order[0])} to ${name(order.at(-1))}` : list(order.map(name));
}
function times(schedule) {
  const together = new Map(); // The PC can keep one entry for each day.
  for (const w of schedule) {
    const key = `${clock(w.start)} to ${clock(w.end)}`;
    together.set(key, [...(together.get(key) ?? []), ...w.days]);
  }
  const lines = [...together].filter(([, d]) => d.length).map(([key, d]) => [Math.min(...d.map(x => (x + 6) % 7)), `${days(d)} ${key}`]).sort((a, b) => a[0] - b[0] || (a[1] < b[1] ? -1 : 1));
  return lines.length ? lines.map(l => l[1]).join(', ') : 'at no time';
}
const limit = x => {
  const weekday = x.dailyLimitMinutes || 0, weekend = x.weekendLimitMinutes ?? weekday;
  const words = m => m ? long(m) : 'no limit';
  return weekday === weekend ? (weekday ? `${long(weekday)} a day` : 'no daily limit') : `${words(weekday)} on school days, ${words(weekend)} at weekends`;
};
const date = d => new Date(`${d}T12:00:00`).toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' });

// ---------- What is different ----------

const homework = own => own === true ? ', allowed in homework mode' : own === false ? ', not in homework mode' : '';
function sorted(x, groups) {
  const group = groups.find(g => g.id === x.groupId);
  const where = x.group === 'Always' ? 'always allowed' : x.group === 'Scheduled' && group ? `${group.name} times` : 'blocked'; // As the PC does when its group is gone.
  return where + homework(x.allowInHomework);
}

/** Everything a parent could notice about each part, as [what it is about, how it is] with nothing left out. */
const say = {
  // An always allowed group opens every app that a PC has in it, so that has to be in words.
  groups: ({ groups }) => groups.map(g => [`group ${g.id}`, g.name, [g.alwaysAllowed ? 'always allowed, so every app in it works at any time' : times(g.schedule), !g.alwaysAllowed && limit(g),
    (g.allowInHomework ?? g.alwaysAllowed) ? 'works in homework mode' : 'not in homework mode', g.alwaysAllowed && `if that is turned off: ${times(g.schedule)}, ${limit(g)}`].filter(Boolean).join(', ')]),
  websites: ({ websites: w, groups }, names) => [
    ['on', 'Website rules', onOff(w.on)],
    ['unsorted', 'Unsorted websites', w.unsorted === 'Always' ? 'always allowed' : 'blocked'],
    ['browsers', 'Block other browsers', onOff(w.otherBrowsersBlocked ?? w.on)],
    ['safe', 'Safe search', onOff(w.safeSearch)],
    ['ai', 'Google without AI answers', onOff(w.noAiAnswers)],
    ['games', 'Block the browsers’ own games', onOff(w.browserGamesOff)],
    ...w.lists.map(l => [`list ${l.id}`, names[l.id] ?? l.id, sorted(l, groups)]),
    ...w.sites.map(s => [`site ${[...s.domains].sort().join(' ')}`, s.name, `${sorted(s, groups)} (${s.domains.join(', ')})`]),
  ],
  siteLimits: ({ siteLimits }) => siteLimits.map(l => [l.site, l.name, `${limit(l)} (${l.site})`]),
  rewards: ({ rewards: r, groups }) => [['plan', 'Extra time for revision', r?.on && groups.some(g => g.id === r.groupId) ? `${long(r.earnMinutes)} on ${list(r.sites)} earns ${long(r.rewardMinutes)} of ${groups.find(g => g.id === r.groupId).name}, at most ${long(r.maxMinutesADay)} a day, ${r.automatic ? 'without asking you' : 'once you say yes'}` : 'off']],
  hours: ({ hours }) => [['hours', 'Account hours', hours?.on ? times(hours.schedule) : 'off, so the account works at any time']],
  homework: ({ homework: h }) => [['times', 'Homework times', h?.on ? times(h.schedule) : 'off']],
  holidays: ({ holidays }) => holidays.map(d => [`${d.from} ${d.to}`, d.name, d.from === d.to ? date(d.from) : `${date(d.from)} to ${date(d.to)}`]),
  notice: ({ notice }) => [['notice', 'Warning before closing', `${notice} minutes`]],
};
const MISSING = { groups: 'not there', siteLimits: 'no daily limit', holidays: 'not a holiday' };

/**
 * What would change on a PC with these rules if it had the others: [{ key, name, lines: [{ name, was, becomes }] }].
 * Only parts with a difference are in it.
 * @param names What the ready-made groups of websites are called, by id.
 */
export function differences(now, others, names = {}) {
  return PARTS.map(([key, name]) => {
    if (key === 'groups') return { key, name, lines: groupLines(now, others) };
    const was = say[key](now, names), becomes = say[key](others, names);
    const missing = what => key === 'websites' ? (what.startsWith('list ') ? 'as FocusCollie starts it' : 'not on the list') : MISSING[key];
    const lines = [];
    const add = (what, title, a, b) => { if (a !== b) lines.push({ name: title, was: a ?? missing(what), becomes: b ?? missing(what) }); };
    for (const [what, title, words] of becomes) {
      const old = was.find(w => w[0] === what);
      add(what, title, old && (old[1] === title ? old[2] : `called “${old[1]}”, ${old[2]}`), words);
    }
    for (const [what, title, words] of was) {
      if (!becomes.some(b => b[0] === what)) add(what, title, words, undefined);
    }
    return { key, name, lines };
  }).filter(p => p.lines.length);
}

const sameName = (a, b) => a.name.trim().toLowerCase() === b.name.trim().toLowerCase();
/** What a group is on a PC with these. The same as SharedRules.Same. */
function counterpart(old, groups) {
  const same = groups.find(g => g.id === old.id);
  return same && sameName(same, old) ? same : groups.find(g => sameName(g, old)) ?? same;
}
/** A line for each group on the PC, because its apps go where the group goes, and then one for each new group. */
function groupLines(now, others) {
  const words = g => say.groups({ groups: [g] })[0][2];
  const lines = [], used = new Set();
  for (const old of now.groups) {
    const next = counterpart(old, others.groups);
    if (!next) { // As SharedRules.UseGroups leaves its apps.
      lines.push({ name: old.name, was: words(old), becomes: `not there, so the apps in it ${old.alwaysAllowed ? 'stay always allowed' : 'are blocked'}` });
      continue;
    }
    used.add(next);
    const was = words(old), becomes = `${next.name === old.name ? '' : `called “${next.name}”, `}${words(next)}`;
    if (was !== becomes) lines.push({ name: old.name, was, becomes });
    else if (next.id !== old.id) lines.push({ name: old.name, was: 'a group of its own', becomes: 'the same group on both PCs' }); // Made separately on each.
  }
  for (const g of others.groups) if (!used.has(g)) lines.push({ name: g.name, was: MISSING.groups, becomes: words(g) });
  return lines;
}

/**
 * One PC's websites, or its extra time for revision, for a PC that has these groups. The PCs may have given the same group
 * different ids. What was for a group that isn't there is blocked, or off, and is shown to the parent as that.
 */
export function fit(key, value, own, groups) {
  const to = id => { const old = own.find(g => g.id === id); return old && counterpart(old, groups); };
  const move = x => {
    if (x.group !== 'Scheduled') return x;
    const group = to(x.groupId);
    return group ? { ...x, groupId: group.id } : { ...x, group: 'Blocked', groupId: null };
  };
  if (key === 'websites') return { ...value, sites: value.sites.map(move), lists: value.lists.map(move) };
  if (key === 'rewards' && value?.on) {
    const group = to(value.groupId);
    return group && !group.alwaysAllowed ? { ...value, groupId: group.id } : { ...value, on: false };
  }
  return value;
}

/** Which PC's change to a part is the newest, or null when nobody changed it. Only for what is chosen at first. */
export function newest(key, pcs) {
  const at = p => Date.parse(p.data.rules.changed?.[key] ?? '') || 0;
  const last = pcs.reduce((a, b) => at(b) > at(a) ? b : a);
  return at(last) ? last : null;
}

// ---------- For the PC ----------

export async function pack(parts) {
  const zip = new Blob([JSON.stringify({ format: FORMAT, parts })]).stream().pipeThrough(new CompressionStream('gzip'));
  return encode(await new Response(zip).arrayBuffer());
}
export const canPack = () => 'CompressionStream' in window;
