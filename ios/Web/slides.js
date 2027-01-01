// What FocusCollie is and how it works with the PC, for someone who found the app in a store. Shown when the app is first opened
// without a PC, and again from the connect screen and Settings. The words are the same in both stores' apps, so they only say
// "phone". Nothing here asks for anything: alerts, the camera and the fingerprint are asked for where they are used.
const PILL = (y, words, back, ink) => `<rect x="186" y="${y}" width="98" height="24" rx="12" fill="${back}"/><text x="235" y="${y + 16.5}" text-anchor="middle" font-size="11.5" font-weight="650" fill="${ink}">${words}</text>`;
const ROW = (y, name, colour, mark) => `<rect x="36" y="${y}" width="30" height="30" rx="8" fill="${colour}"/><path transform="translate(${39},${y + 3})" d="${mark}" fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/><text x="78" y="${y + 20}" font-size="14" font-weight="600">${name}</text>`;
const GAME = 'M7 8h10a4 4 0 0 1 4 4v2a3 3 0 0 1-5.5 1.5h-7A3 3 0 0 1 3 14v-2a4 4 0 0 1 4-4zM8 10.5v3M6.5 12h3M16 12h.01';
const PAGE = 'M7 3.5h7l3.5 3.5v13.5H7zM9.5 11h5.500M9.5 15h5.5';
const PLAY = 'M4 6h16v12H4zM10.5 9.500v5l4-2.500z';
/** A PC's screen on its stand, with what is on it. */
const PC = (x, y, w, tall, inside) => `<g transform="translate(${x},${y})"><path d="M${w / 2 - 14} ${tall}h28l5 18h-38z" fill="#B8C7C5"/><rect x="${w / 2 - 34}" y="${tall + 16}" width="68" height="6" rx="3" fill="#7C8C8B"/><rect width="${w}" height="${tall}" rx="9" fill="#1F2A2A"/><rect x="6" y="6" width="${w - 12}" height="${tall - 12}" rx="4" fill="#fff"/>${inside}</g>`;
const PHONE = (x, y, w, tall, inside) => `<g transform="translate(${x},${y})"><rect width="${w}" height="${tall}" rx="14" fill="#1F2A2A"/><rect x="5" y="5" width="${w - 10}" height="${tall - 10}" rx="10" fill="#fff"/><rect x="${w / 2 - 11}" y="10" width="22" height="4" rx="2" fill="#1F2A2A"/>${inside}</g>`;
const SHIELD = (x, y, size) => `<image href="icons/shield.svg" x="${x}" y="${y}" width="${size}" height="${size}"/>`;

const SLIDES = [
  { title: 'Homework first. Games later.',
    words: ['Hello, and welcome. I’m a parent too, and I made this for my own family, because homework and games on the same PC don’t mix very well.', 'This app is the remote control. A free program on your child’s Windows PC keeps games and distracting websites closed while they work, and you decide what is allowed, and when.'],
    picture: `<rect x="20" y="16" width="280" height="188" rx="12" fill="#fff" stroke="#DDE4E3"/>${SHIELD(34, 25, 20)}<text x="61" y="40" font-size="13" font-weight="650" fill="#0B5E58">Sam’s PC</text><path d="M20 54h280M36 102h248M36 150h248" stroke="#DDE4E3"/>
      ${ROW(63, 'Homework', '#2563EB', PAGE)}${PILL(66, 'Always allowed', '#DCFCE7', '#166534')}${ROW(111, 'Games', '#7C3AED', GAME)}${PILL(114, 'After 4 pm', '#FEF3C7', '#92400E')}${ROW(159, 'Videos', '#DB2777', PLAY)}${PILL(162, 'Blocked', '#FFE4E6', '#9F1239')}` },
  { title: 'Your phone and their PC',
    words: ['The program on the PC does the blocking. With this app you can change what is allowed from the sofa, or from work.', 'They talk to each other over the internet, and it stays in the family. Only your phone and that PC can read it.'],
    picture: `${PC(18, 34, 150, 104, SHIELD(51, 27, 48))}<path d="M178 92h44" stroke="#0F766E" stroke-width="3" stroke-linecap="round" stroke-dasharray="1 8"/><path d="M182 84l-8 8 8 8M218 84l8 8-8 8" fill="none" stroke="#0F766E" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
      ${PHONE(234, 24, 70, 134, SHIELD(18, 48, 34))}<text x="93" y="188" text-anchor="middle" font-size="14" font-weight="600">Your child’s PC</text><text x="269" y="188" text-anchor="middle" font-size="14" font-weight="600">Your phone</text>` },
  { title: '“Can I have a bit longer?”',
    words: ['If your child would like more time, they can ask from the PC. It comes to your phone, and you can say yes, or not just now.', 'You can also start homework mode, lock the PC when dinner is ready, and see which apps they have been using.'],
    picture: `${PC(14, 52, 132, 92, '<text x="66" y="34" text-anchor="middle" font-size="12" font-weight="650">Games are closed</text><rect x="20" y="48" width="92" height="25" rx="7" fill="#0F766E"/><text x="66" y="64.5" text-anchor="middle" font-size="11" font-weight="650" fill="#fff">Ask for 30 min</text>')}<path d="M155 98h14M165 91l8 7-8 7" fill="none" stroke="#0F766E" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
      ${PHONE(184, 8, 120, 204, '<rect x="41" y="28" width="38" height="38" rx="11" fill="#E3F6EE"/><path d="M60 36a11 11 0 1 0 .01 0zM60 41v6l4 2.5" fill="none" stroke="#0F766E" stroke-width="2.2" stroke-linecap="round"/><text x="60" y="87" text-anchor="middle" font-size="12" font-weight="700">Sam asked for</text><text x="60" y="104" text-anchor="middle" font-size="12" font-weight="700">30 min of games</text><rect x="14" y="120" width="92" height="28" rx="8" fill="#0F766E"/><text x="60" y="138" text-anchor="middle" font-size="12" font-weight="650" fill="#fff">Allow 30 min</text><rect x="14.5" y="156.5" width="91" height="27" rx="8" fill="#fff" stroke="#7C8C8B"/><text x="60" y="174" text-anchor="middle" font-size="12" font-weight="650">Not now</text>')}` },
  { title: 'Let’s start with the PC',
    words: ['This app needs the program on the PC before it can help, so please pop over to your child’s PC first. Go to focuscollie.uk there, press Download and install it.', 'Then come back here, and I’ll show you how to connect the two by scanning a code. It’s all free, and there are no adverts.'],
    picture: `${PC(14, 34, 186, 124, '<path d="M6 10a4 4 0 0 1 4-4h166a4 4 0 0 1 4 4v24H6z" fill="#EEF2F2"/><circle cx="17" cy="20" r="3" fill="#B8C7C5"/><circle cx="27" cy="20" r="3" fill="#B8C7C5"/><rect x="38" y="11" width="134" height="18" rx="9" fill="#fff"/><text x="48" y="24" font-size="12" font-weight="650" fill="#0B5E58">focuscollie.uk</text>' + SHIELD(78, 42, 30) + '<rect x="40" y="80" width="106" height="28" rx="8" fill="#0F766E"/><path d="M56 88v9M52 93l4 4 4-4M51 101h10" fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/><text x="101" y="98" text-anchor="middle" font-size="12" font-weight="650" fill="#fff">Download</text>')}
      ${PHONE(222, 34, 82, 146, '<path d="M18 62V50h12M52 50h12v12M64 84v12H52M30 96H18V84" fill="none" stroke="#0F766E" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/><rect x="26" y="58" width="6" height="6"/><rect x="32" y="58" width="6" height="6"/><rect x="44" y="58" width="6" height="6"/><rect x="50" y="58" width="6" height="6"/><rect x="26" y="64" width="6" height="6"/><rect x="38" y="64" width="6" height="6"/><rect x="32" y="70" width="6" height="6"/><rect x="38" y="70" width="6" height="6"/><rect x="50" y="70" width="6" height="6"/><rect x="26" y="76" width="6" height="6"/><rect x="44" y="76" width="6" height="6"/><rect x="26" y="82" width="6" height="6"/><rect x="32" y="82" width="6" height="6"/><rect x="44" y="82" width="6" height="6"/><rect x="50" y="82" width="6" height="6"/>')}<text x="107" y="206" text-anchor="middle" font-size="13" font-weight="600">1. Install on the PC</text><text x="263" y="206" text-anchor="middle" font-size="13" font-weight="600">2. Scan the code</text>` },
];

/** tools: what app.js draws with, and where to go afterwards. connects: that is the screen for connecting a PC. */
export function showSlides(tools, at = 0) {
  const { page, title, h, icon, done, connects } = tools;
  const to = next => showSlides(tools, next);
  const slide = SLIDES[at];
  const last = at === SLIDES.length - 1;
  const picture = new DOMParser().parseFromString(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 220" aria-hidden="true" fill="#1F2A2A">${slide.picture}</svg>`, 'image/svg+xml').documentElement;
  const content = h('div', { class: 'slides' },
    h('div', { class: 'split' }, at ? h('button', { class: 'link back', onclick: () => to(at - 1) }, icon('back'), 'Back') : h('span'),
      !last && h('button', { class: 'link', onclick: done }, 'Skip')),
    h('div', { class: 'picture' }, picture),
    title(slide.title),
    slide.words.map(words => h('p', {}, words)),
    h('div', { class: 'next' },
      h('p', { class: 'dots', role: 'img', 'aria-label': `${at + 1} of ${SLIDES.length}` }, SLIDES.map((_, i) => h('span', { class: i === at ? 'on' : '' }))),
      last ? h('button', { class: 'primary', onclick: done }, connects ? 'Connect to your child’s PC' : 'Done') : h('button', { class: 'primary', onclick: () => to(at + 1) }, 'Next')));
  let from = null;
  content.addEventListener('touchstart', e => { from = e.touches.length === 1 ? e.touches[0] : null; }, { passive: true });
  content.addEventListener('touchend', e => {
    if (!from) return;
    const x = e.changedTouches[0].clientX - from.clientX, y = e.changedTouches[0].clientY - from.clientY;
    if (Math.abs(x) < 50 || Math.abs(x) < 2 * Math.abs(y)) return;
    if (x < 0 && !last) to(at + 1); else if (x > 0 && at) to(at - 1);
  });
  page(content);
}
