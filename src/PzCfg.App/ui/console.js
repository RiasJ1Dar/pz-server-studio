'use strict';

// The top of the "Server" view: what matters now. A running server: who is online, messages, kick, saving the world.
// A stopped one: what is missing for a start. Its log is folded below. The state itself, Start and Stop are in the header.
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
    // It has just stopped or come back: what the start script made of a crash is written a moment later.
    if (C.server === server && C.state && C.state.running !== window.ServerStatus.state.running) setTimeout(() => window.LaunchView.refresh(), 2500);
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
      g?.exists ? el('button', { class: 'btn ghost sm', type: 'button', 'data-tip': 'tipLogFile', onclick: () => guard(() => call('openLog')) }, icon('folder'), el('span', { text: t('slogOpen') })) : null);
    const title = [t('slogTitle'), g?.modProblems ? el('span', { class: 'badge warn', text: t('slogModCount', g.modProblems) }) : ''];
    if (!g?.exists) return A.fold('slog', false, title, head, el('p', { class: 'hint', text: t('slogNone') }));
    const when = g.modified ? new Date(g.modified).toLocaleString() : '';
    const list = g.entries.slice().reverse();
    return A.fold('slog', false, title, el('p', { class: 'hint', text: t('slogHint', g.path, when) }), head,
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
    const reason = el('input', { type: 'text', maxlength: '80', placeholder: t('rcReasonExample'), id: 'kickReason' });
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
    if (main) A.redraw(main, () => draw(main));
  }

  function draw(main) {
    const s = C.state;
    main.append(...window.ModNews.banners());
    const job = window.LiveMap.jobNote();
    if (job) main.append(job);
    if (!s) return;
    const ph = window.ServerStatus.phase();
    const ready = s.running && s.connected;
    if (ph === 'starting' || ph === 'stopping') main.append(el('div', { class: 'banner info', role: 'status', text: t(ph === 'stopping' ? 'srvStoppingHint' : 'srvStartingHint') }));
    else if (ready) main.append(onlinePanel(s));
    else if (s.running) main.append(el('div', { class: 'banner', role: 'status' }, el('div', { text: s.error || t(rconOn(s) ? 'srvNoAnswerHint' : 'srvNoRconHint') }), loadLine(s)), rconRow(s));
    else main.append(stoppedPanel(s));

    // Any command (advanced mode), with what was sent and answered.
    if (ready) main.append(A.S.mode === 'advanced' ? commandPanel() : A.fold('command', false, t('rcCommand'), el('p', { class: 'hint', text: t('rcCommandAdvanced') })));
    main.append(logPanel());
    if (C.log.length) {
      main.append(A.fold('rcLog', false, t('rcLog'), el('div', { class: 'rc-log', role: 'log' }, ...C.log.slice().reverse().map(l =>
        el('div', { class: 'rc-line' + (l.err ? ' err' : '') },
          el('span', { class: 'muted', text: l.time + ' ' }), el('code', { text: l.cmd }), el('pre', { text: l.text }))))));
    }
    const live = window.LiveMap.logPanel();
    if (live) main.append(live);
  }

  // For how long the server has run and, when it says so itself, its memory.
  function loadLine(s) {
    if (s.upMinutes == null) return null;
    const d = Math.floor(s.upMinutes / 1440), h = Math.floor(s.upMinutes / 60) % 24, m = s.upMinutes % 60;
    const gb = mb => (mb * 1e6 / 2 ** 30)  // the same gigabytes as in the start settings
      .toLocaleString(A.S.lang === 'en' ? 'en-GB' : 'uk-UA', { maximumFractionDigits: 1 });
    return el('p', { class: 'hint', id: 'srvLoad' }, t('srvUp', d ? t('durDH', d, h) : h ? t('durHM', h, m) : t('durM', m)),
      s.memory ? el('span', { 'data-tip': 'tipSrvMemory', text: ' · ' + t('srvMemory', gb(s.memory.used), gb(s.memory.max)) }) : null);
  }

  const rconOn = s => s.hasPassword && s.port > 0;
  const rconRow = s => rconOn(s) ? '' : el('div', { class: 'todo' }, el('span', { text: t('rcEnableHint') }),
    el('button', { class: 'btn sm', type: 'button', onclick: () => guard(enable) }, icon('plug'), el('span', { text: t('rcEnable') })));

  // Nothing runs: is everything there for a start?
  function stoppedPanel(s) {
    const todo = window.LaunchView.todo();
    return panel(t(todo?.length ? 'srvNotReady' : 'srvReady'),
      ...(todo ?? []).map(x => el('div', { class: 'todo' }, el('span', { text: x.text }),
        el('button', { class: 'btn sm', type: 'button', onclick: window.LaunchView.open }, el('span', { text: t('srvFix') })))),
      todo?.length ? null : el('p', { class: 'hint', text: t('srvReadyHint') }), window.LaunchView.crashNote(), rconRow(s), window.Friends.reminder());
  }

  // Who plays, a message to them, saving the world.
  function onlinePanel(s) {
    const players = s.players ?? [];
    const msg = el('input', { type: 'text', value: C.message, placeholder: t('rcMessageHint'), 'aria-label': t('rcMessage') });
    msg.addEventListener('input', e => { C.message = e.target.value; });
    const send = async () => {
      if (!C.message.trim()) return;
      const r = await run('message', { text: C.message }, t('rcSent'));
      if (r) { C.message = ''; render(); }
    };
    msg.addEventListener('keydown', e => { if (e.key === 'Enter') send(); });
    return panel([t('rcOnline', players.length),
      el('button', { class: 'btn sm', type: 'button', 'data-tip': 'tipSaveWorld', disabled: C.busy, onclick: () => run('save', {}, t('rcSaved')) }, icon('save'), el('span', { text: t('rcSave') }))],
      loadLine(s),
      players.length ? el('table', { class: 'list' }, el('tbody', {}, ...players.map(name => el('tr', {},
        el('td', {}, el('b', { text: name }), s.host === name ? el('span', { class: 'badge', text: ' ' + t('rcHost'), title: t('rcHostHint') }) : null),
        el('td', { class: 'actions' }, window.LiveMap.slot(name), s.host === name ? null : el('button', {
          class: 'btn sm danger', type: 'button', 'data-tip': 'tipKick', disabled: C.busy, onclick: () => askKick(name),
        }, icon('x'), el('span', { text: t('rcKick') }))))))) : el('p', { class: 'hint', text: t('rcNobody') }),
      el('div', { class: 'row' }, msg, el('button', { class: 'btn', type: 'button', 'data-tip': 'tipSend', disabled: C.busy, onclick: send }, el('span', { text: t('rcSend') }))));
  }

  function commandPanel() {
    const cmd = el('input', { type: 'text', class: 'mono', value: C.command, placeholder: 'players, servermsg "…", setaccesslevel "name" moderator…', 'aria-label': t('rcCommand'), spellcheck: 'false' });
    cmd.addEventListener('input', e => { C.command = e.target.value; });
    const exec = async () => {
      if (!C.command.trim()) return;
      A.folds.rcLog = true; // the answer is what the command was sent for
      await run('raw', { command: C.command });
      C.command = ''; render();
      document.querySelector('#consoleMain input.mono')?.focus();
    };
    cmd.addEventListener('keydown', e => { if (e.key === 'Enter') exec(); });
    return panel(t('rcCommand'), el('p', { class: 'hint', text: t('rcCommandHint') }),
      el('div', { class: 'row' }, cmd, el('button', { class: 'btn', type: 'button', disabled: C.busy, onclick: exec }, el('span', { text: t('rcRun') }))));
  }

  return {
    show: () => { window.Friends.check(); return guard(() => ensure(true)); },
    polled,
    quit: () => { C.server = A.S.server; return run('quit', {}, t('rcQuitting')); },
    serverChanged: () => { C.state = null; C.log = []; if (A.S.view === 'server') guard(() => ensure(true)); },
    texts: () => render(),
    _state: C,
  };
})();
