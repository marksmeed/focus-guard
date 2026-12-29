// A PC that isn't there, for looking round before a real one is connected. It does what it is told, only on this page, and
// starts again as it was each time the app is opened. The shapes are those of PhoneSnapshots in the PC's code.
export const MADE_UP = 'made-up';
const CHILD = 'Sam';

const ago = minutes => new Date(Date.now() - minutes * 60_000).toISOString();
const ahead = minutes => ago(-minutes);
/** Today or tomorrow at this hour, whichever is next. */
const nextAt = hour => {
  const at = new Date();
  if (at.getHours() >= hour) at.setDate(at.getDate() + 1);
  at.setHours(hour, 0, 0, 0);
  return at.toISOString();
};
const localDay = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
function weekFrom(back) {
  const monday = new Date();
  monday.setDate(monday.getDate() - (monday.getDay() + 6) % 7 - 7 * back);
  const sunday = new Date(monday);
  sunday.setDate(sunday.getDate() + 6);
  return { from: localDay(monday), to: localDay(sunday), timeFrom: localDay(monday) };
}

export function makeUp() {
  const id = (n, name, exe, group, groupId) => ({ id: `app${n}`, name, exe, group, groupId, ...(group ? {} : { group: 'Blocked', isNew: true }) });
  const site = (domain, name, group, groupId) => ({ site: domain, name, domains: domain, group, groupId, rule: `site:${domain}` });
  return {
    id: MADE_UP, madeUp: true, phone: 'phone1', have: {}, v: {}, seenAt: Date.now(),
    data: {
      now: {
        pc: 'SAM-PC', child: CHILD, enabled: true, mode: 'Normal', unlocks: [], results: [], maxMinutes: 1440, version: '0.10.0', defaultGroup: 'Blocked',
        requests: [{ rule: 'minecraft', name: 'Minecraft', minutes: 30, at: ago(3) }],
        groups: [{ id: 'games', name: 'Games', limit: 120, used: 45 }, { id: 'videos', name: 'Videos', limit: 60, used: 20 }, { id: 'school', name: 'School', always: true, homework: true, used: 80 }],
        closedNow: [{ name: 'Games', opens: nextAt(16) }], next: { name: 'Games', opens: true, at: nextAt(16) },
        parentLock: { on: false, canEnd: true }, pinOff: false, pinWays: { email: 'p•••@example.com', word: false, authenticator: false },
        phones: [{ id: 'phone1', name: 'My iPhone', you: true, alerts: false, changes: true, week: true, away: true }],
        changes: { count: 0 }, update: 'Up to date.',
        weeks: {
          this: { ...weekFrom(0), groups: [{ name: 'School', minutes: 260 }, { name: 'Games', minutes: 190 }, { name: 'Videos', minutes: 75 }], appsClosed: 9, sitesClosed: 4, apps: [{ name: 'Roblox', times: 5 }, { name: 'Steam', times: 3 }], asked: 6, allowed: 4, declined: 1 },
          last: { ...weekFrom(1), groups: [{ name: 'School', minutes: 540 }, { name: 'Games', minutes: 420 }, { name: 'Videos', minutes: 210 }], appsClosed: 17, sitesClosed: 11, apps: [{ name: 'Roblox', times: 9 }, { name: 'Discord', times: 4 }], asked: 9, allowed: 6, declined: 3 },
        },
      },
      apps: {
        apps: [id(1, 'Minecraft', 'Minecraft.Windows.exe', 'Scheduled', 'games'), id(2, 'Roblox', 'RobloxPlayerBeta.exe', 'Scheduled', 'games'), id(3, 'Microsoft Word', 'WINWORD.EXE', 'Always'),
          id(4, 'Google Chrome', 'chrome.exe', 'Always'), id(5, 'Scratch', 'Scratch 3.exe', 'Scheduled', 'school'), id(6, 'Discord', 'Discord.exe', 'Blocked'), id(7, 'Audacity', 'audacity.exe')],
        rules: [{ id: 'minecraft', name: 'Minecraft', kind: 'App', groupId: 'games' }, { id: 'roblox', name: 'Roblox', kind: 'App', groupId: 'games' }, { id: 'discord', name: 'Discord', kind: 'App' }, { id: 'site:youtube.com', name: 'YouTube', kind: 'Site', groupId: 'videos' }],
      },
      sites: {
        on: true, defaultGroup: 'Blocked', otherBrowsers: [], otherBrowsersBlocked: true, firefox: true, lists: [],
        sites: [site('bbc.co.uk', 'BBC', 'Always'), site('wikipedia.org', 'Wikipedia', 'Always'), site('youtube.com', 'YouTube', 'Scheduled', 'videos')],
      },
      activity: {
        items: [
          { at: ago(3), kind: 'Asked', name: 'Minecraft', detail: '30 minutes' },
          { at: ago(5), kind: 'Blocked', name: 'Roblox', detail: 'Not allowed now', rule: 'roblox' },
          { at: ago(41), kind: 'Blocked', name: 'Discord', detail: 'Not allowed now', rule: 'discord' },
          { at: ago(95), kind: 'SignedIn', name: CHILD },
          { at: ago(1500), kind: 'Allowed', name: 'YouTube', detail: '30 minutes, from My iPhone' },
        ],
      },
    },
  };
}

export async function startMadeUp() {
  localStorage.madeUp = 'yes';
  return makeUp();
}

/** What a real PC would send by itself: extra time runs out. */
export function madeUpNews(pc) {
  const now = pc.data.now;
  pc.seenAt = Date.now();
  now.unlocks = now.unlocks.filter(u => new Date(u.until) > new Date());
  if (now.until && new Date(now.until) <= new Date()) Object.assign(now, { mode: 'Normal', until: undefined });
  return ['now'];
}

const nameOf = (pc, rule) => pc.data.apps.rules.find(r => r.id === rule)?.name ?? (rule === '*unlisted*' ? 'Other apps and sites' : rule.replace(/^(site|\*unlisted\*):/, ''));
/** Each takes the PC's data and the command. Anything else is answered with why it can't. */
const DOES = {
  startOverride(pc, { kind, minutes, rule, rules = [rule] }) {
    const { now } = pc.data;
    if (kind !== 'UnlockItem') { Object.assign(now, { mode: kind, until: ahead(minutes) }); note(pc, 'Allowed', kind === 'HomeworkMode' ? 'Homework mode' : 'Everything', minutes); return; }
    now.unlocks = [...now.unlocks.filter(u => !rules.includes(u.rule)), ...rules.map(r => ({ rule: r, name: nameOf(pc, r), until: ahead(minutes) }))];
    now.requests = now.requests.filter(r => !rules.includes(r.rule));
    for (const r of rules) note(pc, 'Allowed', nameOf(pc, r), minutes);
  },
  clearOverrides: ({ data }) => Object.assign(data.now, { mode: 'Normal', until: undefined, unlocks: [] }),
  declineRequest(pc, { rule, rules = [rule] }) {
    pc.data.now.requests = pc.data.now.requests.filter(r => !rules.includes(r.rule));
    for (const r of rules) note(pc, 'Declined', nameOf(pc, r));
  },
  setParentLock({ data: { now } }, { on, endMinutes }) {
    now.parentLock = on ? { ...now.parentLock, on, at: now.parentLock.at ?? ago(0), until: endMinutes ? ahead(endMinutes) : undefined } : { on: false, canEnd: true };
  },
  setPinAtPc: ({ data }, { on }) => { data.now.pinOff = !on; },
  setEnabled: ({ data }, { on }) => { data.now.enabled = on; },
  setDefaultGroup: ({ data }, { group }) => { data.now.defaultGroup = group; },
  setAppGroup: ({ data }, { app, group, groupId }) => Object.assign(data.apps.apps.find(a => a.id === app), { group, groupId, isNew: undefined }),
  setWebsites: ({ data }, { on }) => { data.sites.on = on; },
  setOtherBrowsers: ({ data }, { on }) => { data.sites.otherBrowsersBlocked = on; },
  setSiteDefault: ({ data }, { group }) => { data.sites.defaultGroup = group; },
  setSiteGroup({ data: { sites } }, { site, group, groupId }) {
    sites.sites = [...sites.sites.filter(s => s.site !== site), { name: site, ...sites.sites.find(s => s.site === site), site, group, groupId, rule: `site:${site}` }].sort((a, b) => a.site < b.site ? -1 : 1);
  },
  removeSite: ({ data: { sites } }, { rule }) => { sites.sites = sites.sites.filter(s => s.rule !== rule); },
  setPush: ({ data }, { push }) => { data.now.phones[0].alerts = !!push; },
  setChangeAlerts: ({ data }, { on }) => { data.now.phones[0].changes = on; },
  setWeekAlerts: ({ data }, { on }) => { data.now.phones[0].week = on; },
  setAwayAlerts: ({ data }, { on }) => { data.now.phones[0].away = on; },
  setPin() {},
  checkForUpdates() {},
};
function note(pc, kind, name, minutes) {
  pc.data.activity.items.unshift({ at: ago(0), kind, name, detail: minutes ? `${minutes} minutes, from My iPhone` : undefined });
}

let count = 0;
export async function madeUpAnswer(pc, command) {
  const id = `made-up-${++count}`;
  const act = DOES[command.do];
  act?.(pc, command);
  pc.data.now.results = [{ id, ok: !!act, error: act ? undefined : 'This PC is made up, so it can’t do that.' }];
  return id;
}
