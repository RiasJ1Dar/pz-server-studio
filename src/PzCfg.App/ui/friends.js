'use strict';

// Mods that are not in the Workshop (a map from the world editor, a home-made mod): the game does not hand them to the players,
// so the app says so and packs them into an archive to send. It remembers of which files the last one was made.
window.Friends = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast, size } = A;
  const F = { state: null, busy: false, seq: 0 };

  const changed = () => { window.ModsView?.texts(); if (A.S.view === 'server') window.ConsoleView?.texts(); };
  function set(st) {
    const same = JSON.stringify(st) === JSON.stringify(F.state);
    F.state = st;
    if (!same) changed();
    return st;
  }

  // Quietly: a server that cannot be read is told about elsewhere.
  async function check(params = {}) {
    const server = A.S.server, seq = ++F.seq;
    if (!server || A.S.target === 'save') return set(null);
    try {
      const st = await call('friendMods', { server, ...params });
      return seq === F.seq ? set(st) : F.state;
    } catch { return F.state; }
  }

  async function pack() {
    F.busy = true; changed();
    try {
      const r = await guard(() => call('friendPack', { server: A.S.server }));
      if (!r || r.cancelled) return;
      if (r.server === A.S.server) { F.seq++; F.state = r; }
      toast(t('friendsPacked', r.path, size(r.size)));
      return r;
    } finally { F.busy = false; changed(); }
  }
  window.addEventListener('host:friendPack', e => toast(t('friendsPacking', e.detail.percent)));

  const cur = () => F.state && F.state.server === A.S.server && F.state.mods.length ? F.state : null;
  const day = at => new Date(at).toLocaleString(A.S.lang === 'en' ? 'en-GB' : 'uk-UA', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  const button = (again, off) => el('button', { class: 'btn sm', type: 'button', disabled: F.busy || off, title: off ? t('friendsSaveFirst') : null, 'data-tip': 'tipFriendsPack',
    onclick: async () => { if (await pack()) again?.(); } }, icon('download'), el('span', { text: t('friendsPack') }));
  const names = s => s.mods.map(m => m.name).join(', ');

  // The mods page and the "how friends connect" window: always, while there are such mods.
  function note(again, unsaved) {
    const s = cur();
    if (!s) return null;
    return el('div', { class: 'panel friends' },
      el('p', {}, el('b', { text: t('friendsTitle') + ' ' }), el('span', { text: names(s) + '.' })),
      el('p', { class: 'hint', text: t('friendsHint') }),
      el('div', { class: 'row' }, button(again, unsaved),
        s.at ? el('span', { class: s.state === 'old' ? 'badge warn' : 'muted', text: t(s.state === 'old' ? 'friendsOldShort' : 'friendsReady', day(s.at)) }) : null));
  }

  // The server page: one line, only while the friends still need an archive.
  function reminder() {
    const s = cur();
    if (!s || !['new', 'old'].includes(s.state)) return null;
    return el('div', { class: 'todo', id: 'friendsTodo' }, el('span', { text: s.state === 'old' ? t('friendsOld', day(s.at)) : t('friendsNew', names(s)) }),
      el('span', { class: 'row' }, button(),
        el('button', { class: 'btn ghost sm', type: 'button', text: t('friendsOff'), 'data-tip': 'tipFriendsOff', onclick: () => check({ remind: false }) })));
  }

  return { check, note, reminder, _state: F };
})();
