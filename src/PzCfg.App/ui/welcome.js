'use strict';
// The first start: a short window (folders, server or single player, done), then hints next to the tabs.
// Shown once to someone who never used the app; "First steps…" in the "···" menu opens it again.
window.Welcome = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast, $ } = A;
  const W = { step: 0, work: null, busy: false, tour: false };
  const STEPS = ['Folders', 'Kind', 'Done'];
  let dlg = null;

  // Said once: closing the window in any way counts, so it never comes back on its own.
  const seen = () => { if (A.S.init.firstRun) { A.S.init.firstRun = false; guard(() => call('welcomeDone')); } };

  async function busy(fn) {
    if (W.busy) return null;
    W.busy = true; draw();
    try { return await guard(fn); } finally { W.busy = false; draw(); }
  }

  function folder(title, hint, path, change, note) {
    return el('section', { class: 'srv-sec' }, el('h4', { text: title }), el('p', { class: 'hint', text: hint }),
      el('div', { class: 'row wl-folder' }, el('code', { class: 'grow', text: path ?? '—' }),
        el('button', { class: 'btn', type: 'button', disabled: W.busy, onclick: change }, icon('folder'), el('span', { text: t('wlOther') }))),
      note ? el('p', { class: 'hint' + (note.bad ? ' warn-text' : ' ok-text'), text: note.text }) : null);
  }

  function stepFolders() {
    const S = A.S;
    const found = S.servers.length + S.saves.length;
    return [
      folder(t('wlGame'), t('wlGameHint'), $('profile').textContent, () => busy(A.pickProfile),
        found ? { text: t('wlFound', S.servers.length, S.saves.length) } : { bad: true, text: t('wlFoundNone') }),
      W.work ? folder(t('wlWork'), t('wlWorkHint'), W.work, pickWork) : null,
    ];
  }
  async function pickWork() {
    await busy(async () => {
      const p = await call('worldEditorWorkPick');
      if (!p) return;
      const r = await call('worldEditorWorkSet', { dir: p.dir });
      W.work = r.work;
      await window.WorldView.editorMoved();
    });
  }

  function stepKind() {
    const S = A.S;
    const choice = target => el('button', { class: 'wl-choice' + (S.target === target ? ' on' : ''), type: 'button', role: 'radio', 'aria-checked': S.target === target ? 'true' : 'false', disabled: W.busy,
      onclick: () => busy(() => A.setTarget(target)) }, el('b', { text: t(target === 'save' ? 'targetSave' : 'targetServer') }), el('span', { text: t(target === 'save' ? 'wlSave' : 'wlServer') }));
    const parts = [el('div', { class: 'wl-choices', role: 'radiogroup', 'aria-label': t('wlKind') }, choice('server'), choice('save'))];
    if (S.target === 'save') {
      parts.push(el('p', { class: 'hint', text: S.saves.length ? t('wlSaves', S.saves.length) : t('noSaves') }));
      return parts;
    }
    if (S.servers.length) {
      const sel = el('select', { id: 'wlServer', 'aria-label': t('server') }, ...S.servers.map(n => el('option', { value: n, text: n })));
      sel.value = S.server;
      sel.addEventListener('change', () => { $('server').value = sel.value; $('server').dispatchEvent(new Event('change')); });
      parts.push(el('label', { class: 'kick-reason' }, el('span', { text: t('wlPickServer') }), sel), el('p', { class: 'hint', text: t('wlPickHint') }));
    } else {
      const name = el('input', { type: 'text', id: 'wlName', value: 'servertest', maxlength: '64', spellcheck: 'false', 'aria-label': t('srvName') });
      const make = el('button', { class: 'btn primary', type: 'button', disabled: W.busy, onclick: () => busy(async () => {
        const r = await call('serverCreate', { name: name.value.trim() });
        await A.setServers(r.servers, r.server);
        toast(t('srvCreated', r.server));
      }) }, icon('plus'), el('span', { text: t('srvCreate') }));
      parts.push(el('section', { class: 'srv-sec' }, el('h4', { text: t('srvNew') }), el('p', { class: 'hint', text: t('wlNewHint') }), el('div', { class: 'row' }, name, make)));
    }
    return parts;
  }

  const stepDone = () => [el('p', { text: t('wlDone') }), el('p', { class: 'hint', text: t('wlAgain') })];

  function draw() {
    if (!dlg?.open) return;
    const body = [stepFolders, stepKind, stepDone][W.step]();
    const lang = el('div', { class: 'seg fit', role: 'radiogroup', 'aria-label': 'Language' }, ...A.S.init.langs.map(l =>
      el('button', { type: 'button', role: 'radio', class: A.S.lang === l ? 'on' : '', 'aria-checked': A.S.lang === l ? 'true' : 'false', text: l === 'uk' ? 'Українська' : 'English', onclick: () => A.setLang(l) })));
    const go = (n, key, cls, id) => el('button', { class: 'btn ' + cls, type: 'button', id, disabled: W.busy, text: t(key), onclick: () => { W.step = n; draw(); } });
    const last = W.step === STEPS.length - 1;
    dlg.replaceChildren(...[
      el('div', { class: 'wl-head' }, el('div', {}, el('div', { class: 'muted', text: t('wlStep', W.step + 1, STEPS.length) }), el('h3', { id: 'wlTitle', text: t('wl' + STEPS[W.step] + 'Head') })), lang),
      W.step === 0 ? el('p', { text: t('wlIntro') }) : null,
      ...body,
      el('div', { class: 'wl-foot' },
        W.step ? go(W.step - 1, 'wlBack', 'ghost', 'wlBack') : el('button', { class: 'btn ghost', type: 'button', id: 'wlSkip', text: t('wlSkip'), onclick: () => dlg.close() }),
        el('span', { class: 'grow' }),
        last ? el('button', { class: 'btn', type: 'button', id: 'wlStart', text: t('wlStart'), onclick: () => dlg.close() }) : null,
        last ? el('button', { class: 'btn primary', type: 'button', id: 'wlTour', text: t('wlTour'), onclick: () => { dlg.close(); tour(); } })
          : go(W.step + 1, 'wlNext', 'primary', 'wlNext'))].filter(Boolean));
  }

  function open() {
    if (!dlg) {
      dlg = el('dialog', { id: 'welcome', 'aria-labelledby': 'wlTitle' });
      dlg.addEventListener('close', seen);
      document.body.append(dlg);
    }
    endTour();
    W.step = 0;
    W.work = W.work ?? A.S.init.work;
    if (!dlg.open) dlg.showModal();
    draw();
    dlg.querySelector('.btn.primary')?.focus();
  }

  // ---------- hints next to the tabs ----------
  const HINTS = [['tabSettings', 'Settings'], ['tabMods', 'Mods'], ['tabServer', 'Server'], ['tabPlayers', 'Players'], ['tabMap', 'Map'], ['tabWorld', 'World'], ['tabLive', 'Live'], ['backupsBtn', 'Backups'], ['moreBtn', 'More']];
  let at = 0, tip = null, marked = null;
  const hints = () => HINTS.filter(([id]) => $(id).offsetParent);

  function endTour() {
    marked?.classList.remove('hint-on');
    marked = null;
    if (tip) { tip.remove(); tip = null; }
  }
  function place() {
    if (!tip || !marked) return;
    const r = marked.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight, gap = 12;
    const beside = r.right + gap + w < innerWidth && r.left < innerWidth / 3;
    const x = beside ? r.right + gap : Math.min(innerWidth - w - 8, Math.max(8, r.left + r.width / 2 - w / 2));
    const y = beside ? r.top + r.height / 2 - h / 2 : r.bottom + gap;
    tip.style.left = Math.max(8, x) + 'px';
    tip.style.top = Math.min(innerHeight - h - 8, Math.max(8, y)) + 'px';
  }
  function show(n) {
    const list = hints();
    if (n >= list.length) { endTour(); toast(t('wlTourEnd')); return; }
    at = Math.max(0, n);
    const [id, name] = list[at];
    marked?.classList.remove('hint-on');
    marked = $(id);
    marked.classList.add('hint-on');
    if (!tip) {
      tip = el('div', { id: 'hintTip', popover: 'manual', role: 'dialog', 'aria-labelledby': 'hintTitle' });
      document.body.append(tip);
      tip.showPopover();
    }
    const last = at === list.length - 1;
    tip.replaceChildren(...[
      el('b', { id: 'hintTitle', text: t('wlHint' + name) }),
      el('p', { text: t('wlHint' + name + 'Text') }),
      el('div', { class: 'row' }, el('span', { class: 'muted grow', text: t('wlStep', at + 1, list.length) }),
        last ? null : el('button', { class: 'btn ghost sm', type: 'button', id: 'hintSkip', text: t('wlSkip'), onclick: endTour }),
        at ? el('button', { class: 'btn sm', type: 'button', id: 'hintBack', text: t('wlBack'), onclick: () => show(at - 1) }) : null,
        el('button', { class: 'btn primary sm', type: 'button', id: 'hintNext', text: t(last ? 'wlStart' : 'wlNext'), onclick: () => show(at + 1) }))]);
    place();
    $('hintNext').focus();
  }
  const tour = () => show(0);
  addEventListener('resize', place);
  addEventListener('keydown', e => { if (e.key === 'Escape' && tip) endTour(); });

  $('welcomeBtn').addEventListener('click', () => { window.Tips.again(); open(); });
  return { open, tour, texts: draw, start: () => { if (A.S.init.firstRun) open(); } };
})();
