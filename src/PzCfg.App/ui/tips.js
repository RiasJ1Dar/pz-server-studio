'use strict';
// Tooltips: a small window with an arrow next to a control, in place of the system's own.
//   title="…"          the text (what is known only now: a path, a reason a button is off);
//   data-tip="<key>"   a text from i18n for a button; its own label becomes the heading.
// Shown on hover, on keyboard focus and on a click on something that does nothing by itself (a badge); that one stays until closed.
// The first visit to a page also shows one hint about what is not obvious there.
window.Tips = (() => {
  const { t, el, icon } = window.App;
  const WAIT = 450, NEXT = 80, GRACE = 100;
  const SEL = '[title]:not([title=""], iframe, option), [data-tip]';
  const CONTROL = 'button, a, input, select, textarea, label, summary, [role=option], [role=tab], [role=radio]';
  const cur = { at: null, box: null, pinned: false, title: null, away: [] };
  const mouse = { x: -1, y: -1 };
  let wanted = null, timer = 0, closing = 0, closedAt = 0, keyboard = false, quiet = null;

  // ---------- what a tip says ----------
  const clean = s => (s ?? '').replace(/\s+/g, ' ').trim();
  const label = n => clean(n.dataset.tipHead || (n.matches('select, input') ? n.getAttribute('aria-label') || n.placeholder
    : n.innerText || n.textContent) || n.getAttribute('aria-label')).replace(/…$/, '');
  function words(n) {
    const own = n.getAttribute('title');
    const text = own || (n.dataset.tip ? t(n.dataset.tip) : '');
    if (!text) return null;
    const name = clean(n.innerText);
    // A path that is on the screen in full needs no copy of itself.
    if (own && clean(text) === name && n.scrollWidth <= n.clientWidth + 1) return null;
    const head = n.dataset.tip || n.matches('button') && name ? label(n) : '';
    return { head: head && head.length <= 60 && head !== clean(text) ? head : '', text };
  }

  // ---------- where it stands ----------
  // Over the control as a rule, under it at the top of the window, to the right of the narrow menu.
  function place(box, r, side) {
    const gap = 10, edge = 8, w = box.offsetWidth, h = box.offsetHeight, W = document.documentElement.clientWidth, H = innerHeight;
    const right = side && r.right + gap + w + edge <= W;
    const up = r.top - gap - h >= edge;
    const mid = r.left + r.width / 2, midY = r.top + r.height / 2;
    const x = right ? r.right + gap : Math.min(W - w - edge, Math.max(edge, mid - w / 2));
    const y = right ? Math.min(H - h - edge, Math.max(edge, midY - h / 2)) : Math.min(H - h - edge, up ? r.top - gap - h : r.bottom + gap);
    box.dataset.side = right ? 'right' : up ? 'top' : 'bottom';
    box.style.left = Math.round(x) + 'px';
    box.style.top = Math.round(y) + 'px';
    box.style.setProperty('--arrow', Math.round(right ? Math.min(h - 14, Math.max(14, midY - y)) : Math.min(w - 16, Math.max(16, mid - x))) + 'px');
  }
  const seen = n => n.isConnected && n.checkVisibility() && n.getBoundingClientRect().width > 0;

  function build(id, w, onclose) {
    const box = el('div', { id, class: 'tip', popover: 'manual', role: onclose ? 'note' : 'tooltip' },
      el('div', { class: 'tip-text' }, w.head ? el('b', { text: w.head }) : null, el('span', { text: w.text })),
      onclose ? el('button', { type: 'button', class: 'tip-x', 'aria-label': t('close'), onclick: onclose }, icon('x')) : null);
    if (onclose) box.classList.add('stay');
    return box;
  }
  // Inside an open window: what lies outside of it cannot be clicked.
  function open(box, n) {
    (n.closest('dialog[open]') ?? document.body).append(box);
    box.showPopover();
    place(box, n.getBoundingClientRect(), !!n.closest('.rail'));
  }

  // ---------- the tip under the pointer ----------
  function show(n, pin = false) {
    hide();
    if (!seen(n)) return;
    const w = words(n);
    if (!w) return;
    // The system would show its own tip as well, so the attribute is away while ours is on the screen.
    // So are those of what it stands in: a row with a path around a button.
    cur.title = n.getAttribute('title');
    for (let p = n; p; p = p.parentElement) if (p.hasAttribute('title')) { cur.away.push([p, p.getAttribute('title')]); p.removeAttribute('title'); }
    cur.at = n; cur.pinned = pin;
    cur.box = build('tip', w, pin ? () => { hide(); n.focus?.({ preventScroll: true }); } : null);
    open(cur.box, n);
    if (!n.hasAttribute('aria-describedby')) { n.setAttribute('aria-describedby', 'tip'); cur.described = true; }
  }
  function hide() {
    clearTimeout(timer); clearTimeout(closing); wanted = null;
    const n = cur.at;
    if (!n) return;
    for (const [p, title] of cur.away) if (!p.hasAttribute('title')) p.setAttribute('title', title);
    if (cur.described) n.removeAttribute('aria-describedby');
    cur.box.remove();
    Object.assign(cur, { at: null, box: null, pinned: false, title: null, away: [], described: false });
    closedAt = performance.now();
  }
  function want(n) {
    clearTimeout(closing);
    if (n === cur.at || n === wanted) return;
    clearTimeout(timer);
    wanted = n;
    timer = setTimeout(() => { wanted = null; show(n); }, cur.at || performance.now() - closedAt < 300 ? NEXT : WAIT);
  }
  function target(node) {
    const n = node instanceof Element ? node.closest(SEL) : null;
    // The control under a tip has no title for now: do not take what lies around it instead.
    return cur.at?.contains(node) && (!n || n.contains(cur.at)) ? cur.at : n;
  }

  // A disabled button gets no mouse events of its own, but the pointer is still over it.
  document.addEventListener('pointermove', e => {
    mouse.x = e.clientX; mouse.y = e.clientY;
    if (e.pointerType === 'touch' || e.buttons || cur.pinned) return;
    const n = target(e.target);
    if (n !== quiet) quiet = null;
    if (n && !quiet) { want(n); return; }
    if (!cur.at) { clearTimeout(timer); wanted = null; return; }
    if (n === cur.at || keyboard && cur.at === document.activeElement) return;
    clearTimeout(closing);
    closing = setTimeout(() => {
      hide();
      // What is under the pointer now had its title away until this moment.
      const next = target(document.elementFromPoint(mouse.x, mouse.y));
      if (next && next !== quiet) want(next);
    }, GRACE);
  }, true);
  document.documentElement.addEventListener('pointerleave', () => { if (!cur.pinned) hide(); });

  document.addEventListener('focusin', e => {
    if (cur.pinned) return;
    const n = target(e.target);
    if (keyboard && n && (n === e.target || n.matches('label'))) want(n); else if (!cur.box?.contains(e.target)) hide();
  });
  document.addEventListener('keydown', e => {
    keyboard = e.key === 'Tab' || e.key.startsWith('Arrow');
    if (e.key === 'Escape' && page.box) { endPage(); return; }
    if (e.key !== 'Shift' && e.key !== 'Control') hide();
  }, true);

  document.addEventListener('pointerdown', e => {
    keyboard = false;
    if (cur.box?.contains(e.target)) return;
    quiet = target(e.target);
    hide();
  }, true);
  document.addEventListener('click', e => {
    const n = target(e.target);
    if (!n || !e.isTrusted || cur.box?.contains(e.target) || String(getSelection())) return;
    if (e.target.closest(CONTROL) || getComputedStyle(n).cursor === 'pointer') return;
    show(n, true);
  });
  addEventListener('scroll', e => { if (cur.at && e.target.contains?.(cur.at)) hide(); }, true);
  addEventListener('resize', () => { hide(); });
  addEventListener('blur', () => { if (!cur.pinned) hide(); });

  // ---------- one hint on the first visit to a page ----------
  // The first line that is not scrolled out of its list.
  const whole = n => { const r = n.getBoundingClientRect(), b = n.parentElement.getBoundingClientRect(); return r.top >= b.top - 1 && r.bottom <= Math.min(b.bottom, innerHeight) + 1; };
  const PAGES = {
    settings: ['tipPageSettings', () => document.getElementById('search')],
    map: ['tipPageMap', () => document.querySelector('#mapSide .region-add button')],
    world: ['tipPageWorld', () => document.querySelector('#worldStrip [popovertarget]')],
    mods: ['tipPageMods', () => [...document.querySelectorAll('#modsSide .modrow:not(.on)')].find(whole)],
    players: ['tipPagePlayers', () => document.getElementById('connectBtn')],
    livemap: ['tipPageLive', () => document.querySelector('#liveStrip [popovertarget]')],
    server: ['tipPageServer', () => document.getElementById('srvRun')],
  };
  const page = { box: null, at: null, find: null, wait: 0 };
  const known = () => { try { return JSON.parse(localStorage.getItem('tipPages')) ?? []; } catch { return []; } };
  function endPage() {
    clearInterval(page.wait);
    page.at?.classList.remove('hint-on');
    page.box?.remove();
    Object.assign(page, { box: null, at: null, find: null, wait: 0 });
  }
  // Used: the hint has done its work.
  for (const type of ['click', 'input']) document.addEventListener(type, e => { if (page.at?.contains(e.target)) endPage(); });
  function visit(view) {
    endPage();
    const [key, find] = PAGES[view] ?? [];
    if (!key || known().includes(view)) return;
    // The page fills in after a moment; a window or the first steps go before the hint.
    let tries = 40;
    page.wait = setInterval(() => {
      if (window.App.S.view !== view || !tries--) { clearInterval(page.wait); return; }
      const n = find();
      if (!n || !seen(n) || window.App.S.init?.firstRun || document.querySelector('dialog[open], #hintTip, .menu:popover-open')) return;
      clearInterval(page.wait);
      localStorage.setItem('tipPages', JSON.stringify([...known(), view]));
      page.find = find;
      page.box = build('pageTip', { head: t(key), text: t(key + 'Text') }, endPage);
      page.at = n;
      n.classList.add('hint-on');
      open(page.box, n);
    }, 250);
  }

  // Pages are drawn anew by themselves: a tip goes with its control, a hint moves over to the new one.
  setInterval(() => {
    const at = cur.at;
    if (at && !seen(at)) {
      const text = cur.box.textContent, pin = cur.pinned, n = !pin && target(document.elementFromPoint(mouse.x, mouse.y));
      hide();
      if (n && (({ head, text: x }) => head + x)(words(n) ?? {}) === text) show(n);
    } else if (at?.hasAttribute('title')) {
      // The page has set the title again, maybe to something else.
      if (at.getAttribute('title') === cur.title) at.removeAttribute('title'); else show(at, cur.pinned);
    }
    if (!page.box) return;
    if (document.querySelector('dialog[open], #hintTip')) { endPage(); return; }
    const n = page.find();
    if (!n || !seen(n)) { endPage(); return; }
    if (n !== page.at) { page.at?.classList.remove('hint-on'); page.at = n; n.classList.add('hint-on'); }
    place(page.box, n.getBoundingClientRect(), false);
  }, 200);

  return { visit, hide, end: endPage, again: () => localStorage.removeItem('tipPages') };
})();
