'use strict';

// News about the server's Workshop mods: a mod updated after the server was started keeps friends out until a restart.
// The header shows a mark, the "Server" page says which mods and what to do. The host asks Steam at most every 15 minutes.
window.ModNews = (() => {
  const A = window.App;
  const { t, el, icon, call, $ } = A;
  const EVERY = 5 * 60000;
  const N = { data: null, server: null, busy: false };

  const active = () => A.S.target === 'server' && !!A.S.server;
  const items = (...statuses) => (N.server === A.S.server && active() ? N.data?.items ?? [] : []).filter(i => statuses.includes(i.status));
  const names = list => list.map(i => i.title ? '«' + i.title + '»' : '№ ' + i.id).join(', ');
  const day = s => s ? new Date(s).toLocaleString(A.S.lang === 'en' ? 'en-GB' : 'uk-UA', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : '—';

  async function check(force = false) {
    if (!active() || N.busy) return;
    const server = A.S.server;
    N.busy = true;
    if (force) window.LaunchView?.texts();
    let data = null;
    try { data = await call('modNews', { server, force }); } catch (e) { if (force) A.toast(e.message, true); }
    N.busy = false;
    if (server !== A.S.server) { check(); return; }
    if (data) Object.assign(N, { data, server });
    if (force && data?.error) A.toast(data.error, true);
    paint();
    if (A.S.view === 'server') {
      // A redraw would take the focus away from a field the user types in.
      const typing = m => document.activeElement?.matches?.(`#${m} input, #${m} textarea`);
      if (!typing('consoleMain')) window.ConsoleView?.texts();
      if (!typing('launchMain')) window.LaunchView?.texts();
    }
  }

  function paint() {
    const b = $('srvMods');
    const late = N.data?.running ? items('restart', 'old') : [];
    b.hidden = !late.length;
    if (b.hidden) return;
    b.replaceChildren(icon('alert'), el('span', { class: 'wide-only', text: t('modNewsMark') }), el('span', { class: 'cnt', text: late.length }));
    b.title = t('modNewsRestart', names(late));
    b.setAttribute('aria-label', b.title);
  }

  // What the user should know, for the top of the "Server" page: a line each, the whole story on a click.
  function banners() {
    const late = items('restart', 'old');
    const gone = items('gone');
    const d = N.data;
    const out = [];
    const note = (key, cls, title, ...lines) => {
      const box = A.fold(key, false, title, ...lines.map(text => el('div', { text })));
      box.className = 'banner fold ' + cls;
      out.push(box);
    };
    if (late.length && d.running) {
      note('newsLate', '', t('modNewsRestartShort', late.length), t('modNewsRestart', names(late)),
        t(d.where === 'game' ? 'modNewsRestartHost' : d.autoUpdate ? 'modNewsRestartServer' : 'modNewsRestartManual'));
    } else if (late.length) {
      note('newsOld', 'info', t('modNewsOldShort', late.length), t('modNewsOld', names(late)),
        t(d.where === 'game' ? 'modNewsOldGame' : d.autoUpdate ? 'modNewsOldServer' : 'modNewsOldManual'));
    }
    if (gone.length) note('newsGone', '', t('modNewsGoneShort', gone.length), t('modNewsGone', names(gone)));
    return out;
  }

  // One mod of the server's list: its name, state and versions.
  const of = id => (N.server === A.S.server ? N.data?.items ?? [] : []).find(i => i.id === id && i.status !== 'unknown') ?? null;
  const hint = i => t('modNewsDates', day(i.updated), day(i.installed));

  $('srvMods').addEventListener('click', () => A.showView('server'));
  setInterval(() => { if (document.visibilityState === 'visible') check(); }, EVERY);

  return {
    check, banners, of, hint,
    get busy() { return N.busy; },
    get checked() { return N.server === A.S.server && !!N.data?.checked; },
    // The server was started or stopped: what the mods are compared with has changed.
    running: up => { if (N.data && N.server === A.S.server && N.data.running !== undefined && N.data.running !== up) check(); },
    serverChanged: () => { if (N.server !== A.S.server) N.data = null; paint(); check(); },
    texts: paint,
    _state: N,
  };
})();
