'use strict';

// The left half of the "Server" view: the running server's remote console (RCON) — who is online, messages, kick, save, stop, any command.
window.ConsoleView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast, $ } = A;
  const C = { state: null, server: null, log: [], busy: false, message: '', command: '',
    slog: null, slogFilter: localStorage.getItem('slogFilter') || 'mods' };

  async function ensure(force = false) {
    if (!A.S.server) { C.state = null; render(); return; }
    if (!force && C.state && C.server === A.S.server) { render(); return; }
    C.server = A.S.server;
    const [st, lg] = await Promise.all([window.ServerStatus.refresh(), loadLog()]);
    if (!st || C.server !== A.S.server) return;
    C.state = st;
    C.slog = lg ?? C.slog;
    render();
  }

  // Called after each poll of the server's state (status.js).
  async function polled(force = false) {
    if (A.S.view !== 'server' || C.busy) return;
    // Not while the user types: a refresh redraws the page and would take the focus away.
    if (!force && document.activeElement?.matches?.('#consoleMain input, #consoleMain textarea')) return;
    const server = A.S.server;
    const lg = await loadLog();
    if (server !== A.S.server || !window.ServerStatus.state) return;
    C.server = server;
    C.state = window.ServerStatus.state;
    C.slog = lg ?? C.slog;
    render();
  }

  // The server's own log (server-console.txt): newest first, filtered to errors or to problems that point at a mod.
  const loadLog = () => call('serverLog', { server: A.S.server, filter: C.slogFilter, max: 300 }).catch(() => null);

  async function setLogFilter(f) {
    C.slogFilter = f;
    localStorage.setItem('slogFilter', f);
    C.slog = await loadLog();
    render();
  }

  function logPanel() {
    const g = C.slog;
    const seg = el('div', { class: 'seg fit' }, [['mods', 'slogMods', g?.modProblems], ['errors', 'slogErrors', g?.errors], ['all', 'slogAll', null]].map(([v, k, n]) =>
      el('button', { type: 'button', class: C.slogFilter === v ? 'on' : null, onclick: () => guard(() => setLogFilter(v)) },
        t(k) + (n != null ? ` (${n})` : ''))));
    const head = el('div', { class: 'row wrap' }, seg,
      el('button', { class: 'btn sm', type: 'button', onclick: () => guard(async () => { C.slog = await loadLog(); render(); }) }, icon('refresh'), el('span', { text: t('rcRefresh') })),
      g?.exists ? el('button', { class: 'btn ghost sm', type: 'button', onclick: () => guard(() => call('openLog')) }, icon('folder'), el('span', { text: t('slogOpen') })) : null);
    if (!g?.exists) return panel(t('slogTitle'), head, el('p', { class: 'hint', text: t('slogNone') }));
    const when = g.modified ? new Date(g.modified).toLocaleString() : '';
    const list = g.entries.slice().reverse();
    return panel(t('slogTitle'), el('p', { class: 'hint', text: t('slogHint', g.path, when) }), head,
      list.length ? el('div', { class: 'slog', role: 'log' }, ...list.map(e => el('div', { class: 'slog-line ' + e.level.toLowerCase() },
        el('span', { class: 'slog-lv', text: e.level }),
        e.mod ? el('span', { class: 'badge warn', title: t('slogModHint'), text: e.mod }) : null,
        e.where ? el('span', { class: 'muted mono', text: e.where }) : null,
        e.count > 1 ? el('span', { class: 'badge', text: '×' + e.count }) : null,
        el('pre', { text: e.text }))))
        : el('p', { class: 'hint', text: t(C.slogFilter === 'all' ? 'slogEmpty' : 'slogClean') }));
  }

  function logLine(cmd, text, err) {
    const time = new Date().toLocaleTimeString();
    C.log.push({ time, cmd, text, err });
    if (C.log.length > 200) C.log.splice(0, C.log.length - 200);
  }

  // Who is kicked is clear from the button; why is asked only then.
  function askKick(name) {
    const reason = el('input', { type: 'text', maxlength: '200', placeholder: t('rcReasonExample'), id: 'kickReason' });
    const kick = () => { $('dlg').close(); run('kick', { user: name, text: reason.value.trim() }, t('rcKicked', name)); };
    reason.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); kick(); } });
    $('dlgBody').replaceChildren(
      el('h3', { text: t('rcKickTitle', name) }),
      el('p', { class: 'hint', text: t('rcKickConfirm') }),
      el('label', { class: 'kick-reason' }, el('span', { text: t('rcReason') }), reason),
      el('div', { class: 'row' }, el('button', { class: 'btn danger', type: 'button', onclick: kick }, icon('x'), el('span', { text: t('rcKick') }))));
    $('dlg').showModal();
    reason.focus();
  }

  async function run(action, params, done) {
    if (C.busy) return null;
    C.busy = true; render();
    let r = null;
    try {
      r = await call('rconAction', { server: C.server, action, ...params });
      logLine(r.command, r.reply || '—', !!r.error);
      if (r.error) { toast(r.error, true); r = null; } else if (done) toast(done);
    } catch (e) {
      logLine(params?.command ?? action, String(e.message ?? e), true);
      toast(String(e.message ?? e), true);
    } finally {
      C.busy = false;
    }
    await ensure(true);
    return r;
  }

  async function enable() {
    const r = await guard(() => call('rconEnable', { server: C.server }));
    if (!r) return;
    toast(r.running ? t('rcEnabledRestart') : t('rcEnabled'));
    await ensure(true);
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', {}, ...[].concat(title)), ...kids);

  function render() {
    const main = document.getElementById('consoleMain');
    if (!main) return;
    main.replaceChildren();
    const s = C.state;
    main.append(el('h2', {}, t('viewConsole'), el('span', { class: 'sub', text: A.S.server ?? '' })));
    main.append(el('p', { class: 'hint', text: t('rcIntro') }));
    main.append(...window.ModNews.banners());
    if (!s) return;

    const ready = s.running && s.connected;
    const ph = window.ServerStatus.phase();
    const between = ph === 'starting' || ph === 'stopping';
    const status = between ? el('span', { class: 'badge warn', text: t('srvSt_' + ph) })
      : !s.hasPassword || s.port <= 0 ? el('span', { class: 'badge warn', text: t('rcOff') })
      : !s.running ? el('span', { class: 'badge', text: t('rcStopped') })
      : s.connected ? el('span', { class: 'badge ok', text: t('srvSt_running') })
      : el('span', { class: 'badge err', text: t('rcNoAnswer') });
    main.append(panel([t('rcState'), ' ', status],
      el('p', { class: 'hint', text: t('rcPort', s.port) }),
      !s.hasPassword || s.port <= 0 ? el('div', { class: 'row' },
        el('button', { class: 'btn primary', type: 'button', onclick: () => guard(enable) }, icon('plug'), el('span', { text: t('rcEnable') })),
        el('span', { class: 'hint', text: t('rcEnableHint') })) : null,
      ph === 'stopping' ? el('p', { class: 'hint', text: t('srvStoppingHint') })
        : s.hasPassword && !s.running && !between ? el('p', { class: 'hint', text: t('rcStartFirst') }) : null,
      s.error && !between ? el('div', { class: 'banner', text: s.error }) : null,
      ready ? el('p', { class: 'hint', text: t('rcWorldHint') }) : null,
      el('div', { class: 'row wrap' },
        !s.running ? el('button', { class: 'btn primary', type: 'button', disabled: ph === 'starting', onclick: () => guard(() => window.ServerStatus.start()) },
          icon('play'), el('span', { text: t('launchRun') })) : null,
        ready ? el('button', { class: 'btn', type: 'button', disabled: C.busy, onclick: () => run('save', {}, t('rcSaved')) }, icon('save'), el('span', { text: t('rcSave') })) : null,
        ready ? el('button', { class: 'btn danger', type: 'button', disabled: C.busy, onclick: () => guard(() => window.ServerStatus.stop()) }, icon('stop'), el('span', { text: t('rcQuit') })) : null,
        el('button', { class: 'btn ghost', type: 'button', onclick: () => guard(() => ensure(true)) }, icon('refresh'), el('span', { text: t('rcRefresh') })))));
    // Everything below needs an answering server; without one only its log is left.
    if (!ready) { main.append(logPanel()); return; }

    // Players online
    const players = s.players ?? [];
    main.append(panel(t('rcOnline', players.length),
      players.length ? el('table', { class: 'list' }, el('tbody', {}, ...players.map(name => el('tr', {},
        el('td', {}, el('b', { text: name }), s.host === name ? el('span', { class: 'badge', text: ' ' + t('rcHost'), title: t('rcHostHint') }) : null),
        el('td', { class: 'actions' }, s.host === name ? null : el('button', {
          class: 'btn sm danger', type: 'button', disabled: C.busy, onclick: () => askKick(name),
        }, icon('x'), el('span', { text: t('rcKick') }))))))) : el('p', { class: 'hint', text: t('rcNobody') })));

    // Message to everyone
    const msg = el('input', { type: 'text', value: C.message, placeholder: t('rcMessageHint'), 'aria-label': t('rcMessage') });
    msg.addEventListener('input', e => { C.message = e.target.value; });
    const send = async () => {
      if (!C.message.trim()) return;
      const r = await run('message', { text: C.message }, t('rcSent'));
      if (r) { C.message = ''; render(); }
    };
    msg.addEventListener('keydown', e => { if (e.key === 'Enter') send(); });
    main.append(panel(t('rcMessage'), el('div', { class: 'row' }, msg,
      el('button', { class: 'btn', type: 'button', disabled: C.busy, onclick: send }, el('span', { text: t('rcSend') })))));

    // Any command (advanced mode)
    if (A.S.mode === 'advanced') {
      const cmd = el('input', { type: 'text', class: 'mono', value: C.command, placeholder: 'players, servermsg "…", setaccesslevel "name" moderator…', 'aria-label': t('rcCommand'), spellcheck: 'false' });
      cmd.addEventListener('input', e => { C.command = e.target.value; });
      const exec = async () => {
        if (!C.command.trim()) return;
        await run('raw', { command: C.command });
        C.command = ''; render();
        document.querySelector('#consoleMain input.mono')?.focus();
      };
      cmd.addEventListener('keydown', e => { if (e.key === 'Enter') exec(); });
      main.append(panel(t('rcCommand'), el('p', { class: 'hint', text: t('rcCommandHint') }),
        el('div', { class: 'row' }, cmd, el('button', { class: 'btn', type: 'button', disabled: C.busy, onclick: exec }, el('span', { text: t('rcRun') })))));
    } else {
      main.append(el('p', { class: 'hint', text: t('rcCommandAdvanced') }));
    }

    main.append(logPanel());

    if (C.log.length) {
      main.append(panel(t('rcLog'), el('div', { class: 'rc-log', role: 'log' }, ...C.log.slice().reverse().map(l =>
        el('div', { class: 'rc-line' + (l.err ? ' err' : '') },
          el('span', { class: 'muted', text: l.time + ' ' }), el('code', { text: l.cmd }), el('pre', { text: l.text }))))));
    }
  }

  return {
    show: () => guard(() => ensure(true)),
    polled,
    quit: () => { C.server = A.S.server; return run('quit', {}, t('rcQuitting')); },
    serverChanged: () => { C.state = null; C.log = []; if (A.S.view === 'server') guard(() => ensure(true)); },
    texts: () => render(),
    _state: C,
  };
})();
