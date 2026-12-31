'use strict';

// The server's state in the header: stopped, starting, running (how many players), and the Start / Stop button.
// The only place that polls the server; the "Server" page is told about every poll.
window.ServerStatus = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast, $ } = A;
  const POLL = 10000;
  const POLL_BUSY = 3000;
  const START_WAIT = 180000; // steamcmd may update the mods before the server's process appears
  const STOP_WAIT = 900000; // the game itself takes a minute or more to quit after it has saved the world, on a hard disk over two
  const Z = { state: null, server: null, starting: 0, seen: false, stopping: 0, timer: 0, busy: false };

  const active = () => A.S.target === 'server' && !!A.S.server;
  const hasRcon = s => s.hasPassword && s.port > 0;

  function phase() {
    const s = Z.state;
    if (!s) return 'unknown';
    const now = Date.now();
    if (s.running) {
      if (Z.stopping && now - Z.stopping < STOP_WAIT) return 'stopping';
      return Z.starting && now - Z.starting < START_WAIT ? 'starting' : 'running';
    }
    return Z.starting && now - Z.starting < START_WAIT ? 'starting' : 'stopped';
  }

  function take(s) {
    Z.state = s;
    window.ModNews?.state(s);
    if (s.running) {
      if (Z.starting) Z.seen = true;
      // Without RCON nothing tells when the start is over.
      if (s.connected || !hasRcon(s)) Z.starting = 0;
    } else {
      Z.stopping = 0;
      if (Z.seen) Z.starting = 0;
    }
    if (!Z.starting) Z.seen = false;
  }

  function paint() {
    const chip = $('srvChip');
    const run = $('srvRun');
    const ph = phase();
    chip.hidden = run.hidden = !active() || ph === 'unknown';
    A.paintSaveHint();
    if (chip.hidden) return;
    const s = Z.state;
    const players = s.connected ? s.players ?? [] : null;
    const quiet = ph === 'running' && !players;
    chip.className = 'srv-chip ' + (quiet ? 'quiet' : ph);
    chip.replaceChildren(el('span', { class: 'led', 'aria-hidden': 'true' }),
      el('span', { text: t('srvSt_' + ph) }),
      ph === 'running' && players ? el('span', { class: 'cnt', text: '· ' + t('srvPlayers', players.length) }) : '');
    chip.title = ph === 'running'
      ? players ? (players.length ? players.join(', ') : t('rcNobody')) : t(hasRcon(s) ? 'srvNoAnswerHint' : 'srvNoRconHint')
      : t(ph === 'stopping' ? 'srvStoppingHint' : 'srvChipHint');
    const up = s.running;
    run.replaceChildren(icon(up ? 'stop' : 'play'), el('span', { text: t(up ? 'srvStop' : 'srvStart') }));
    run.classList.toggle('danger', up);
    run.dataset.tip = up ? 'tipStop' : 'tipRun';
    run.disabled = Z.busy || ph === 'starting' && !up || ph === 'stopping';
  }

  async function refresh() {
    if (!active()) { paint(); return null; }
    const server = A.S.server;
    let s = null;
    try { s = await call('rcon', { server, quick: phase() === 'stopping' }); } catch { /* the page's own calls report errors */ }
    if (server !== A.S.server || !active()) return null;
    if (s) take(s);
    if (s?.kept?.length) {
      const names = s.kept.map(id => A.S.byId.get(id)?.name || id.split(':')[1]);
      toast(t('editsKept', names.slice(0, 5).join(', ') + (names.length > 5 ? '…' : '')), false, 15000);
      A.reloadServer();
    }
    paint();
    return s;
  }

  function schedule() {
    clearTimeout(Z.timer);
    const ph = phase();
    Z.timer = setTimeout(async () => {
      try {
        if (document.visibilityState === 'visible' && active() && await refresh()) await window.ConsoleView?.polled();
      } catch { /* the next poll tries again */ }
      schedule();
    }, ph === 'starting' || ph === 'stopping' ? POLL_BUSY : POLL);
  }

  async function again() {
    paint();
    if (await refresh()) await window.ConsoleView?.polled(true);
    schedule();
  }

  async function start() {
    if (Z.busy || !active()) return;
    if (A.dirtyCount() && !window.confirm(t('srvStartDirty'))) return;
    Z.busy = true; paint();
    try {
      const s = await refresh();
      if (!s || s.running) return;
      const why = await window.LaunchView.startBlocked();
      if (why !== null) { A.showView('server'); if (why) toast(why, true); return; }
      if (await window.LaunchView.start()) { Z.starting = Date.now(); Z.seen = false; }
    } finally {
      Z.busy = false;
      await again();
    }
  }

  async function stop() {
    if (Z.busy || !active()) return;
    const s = Z.state;
    if (!s?.connected) {
      A.showView('server');
      toast(t(s && hasRcon(s) ? 'srvNoAnswerHint' : 'srvNoRconHint'), true);
      return;
    }
    if (!window.confirm(t('rcQuitConfirm'))) return;
    Z.busy = true; Z.stopping = Date.now(); paint();
    try {
      if (!await window.ConsoleView.quit()) Z.stopping = 0;
    } finally {
      Z.busy = false;
      await again();
    }
  }

  $('srvChip').addEventListener('click', () => A.showView('server'));
  $('srvRun').addEventListener('click', () => guard(() => (Z.state?.running ? stop() : start())));
  schedule();

  return {
    refresh, start, stop, phase, paint,
    get state() { return Z.state; },
    serverChanged: () => {
      if (Z.server !== A.S.server) Object.assign(Z, { server: A.S.server, state: null, starting: 0, seen: false, stopping: 0 });
      paint();
      window.ModNews?.serverChanged();
      if (active()) refresh();
    },
  };
})();
