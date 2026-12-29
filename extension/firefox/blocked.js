if (location.search === '?no-answer') {
  document.getElementById('why').textContent = 'FocusCollie isn’t answering, so websites can’t open yet. This page opens by itself once it does. If FocusCollie has been removed from this PC, close Firefox and open it again.';
}
try {
  const site = new URL(decodeURIComponent(location.hash.slice(1))).hostname.replace(/^www\./, '');
  if (site) {
    document.getElementById('site').textContent = site;
    document.title = `${site} is blocked`;
  }
} catch {
  // The page says "This website" instead.
}
