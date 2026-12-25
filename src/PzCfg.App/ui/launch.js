'use strict';

// The folded "Start settings" of the "Server" view: a separate dedicated server — its folder, steamcmd, updating Workshop mods and starting it.
window.LaunchView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const L = { state: null, server: null, log: [], busy: false, result: null, logFor: null, serverResult: null };

  window.addEventListener('host:launchLog', e => {
    L.log.push(e.detail.text);
    if (L.log.length > 400) L.log.splice(0, L.log.length - 400);
    const pre = $('launchLog');
    if (pre) { pre.textContent = L.log.join('\n'); pre.scrollTop = pre.scrollHeight; }
  });

  async function ensure(force = false) {
    if (!A.S.server) { L.state = null; render(); return; }
    if (!force && L.state && L.server === A.S.server) { render(); return; }
    const before = L.state, seq = L.seq = (L.seq ?? 0) + 1;
    const st = await guard(() => call('launch', { server: A.S.server }));
    // A setting changed (or another reading began) meanwhile: this answer is older than what is shown.
    if (!st || seq !== L.seq || L.state !== before) return;
    L.server = A.S.server;
    L.state = st;
    render();
    tell();
  }

  // The top of the page says what is missing.
  const tell = () => { if (A.S.view === 'server' && !document.activeElement?.matches?.('#consoleMain input')) window.ConsoleView?.texts(); };

  async function set(params) {
    const st = await guard(() => call('launchSet', { server: L.server, ...params }));
    if (st) { L.state = st; render(); tell(); }
  }

  // Installs (into a folder the user picks) or updates the dedicated server with steamcmd on the game's branch.
  async function serverUpdate(install) {
    L.busy = true; L.log = []; L.logFor = 'server'; L.serverResult = null; render();
    try {
      const r = await guard(() => call(install ? 'launchServerInstall' : 'launchServerUpdate', { server: L.server }));
      if (r) {
        L.serverResult = r;
        L.state = r.state;
        toast(r.ok ? t('launchServerUpdated', r.version ?? '?') : (r.error || t('launchServerFailed')), !r.ok);
      }
    } finally {
      L.busy = false;
      render();
    }
  }

  async function update() {
    L.busy = true; L.log = []; L.logFor = 'mods'; L.result = null; render();
    try {
      const r = await guard(() => call('launchUpdate', { server: L.server }));
      if (r) {
        L.result = r;
        L.state = r.state;
        toast(r.ok ? t('launchUpdated') : t('launchUpdateFailed'), !r.ok);
        window.ModNews.check();
      }
    } finally {
      L.busy = false;
      render();
    }
  }

  async function downloadSteamCmd() {
    L.busy = true; render();
    try {
      const r = await guard(() => call('downloadSteamCmd'));
      if (r) toast(t('launchSteamCmdReady', r.steamCmd));
    } finally {
      L.busy = false;
      await ensure(true);
    }
  }

  async function script(start) {
    const r = await guard(() => call(start ? 'launchStart' : 'launchScript', { server: L.server }));
    if (!r) return false;
    L.state = r;
    render();
    toast(start ? t('launchStarted') : t('launchScriptWritten', r.written));
    return true;
  }

  // Why the server cannot be started from here, or null ('' when the error was shown already). Asks again: the folders may have changed since the page was opened.
  async function startBlocked() {
    await ensure(true);
    const s = L.state;
    if (!s || L.server !== A.S.server) return '';
    if (L.busy) return t('launchBusy');
    if (todo().length) { A.folds.launch = true; A.picked.launch = 'program'; }
    if (!s.installOk) return t('srvNeedInstall');
    if (s.updateMods && !s.steamCmd) return t('srvNeedSteamCmd');
    return null;
  }

  // What stands in the way of a start or of the players; null before it is known.
  function todo() {
    const s = L.state;
    if (!s || L.server !== A.S.server) return null;
    const g = s.game?.version, v = s.serverInfo?.version;
    return [
      s.installOk ? null : t('srvTodoInstall'),
      s.installOk && s.updateMods && !s.steamCmd ? t('srvTodoSteamCmd') : null,
      s.installOk && g && v && g !== v ? t('launchVersionsDiffer', g, v) : null,
    ].filter(Boolean).map(text => ({ text }));
  }

  function open() {
    A.folds.launch = true;
    A.picked.launch = 'program';
    render();
    const sum = $('launchMain').querySelector('summary');
    sum.scrollIntoView({ block: 'start', behavior: 'smooth' });
    sum.focus({ preventScroll: true });
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', { text: title }), ...kids);
  const pathRow = (value, ok, ...buttons) => el('div', { class: 'launch-path' },
    el('code', { class: 'val', text: value || '—' }),
    el('span', { class: 'badge ' + (ok ? 'ok' : 'err'), text: ok ? t('launchFound') : t('launchMissing') }),
    ...buttons);

  function check(label, value, onchange, hint) {
    const cb = el('input', { type: 'checkbox', checked: value });
    cb.addEventListener('change', e => onchange(e.target.checked));
    return el('label', { class: 'launch-check' }, cb, el('span', {}, el('b', { text: label }), hint ? el('small', { class: 'hint', text: hint }) : null));
  }

  function render() {
    const main = $('launchMain');
    if (main) A.redraw(main, () => draw(main));
  }

  // Folded: once it is set up nobody needs it. The line says what a start uses.
  function draw(main) {
    const s = L.state;
    const box = el('div', { class: 'launch-grid' });
    const about = !s ? '' : s.installOk ? [s.serverInfo?.version, t('launchMemoryShort', s.memoryGb), s.restart ? t('launchRestartShort', s.restart.times.join(', ')) : null, s.crash.on ? t('launchCrashShort') : null].filter(Boolean).join(' · ') : t('launchNoServer');
    main.append(A.fold('launch', false, [t('launchTitle'), el('span', { class: 'muted', text: about })], el('p', { class: 'hint', text: t('launchIntro') }), box));
    fill(box, s);
  }

  // The game's own Host button starts the same server program with these files, so the settings apply there too.
  const hostHelp = () => el('div', { class: 'panel host-help' },
    el('h3', { text: t('hostTitle') }),
    el('p', { class: 'hint', text: t('hostText', A.S.server ?? 'servertest') }),
    el('ol', {}, ...['hostStep1', 'hostStep2', 'hostStep3', 'hostStep4'].map(k => el('li', { text: t(k, A.S.server ?? 'servertest') }))));

  function fill(main, s) {
    if (!s) return;
    const program = [], start = [], mods = [];
    program.push(panel(t('launchInstall'),
      pathRow(s.install, s.installOk,
        el('button', { class: 'btn sm', type: 'button', onclick: async () => {
          const st = await guard(() => call('pickInstall', { server: L.server }));
          if (st) { L.state = st; render(); tell(); }
        } }, icon('folder'), el('span', { text: t('launchPick') })),
        s.installCustom ? el('button', { class: 'btn ghost sm', type: 'button', text: t('launchAuto'), 'data-tip': 'tipLaunchAuto', onclick: () => set({ install: null }) }) : null),
      ...(s.installOk ? versionRows(s) : [
        el('p', { class: 'hint', text: t('launchInstallHint') }),
        el('div', { class: 'row' },
          el('button', { class: 'btn primary', type: 'button', disabled: L.busy || !s.steamCmd, onclick: () => serverUpdate(true) },
            icon('download'), el('span', { text: L.busy && L.logFor === 'server' ? t('launchServerUpdating') : t('launchServerInstall') }))),
        el('p', { class: 'hint', text: t('launchServerInstallHint') }),
        L.logFor === 'server' && (L.log.length || L.busy) ? logBox() : null])));

    const steamInput = el('input', { type: 'text', value: s.steamCmd ?? '', placeholder: 'steamcmd.exe', 'aria-label': 'steamcmd.exe', spellcheck: false });
    steamInput.addEventListener('change', e => set({ steamCmd: e.target.value.trim() }));
    program.push(panel('steamcmd',
      pathRow(s.steamCmd, !!s.steamCmd,
        s.steamCmd ? null : el('button', { class: 'btn sm', type: 'button', disabled: L.busy, onclick: downloadSteamCmd },
          icon('download'), el('span', { text: t('launchGetSteamCmd') }))),
      s.steamCmd ? null : el('p', { class: 'hint', text: t('launchSteamCmdHint', s.steamCmdDir) }),
      el('details', { class: 'more' }, el('summary', { text: t('launchSteamCmdPath') }), steamInput)));

    const mem = el('input', { type: 'number', min: 1, max: 64, value: s.memoryGb, 'aria-label': t('launchMemory') });
    mem.addEventListener('change', e => set({ memoryGb: Math.max(1, Math.min(64, parseInt(e.target.value, 10) || s.memoryDefault)) }));
    start.push(panel(t('launchOptions'),
      check(t('launchUpdateMods'), s.updateMods, v => set({ updateMods: v }), t('launchUpdateModsHint')),
      check(t('launchUpdateServer'), s.updateServer, v => set({ updateServer: v }), t('launchUpdateServerHint')),
      check(t('launchSteam'), s.steam, v => set({ steam: v }), t(s.steam ? 'launchSteamHint' : 'launchNoSteamHint')),
      el('label', { class: 'launch-field' }, el('span', { class: 'muted', text: t('launchMemory') }), mem,
        el('small', { class: 'hint', text: t('launchMemoryHint', s.memoryDefault) }))));

    start.push(restartPanel(s));

    const present = new Set(s.present);
    const failed = new Map((L.result?.items ?? []).filter(i => !i.ok).map(i => [i.id, i.message]));
    mods.push(panel(t('launchWorkshop', s.workshop.length),
      !s.workshop.length ? el('p', { class: 'hint', text: t('launchNoWorkshop') })
        : el('div', { class: 'launch-items' }, ...s.workshop.map(id => {
          const news = window.ModNews.of(id);
          const late = news && ['restart', 'old', 'gone'].includes(news.status);
          return el('span', {
            class: 'badge ' + (failed.has(id) ? 'err' : present.has(id) && !late ? 'ok' : 'warn'),
            title: failed.get(id) ?? [id, news && news.status !== 'gone' ? window.ModNews.hint(news) : null,
              present.has(id) ? s.workshopDir + '\\' + id : t('launchNotDownloaded')].filter(Boolean).join('\n'),
            text: (news?.title ?? id) + (late ? ' · ' + t('modNews_' + news.status) : '') });
        })),
      s.workshop.length && window.ModNews.checked ? el('p', { class: 'hint', text: t('modNewsHint') }) : null,
      el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', 'data-tip': 'tipUpdateMods', disabled: L.busy || !s.installOk || !s.steamCmd || !s.workshop.length, onclick: update },
          icon('refresh'), el('span', { text: L.busy ? t('launchUpdating') : t('launchUpdateNow') })),
        el('button', { class: 'btn ghost', type: 'button', 'data-tip': 'tipCheckMods', disabled: window.ModNews.busy || !s.workshop.length, onclick: () => window.ModNews.check(true) },
          icon('search'), el('span', { text: t(window.ModNews.busy ? 'modNewsChecking' : 'modNewsCheck') }))),
      L.logFor === 'mods' && (L.log.length || L.busy) ? logBox() : null,
      L.result?.synced?.length ? el('p', { class: 'hint', text: t('launchSynced', L.result.synced.length) }) : null));

    start.push(panel(t('launchStart'),
      el('p', { class: 'hint', text: t('launchStartHint') }),
      el('div', { class: 'launch-path' }, el('code', { class: 'val', text: s.script }),
        s.scriptExists ? el('span', { class: 'badge ok', text: t('launchFound') }) : null),
      el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', 'data-tip': 'tipScript', disabled: !s.installOk, onclick: () => script(false) }, icon('save'), el('span', { text: t('launchWriteScript') })))));

    main.append(A.tabs('launch', [
      { id: 'start', title: t('launchTabStart'), body: () => start },
      { id: 'program', title: t('launchTabProgram'), body: () => program },
      { id: 'mods', title: t('launchTabMods', s.workshop.length), body: () => mods },
      { id: 'host', title: t('launchTabHost'), body: hostHelp },
    ], render));
  }

  const logBox = () => el('pre', { class: 'launch-log', id: 'launchLog', text: L.log.join('\n') });

  // Scheduled restarts: the start script loops, and a helper next to the server warns, saves and quits it at the times.
  function restartPanel(s) {
    const r = s.restart;
    const times = el('input', { type: 'text', value: (r?.times ?? ['06:00']).join(', '), placeholder: '06:00, 18:00', 'aria-label': t('launchRestartTimes'), spellcheck: 'false' });
    const warn = el('input', { type: 'text', value: (r?.warn ?? [10, 5, 1]).join(', '), placeholder: '10, 5, 1', 'aria-label': t('launchRestartWarn'), spellcheck: 'false' });
    const plan = () => ({
      times: times.value.split(/[,;\s]+/).filter(Boolean),
      warn: warn.value.split(/[,;\s]+/).filter(Boolean).map(x => parseInt(x, 10)).filter(x => !Number.isNaN(x)),
    });
    const save = async (on) => {
      const st = await guard(() => call('launchSet', { server: L.server, restart: on ? plan() : null }));
      if (!st) return;
      L.state = st; render();
      if (on) toast(t('launchRestartSaved') + (s.rcon ? '' : ' ' + t('launchRestartRcon')));
    };
    times.addEventListener('change', () => { if (r) save(true); });
    warn.addEventListener('change', () => { if (r) save(true); });
    const next = r ? nextRestart(r.times) : null;
    return panel(t('launchRestart'),
      check(t('launchCrashOn'), s.crash.on, v => set({ crash: v }), t('launchCrashHint', s.crash.max)),
      s.crash.on && s.crash.last && s.crash.last.what !== 'stopped' ? el('p', { class: 'hint', text: t(s.crash.last.what === 'gaveup' ? 'launchCrashGaveUp' : 'launchCrashLast', when(s.crash.last.at), s.crash.last.code) }) : null,
      check(t('launchRestartOn'), !!r, v => save(v), t('launchRestartHint')),
      r ? el('label', { class: 'launch-field' }, el('span', { class: 'muted', text: t('launchRestartTimes') }), times) : null,
      r ? el('label', { class: 'launch-field' }, el('span', { class: 'muted', text: t('launchRestartWarn') }), warn) : null,
      next ? el('p', { class: 'hint', text: t('launchRestartNext', next) }) : null);
  }

  const when = at => new Date(at).toLocaleString(A.S.lang === 'en' ? 'en-GB' : 'uk-UA', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

  // On the page of a stopped server: it crashed again and again and was left stopped.
  function crashNote() {
    const last = L.server === A.S.server && L.state?.crash.on ? L.state.crash.last : null;
    return last?.what === 'gaveup' && Date.now() - new Date(last.at) < 7 * 864e5
      ? el('div', { class: 'banner err', id: 'crashNote', text: t('srvGaveUp', when(last.at), L.state.crash.max) }) : null;
  }

  function nextRestart(times) {
    const now = new Date();
    const at = times.map(x => { const [h, m] = x.split(':').map(Number); const d = new Date(now); d.setHours(h, m, 0, 0); if (d <= now) d.setDate(d.getDate() + 1); return d; })
      .sort((a, b) => a - b)[0];
    return at ? at.toLocaleString(A.S.lang === 'en' ? 'en-GB' : 'uk-UA', { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : null;
  }

  // The game's and the server's version (as the game shows it): a player can join only a server of the same version.
  function versionRows(s) {
    const g = s.game ?? {}, v = s.serverInfo ?? {};
    const ver = (x) => (x.version ?? t('launchVersionUnknown')) + (x.branch && x.branch !== 'public' ? ' · ' + t('launchBranch', x.branch) : '');
    const both = g.version && v.version;
    const same = both && g.version === v.version;
    const kids = [el('div', { class: 'launch-ver' }, el('span', { text: t('launchServerVersion', ver(v)) }),
      same ? el('span', { class: 'badge ok', text: t('launchVersionSame') }) : null,
      v.steamLibrary ? null : el('button', { class: 'btn sm' + (both && !same ? ' primary' : ''), type: 'button', 'data-tip': 'tipUpdateServer', disabled: L.busy || !s.steamCmd, onclick: () => serverUpdate(false) },
        icon('refresh'), el('span', { text: L.busy && L.logFor === 'server' ? t('launchServerUpdating') : t('launchServerUpdate') })))];
    if (both && !same) kids.push(el('div', { class: 'banner err', text: t('launchVersionsDiffer', g.version, v.version) }));
    else if (!both) kids.push(el('div', { class: 'hint', text: t('launchGameVersion', ver(g)) }));
    if (v.steamLibrary) kids.push(el('p', { class: 'hint', text: t('launchServerSteamLib') }));
    if (L.logFor === 'server' && (L.log.length || L.busy)) kids.push(logBox());
    return kids;
  }

  const $ = id => document.getElementById(id);
  return {
    show: () => { if (L.state && L.server === A.S.server) render(); return guard(() => ensure(true)); },
    refresh: () => guard(() => ensure(true)),
    serverChanged: () => { L.state = null; L.result = null; L.log = []; if (A.S.view === 'server') guard(() => ensure(true)); },
    texts: () => render(),
    startBlocked, todo, open, crashNote,
    start: () => script(true),
    _state: L,
  };
})();
