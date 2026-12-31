'use strict';

// The "Live map" page: LiveMap's own page in an <iframe> at /livemap/ (LiveMapProxy adds the service's token, this page never
// sees it), and LiveMap elsewhere in the app: the menu next to a player, its log, what is asked from the tablet in the game.
window.LiveMap = (() => {
  const A = window.App;
  const { S, t, el, icon, call, guard, toast, $ } = A;
  const L = { state: null, server: null, view: null, busy: false, frame: null, lang: null, ready: false, queue: [], owner: null, lan: null, again: false, log: null, logLoading: false };
  const POLL = 5000;
  const CHEATS = [['invisible', 'inv'], ['god', 'god'], ['noclip', 'noclip']];

  const panel = (title, ...kids) => el('div', { class: 'panel' }, title ? el('h3', { text: title }) : null, ...kids);
  const running = () => L.state?.running ?? null;
  // The map is of one profile; the server on it is the one that runs now.
  const mapServer = () => (running()?.server && S.servers.includes(running().server) ? running().server : S.server);

  async function load() {
    if (!S.init?.liveMap) return;
    const server = S.server;
    let st = null;
    try { st = await call('liveMapState', { server, owners: !running() || !!L.again }); } catch (e) { if (S.view === 'livemap') toast(e.message, true); return; }
    if (server !== S.server) return;
    L.state = st; L.server = server;
    if (!st.running) L.view = null;
    render();
    paintSlots();
  }

  async function busy(method, params, done) {
    if (L.busy) return null;
    L.busy = true; render();
    let r = null;
    try { r = await guard(() => call(method, { server: S.server, ...params })); } finally { L.busy = false; }
    if (r && done) toast(done);
    await load();
    return r;
  }

  // ---------- LiveMap's page ----------
  function frame() {
    if (L.frame && L.lang === S.lang) return;
    dropFrame();
    L.lang = S.lang;
    L.frame = el('iframe', { src: '/livemap/?embed=1&lang=' + S.lang, title: t('viewLive'), style: 'border:0;width:100%;height:100%;display:block' });
    $('liveBox').replaceChildren(L.frame);
  }
  function dropFrame() { L.frame?.remove(); L.frame = null; L.ready = false; }
  function post(m) {
    if (L.ready) L.frame.contentWindow.postMessage({ livemap: 1, ...m }, location.origin);
    else L.queue = [m];  // only the last wish: the map can show one place
  }
  window.addEventListener('message', e => {
    const m = e.data;
    if (!L.frame || e.source !== L.frame.contentWindow || e.origin !== location.origin || m?.livemap !== 1) return;
    if (m.type === 'ready') {
      L.ready = true;
      post({ type: 'host', can: ['player', 'spawn', ...(S.init.editor ? ['world'] : [])] });
      L.queue.splice(0).forEach(post);
    } else if (m.type === 'player' && typeof m.user === 'string') window.PlayersView.find(m.user);
    else if (m.type === 'spawn' && [m.x, m.y].every(Number.isFinite)) guard(() => spawn(Math.floor(m.x), Math.floor(m.y), Math.floor(m.z || 0)));
    else if (m.type === 'world' && [m.x, m.y].every(Number.isFinite)) guard(() => window.WorldView.goto(Math.floor(m.x), Math.floor(m.y)));
  });

  // A place on the map becomes a spawn point of the server that is on it.
  async function spawn(x, y, z) {
    const server = mapServer();
    if (!server) return;
    if (server === S.server && S.spawnDirty) { toast(t('lmSpawnDirty'), true); return; }
    if (!window.confirm(t('lmSpawnConfirm', x, y, z, server))) return;
    const r = await call('liveMapSpawn', { server, x, y, z });
    toast(t('lmSpawnDone', r.region, server));
    if (server === S.server) window.MapView.serverChanged();
  }

  function showPlayer(user) {
    A.showView('livemap');
    post({ type: 'player', user });
  }

  // ---------- the page around it ----------
  function render() {
    const main = $('liveMain'), box = $('liveBox'), bar = $('liveStrip');
    if (!main) return;
    const s = L.state;
    const on = !!running() && s.sameProfile && !L.again;
    box.hidden = bar.hidden = !on;
    main.hidden = on;
    if (on) { frame(); bar.replaceChildren(strip(s)); return; }
    if (!running()) dropFrame();
    // What is being typed stays in its place.
    if (main.contains(document.activeElement) && document.activeElement.matches('input[type=text]') && !L.busy) return;
    main.replaceChildren();
    if (s) main.append(s.setUp && s.sameProfile && !L.again ? startPanel() : setupPanel(s));
  }

  const btn = (name, text, onclick, more = {}) => el('button', { class: 'btn', type: 'button', disabled: L.busy, onclick, ...more }, icon(name), el('span', { text }));

  // The same switch as in the menu under the map.
  async function autostart(on) { if (await busy('liveMapAutostart', { on })) toast(t(on ? 'lmAutoOn' : 'lmAutoOff')); }

  function startPanel() {
    const auto = el('input', { type: 'checkbox', id: 'lmAuto', checked: L.state.autostart, disabled: L.busy });
    auto.addEventListener('change', () => autostart(auto.checked));
    return panel(t('viewLive'),
      el('p', { class: 'hint', text: L.state.outdated ? t('lmOutdated', L.state.bundled) : t('lmStopped') }),
      el('label', { class: 'check' }, auto, el('span', { text: t('lmAuto') })),
      el('div', { class: 'row' }, btn('play', t(L.state.outdated ? 'lmUpdateStart' : 'lmStart'), () => busy('liveMapStart'), { class: 'btn primary', id: 'lmStart' })));
  }

  // The first time, or for another profile, owner or phone access.
  function setupPanel(s) {
    const owner = el('input', { type: 'text', id: 'lmOwner', list: 'lmOwners', maxlength: '40', spellcheck: 'false', autocomplete: 'off', value: L.owner ?? s.owner ?? s.owners[0] ?? '' });
    owner.addEventListener('input', () => { L.owner = owner.value; go.disabled = !owner.value.trim(); });
    owner.addEventListener('keydown', e => { if (e.key === 'Enter' && !go.disabled) go.click(); });
    const lan = el('input', { type: 'checkbox', id: 'lmLan', checked: L.lan ?? s.lan });
    lan.addEventListener('change', () => { L.lan = lan.checked; });
    const auto = el('input', { type: 'checkbox', id: 'lmAuto', checked: L.auto ?? (s.setUp ? s.autostart : true) });
    auto.addEventListener('change', () => { L.auto = auto.checked; });
    const missing = !!S.server && s.mods && (s.mods.missing.length > 0 || !s.mods.rcon);
    const go = btn('play', L.busy ? t('lmBusy') : t(s.setUp ? 'lmSetupAgain' : 'lmSetup'), async () => {
      const r = await busy('liveMapSetup', { owner: owner.value.trim(), lan: lan.checked, autostart: auto.checked });
      if (!r) return;
      Object.assign(L, { owner: null, lan: null, auto: null, again: false });
      dropFrame();
      render();
      if (missing && !s.setUp) await enable();
      if (r.warning) toast(r.warning, true);
    }, { class: 'btn primary', id: 'lmSetup' });
    go.disabled = L.busy || !owner.value.trim();
    return panel(t('viewLive'),
      el('p', { text: t('lmIntro') }),
      s.setUp && !s.sameProfile ? el('div', { class: 'banner', text: t('lmOtherProfile', s.profile) }) : null,
      el('label', { class: 'kick-reason' }, el('span', { text: t('lmOwner') }), owner),
      el('datalist', { id: 'lmOwners' }, ...s.owners.map(o => el('option', { value: o }))),
      el('p', { class: 'hint', text: t('lmOwnerHint') }),
      el('label', { class: 'check' }, lan, el('span', { text: t('lmLan') })),
      el('p', { class: 'hint', text: t('lmLanHint') }),
      el('label', { class: 'check' }, auto, el('span', { text: t('lmAuto') })),
      missing && !s.setUp ? el('p', { class: 'hint', text: t('lmSetupMods', S.server) }) : null,
      el('div', { class: 'row' }, go, L.again ? el('button', { class: 'btn', type: 'button', text: t('lmBack'), onclick: () => { L.again = false; L.owner = L.lan = L.auto = null; render(); } }) : null));
  }

  function strip(s) {
    const r = running();
    const box = el('div', { class: 'world-strip' },
      r.live ? el('b', { text: t('lmServer', r.server) }) : el('b', { text: 'LiveMap' }),
      el('span', { class: 'hint', text: r.live ? t('lmPlayers', r.players) : t('lmNoGame') }));
    if (S.server && s.mods?.missing.length) box.append(btn('puzzle', t('lmEnable', S.server), enable, { class: 'btn primary sm', id: 'lmEnable', 'data-tip': 'tipLmEnable' }));
    else if (S.server && s.mods && !s.mods.rcon) box.append(btn('plug', t('rcEnable'), enable, { class: 'btn sm', id: 'lmEnable', 'data-tip': 'rcEnableHint' }));
    const job = jobNote();
    if (job) box.append(job);
    box.append(el('span', { class: 'grow' }));
    const item = (name, text, title, onclick, cls = null) => el('button', { type: 'button', class: cls, disabled: L.busy, title, onclick: () => { menu.hidePopover(); onclick(); } }, name ? icon(name) : el('span', { class: 'no-icon', text: s.autostart ? '✓' : '' }), el('span', { text }));
    const menu = el('div', { id: 'liveMenu', class: 'menu', popover: 'auto' },
      el('div', { class: 'menu-head' },
        el('span', { text: r.urls.length ? t('lmPhone') : t('lmPhoneOff') }), ...r.urls.map(u => el('code', { text: u })),
        el('span', { text: t('lmDevices', r.devices) + ' · ' + t('lmVersion', s.version ?? '?') })),
      item('history', t('lmLog'), t('lmLogTitle'), () => { A.folds.lmLog = true; A.showView('server'); }),
      item('users', t('lmChange'), t('lmChangeTitle', s.owner ?? '—'), () => { L.again = true; load(); }),
      item(null, t('lmAuto'), t(s.autostart ? 'lmAutoIsOn' : 'lmAutoIsOff'), () => autostart(!s.autostart)),
      item('stop', t('lmStop'), t('lmStopTitle'), () => { if (window.confirm(t('lmStopConfirm'))) busy('liveMapStop'); }, 'danger'));
    const open = el('button', { class: 'btn sm', type: 'button', popovertarget: 'liveMenu' }, icon('more'), el('span', { text: t('lmMenu') }));
    menu.addEventListener('beforetoggle', () => {
      const at = open.getBoundingClientRect();
      Object.assign(menu.style, { top: 'auto', left: 'auto', bottom: innerHeight - at.top + 6 + 'px', right: document.documentElement.clientWidth - at.right + 'px' });
    });
    box.append(open, menu);
    return box;
  }

  // LiveMap's mods and RCON on the chosen server.
  async function enable() {
    if (S.modsDirty || A.dirtyCount()) { toast(t('lmEnableDirty'), true); return; }
    const r = await busy('liveMapEnable', {});
    if (!r) return;
    if (r.ok === false) { toast(r.notes?.length ? r.notes.join('; ') : r.error, true); return; }
    toast(t(r.running ? 'lmEnabledRunning' : 'lmEnabled', S.server));
    await A.reloadServer();
    window.ModsView?.reload();
    window.Friends.check();
    await load();
  }

  // ---------- next to a player ----------
  const online = name => (running() && L.view?.live && L.view.server === S.server ? (L.view.players ?? []).find(p => p.u.toLowerCase() === name.toLowerCase()) : null);

  /** A place next to a player's name that shows LiveMap's menu while the player is on its map. */
  function slot(name) {
    const n = el('span', { class: 'lm-slot', 'data-lm': name });
    fill(n);
    return n;
  }
  function fill(n) {
    const on = !!online(n.dataset.lm);
    if (on === n.childElementCount > 0) return;
    n.replaceChildren(...(on ? [el('button', { class: 'btn ghost sm', type: 'button', 'data-tip': 'tipLmPlayer', 'aria-haspopup': 'true', onclick: e => openMenu(n.dataset.lm, e.currentTarget) }, icon('pin'), el('span', { text: t('lmActions') }))] : []));
  }
  const paintSlots = () => document.querySelectorAll('[data-lm]').forEach(fill);

  function openMenu(name, at) {
    const p = online(name);
    if (!p) { toast(t('lmErr_target_offline'), true); return; }
    document.getElementById('lmPlayerMenu')?.remove();
    const has = m => (L.view.modules ?? []).includes(m);
    const item = (ic, text, onclick, more = {}) => el('button', { type: 'button', onclick: () => { menu.hidePopover(); onclick(); }, ...more }, ic ? icon(ic) : el('span', { class: 'no-icon', text: more['aria-checked'] === 'true' ? '✓' : '' }), el('span', { text }));
    const others = (L.view.players ?? []).filter(o => o.u !== p.u && !o.dead);
    const menu = el('div', { id: 'lmPlayerMenu', class: 'menu', popover: 'auto' },
      el('div', { class: 'menu-head' }, el('b', { text: p.u }), el('span', { class: 'mono', text: `${Math.floor(p.x)}, ${Math.floor(p.y)}, ${Math.floor(p.z)}` })),
      item('map', t('lmShow'), () => showPlayer(p.u)),
      others.length ? item('users', t('lmTp') + '…', () => askTp(p.u, others)) : null,
      has('health') ? item('plus', t('lmHeal'), () => act({ action: 'heal', target: p.u }, t('lmHealed', p.u))) : null,
      has('cheats') ? item('download', t('lmGive') + '…', () => askGive(p.u)) : null,
      ...(has('cheats') ? CHEATS.map(([what, key]) => item(null, t('lm_' + what), () => act({ action: 'cheat', target: p.u, what, on: !p[key] }, t(p[key] ? 'lmOff' : 'lmOn', t('lm_' + what), p.u)),
        { role: 'menuitemcheckbox', 'aria-checked': String(!!p[key]) })) : []));
    document.body.append(menu);
    menu.addEventListener('toggle', e => { if (e.newState === 'closed') menu.remove(); });
    menu.showPopover();
    const r = at.getBoundingClientRect(), h = menu.offsetHeight;
    const top = r.bottom + 6 + h <= innerHeight - 8 ? r.bottom + 6 : Math.max(8, r.top - h - 6);
    Object.assign(menu.style, { top: top + 'px', left: Math.max(8, Math.min(innerWidth - menu.offsetWidth - 8, r.right - menu.offsetWidth)) + 'px' });
    menu.querySelector('button')?.focus({ preventScroll: true });
  }

  async function act(request, done) {
    const r = await guard(() => call('liveMapAction', { request }));
    if (r) toast(done);
    await refresh();
    return r;
  }

  function dialog(title, body, ok, onok) {
    const dlg = $('dlg');
    const go = el('button', { class: 'btn primary', type: 'button', onclick: async () => { if (await onok() !== false) dlg.close(); } }, el('span', { text: ok }));
    $('dlgBody').replaceChildren(el('h3', { text: title }), ...body, el('div', { class: 'row' }, go));
    dlg.showModal();
    return go;
  }

  function askTp(user, others) {
    const to = el('select', { id: 'lmTo' }, ...others.map(o => el('option', { value: o.u, text: o.u })));
    dialog(t('lmTpTitle', user), [el('label', { class: 'kick-reason' }, el('span', { text: t('lmTpTo') }), to)], t('lmTp'),
      () => act({ action: 'tp_to', target: user, to: to.value }, t('lmTpDone', user, to.value)));
    to.focus();
  }

  let items = null;
  async function askGive(user) {
    items ??= await guard(() => call('liveMapGet', { path: 'api/items' }));
    if (!items?.length) { items = null; toast(t('lmNoItems'), true); return; }
    let chosen = null;
    const q = el('input', { type: 'search', id: 'lmItem', placeholder: t('lmItemSearch'), 'aria-label': t('lmItemSearch'), autocomplete: 'off', spellcheck: 'false' });
    const n = el('input', { type: 'number', id: 'lmCount', min: '1', max: '100', value: '1' });
    const list = el('div', { class: 'lm-items', role: 'listbox', 'aria-label': t('lmGive') });
    const find = () => {
      const w = q.value.trim().toLowerCase();
      chosen = null; go.disabled = true;
      const found = w.length < 2 ? [] : items.filter(i => i.n.toLowerCase().includes(w) || i.id.toLowerCase().includes(w))
        .sort((a, b) => a.n.toLowerCase().indexOf(w) - b.n.toLowerCase().indexOf(w) || a.n.length - b.n.length).slice(0, 40);
      list.replaceChildren(...found.map(i => el('button', { type: 'button', role: 'option', 'aria-selected': 'false', onclick: e => {
        chosen = i; go.disabled = false;
        list.querySelectorAll('[role=option]').forEach(b => b.setAttribute('aria-selected', String(b === e.currentTarget)));
      } }, el('span', { text: i.n }), el('code', { text: i.id }))));
      if (!found.length) list.append(el('p', { class: 'hint', text: t(w.length < 2 ? 'lmItemType' : 'lmItemNone') }));
    };
    const go = dialog(t('lmGiveTitle', user), [q, list, el('label', { class: 'kick-reason' }, el('span', { text: t('lmCount') }), n)], t('lmGive'), async () => {
      const count = Math.min(100, Math.max(1, parseInt(n.value, 10) || 1));
      return !!await act({ action: 'give', target: user, item: chosen.id, count }, t('lmGiven', user, chosen.n, count));
    });
    q.addEventListener('input', find);
    find();
    q.focus();
  }

  // ---------- LiveMap's log, next to the app's own ----------
  const one = v => (typeof v === 'object' ? JSON.stringify(v) : String(v));
  function logText(x) {
    const q = x.request ?? {};
    switch (x.event) {
      case 'action': {
        const what = q.action === 'cheat' ? t('lm_' + q.what) + (q.on ? ' +' : ' −') : t('lmAct_' + q.action) === 'lmAct_' + q.action ? q.action : t('lmAct_' + q.action);
        const bad = typeof x.result === 'string' ? x.result : x.result?.ok ? null : x.result?.error ?? '?';
        return { text: [x.user + ' → ' + q.target, what + (q.to ? ' ' + q.to : ''), q.item && q.item + ' ×' + (q.count || 1)].filter(Boolean).join(' · ') + (bad ? ' — ' + errText(bad) : ''), err: !!bad };
      }
      case 'host_request': return { text: t('lmLogAsked', x.by, t('lmOp_' + x.op)) + (x.result === 'sent' ? '' : ' — ' + errText(x.result)), err: x.result !== 'sent' };
      case 'host_result': return x.state === 'running' ? null : { text: x.text, err: x.state === 'error' };
      case 'server_command': return { text: t('lmLogCommand', x.by ?? '—', x.command ?? ''), err: false };
      case 'paired': return { text: t('lmLogPaired', x.name, x.user), err: false };
      case 'pair_failed': return { text: t('lmLogPairFailed', x.ip), err: true };
      case 'code_made': return { text: t('lmLogCode', x.user), err: false };
      default: return { text: x.event + ' ' + Object.entries(x).filter(([k]) => k !== 'event' && k !== 'time').map(([k, v]) => k + '=' + one(v)).join(' '), err: false };
    }
  }
  const errText = code => (t('lmErr_' + code) === 'lmErr_' + code ? code : t('lmErr_' + code));

  function logBody() {
    if (!L.log) return [el('p', { class: 'hint', text: t('lmLogLoading') })];
    const rows = L.log.map(x => ({ time: String(x.time ?? '').replace(/^\d+-(\d+)-(\d+)T(\d+:\d+).*$/, '$2.$1 $3'), ...(logText(x) ?? { text: null }) })).filter(r => r.text).reverse();
    return rows.length ? rows.map(r => el('div', { class: 'rc-line' + (r.err ? ' err' : '') }, el('span', { class: 'muted', text: r.time + ' ' }), el('span', { text: r.text })))
      : [el('p', { class: 'hint', text: t('lmLogEmpty') })];
  }
  async function loadLog() {
    if (L.logLoading || !running()) return;
    L.logLoading = true;
    try { L.log = await call('liveMapGet', { path: 'api/host/audit?n=200' }); } catch { L.log ??= []; } finally { L.logLoading = false; }
    document.getElementById('lmLog')?.replaceChildren(...logBody());
  }
  /** The log as a folded part of the "Server" page; null when LiveMap does not run. */
  function logPanel() {
    if (!running()) return null;
    const box = A.fold('lmLog', false, t('lmLog'), el('div', { class: 'rc-log', role: 'log', id: 'lmLog' }, ...logBody()));
    box.addEventListener('toggle', () => { if (box.open) loadLog(); });
    if (box.open) loadLog();
    return box;
  }

  // ---------- asked from the game ----------
  /** The restart or stop that counts down, with a button to call it off. */
  function jobNote() {
    const j = L.state?.job;
    if (!j?.at) return null;
    return el('div', { class: 'lm-job', role: 'status' }, el('span', { text: t(j.op === 'restart' ? 'lmJobRestart' : 'lmJobStop', j.at, j.by) }),
      el('button', { class: 'btn sm', type: 'button', id: 'lmCancel', onclick: async () => { await guard(() => call('liveMapCancel')); await load(); redrawServer(); } }, icon('x'), el('span', { text: t('lmCancel') })));
  }
  const redrawServer = () => { if (S.view === 'server') window.ConsoleView?.texts(); };

  window.addEventListener('host:liveMapRequest', async e => {
    const q = e.detail;
    toast(t('lmAsked', q.by, t('lmOp_' + q.op), q.text), q.state === 'error');
    if (q.op === 'world' && q.state === 'ok') { guard(() => window.WorldView.goto(q.x, q.y)); return; }
    if (q.op === 'spawn' && q.state === 'ok') { if (S.spawnDirty) toast(t('lmSpawnMeanwhile'), true); else window.MapView.serverChanged(); }
    await load();
    redrawServer();
  });

  // ---------- who is on the map: asked only while a page shows it ----------
  async function refresh() {
    if (!running()) return;
    try { L.view = await call('liveMapGet', { path: 'api/state' }); } catch { L.view = null; }
    paintSlots();
  }
  let turn = 0;
  setInterval(async () => {
    if (document.visibilityState !== 'visible' || !S.init?.liveMap || S.target === 'save' || !['livemap', 'players', 'server'].includes(S.view) || L.busy) return;
    if (S.view !== 'livemap') await refresh();
    // The service itself, less often: it may be started or stopped elsewhere.
    if (turn++ % 3 === 0 && !document.querySelector('#liveMenu:popover-open')) { const was = running()?.server; await load(); if (was !== running()?.server) redrawServer(); }
  }, POLL);

  return {
    show: () => load(),
    visible: async () => { await load(); await refresh(); redrawServer(); },
    serverChanged: () => { L.view = null; items = null; if (L.state) load(); },
    texts: () => { render(); document.querySelectorAll('[data-lm]').forEach(n => { n.replaceChildren(); fill(n); }); },
    slot, logPanel, jobNote,
    _state: L,
  };
})();
