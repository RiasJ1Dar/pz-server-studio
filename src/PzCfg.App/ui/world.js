'use strict';

// The "World" page. Basements, bunkers and map changes are made in the world editor, a separate program; here they go
// onto the server: the editor's built mods are copied into the profile and turned on, the Bunker Lift is added, and the
// world is made anew (the game places basements only when it creates a world).
window.WorldView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const W = { state: null, server: null, busy: false, ed: null, edLang: null };
  const embedded = () => !!W.state?.editor?.embedded;

  async function load(force = false) {
    if (!A.S.server) { W.state = null; render(); return; }
    if (!force && W.state && W.server === A.S.server) { render(); return; }
    W.server = A.S.server;
    const st = await guard(() => call('worldState', { server: W.server }));
    if (!st || W.server !== A.S.server) return;
    W.state = st;
    render();
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', {}, ...[].concat(title)), ...kids);

  async function busy(fn) {
    if (W.busy) return null;
    W.busy = true; render();
    try { return await guard(fn); } finally { W.busy = false; render(); }
  }

  // A change of Mods=: say what happened, then show the server's new state everywhere.
  async function afterMods(r, okText) {
    if (!r) return;
    if (!r.ok) { toast(r.notes?.length ? r.notes.join('; ') : r.error, true); }
    else toast(okText + (r.backup ? ' ' + t('worldBackup', r.backup) : ''));
    await A.reloadServer();
    if (window.ModsView) window.ModsView.reload();
    window.Friends.check();
    await load(true);
  }

  // ---- the embedded editor (an iframe at /worlded/, served through the app; see worlded-host.js) ----
  const theme = () => document.documentElement.dataset.theme
    || (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark');

  function frame() {
    const box = document.getElementById('worldEditorBox');
    if (W.ed && W.edLang === A.S.lang) return W.ed;
    if (W.ed) W.ed.destroy();
    W.edLang = A.S.lang;
    W.ed = worldedFrame(box, { lang: A.S.lang, theme: theme(), title: t('worldEditor'), onInstall: installFrom });
    return W.ed;
  }

  // «Put on the server» in the editor: it has built the mod; it goes onto the server chosen here.
  async function installFrom(d) {
    if (!A.S.server) throw new Error(t('noServers'));
    const r = await call('worldInstallFrom', { server: A.S.server, modId: d.mod_id, dir: d.dir });
    if (!r.ok) throw new Error(r.notes?.length ? r.notes.join('; ') : r.error);
    await A.reloadServer();
    if (window.ModsView) window.ModsView.reload();
    window.Friends.check();
    const st = await guard(() => call('worldState', { server: A.S.server }));
    if (st) { W.state = st; W.server = A.S.server; }
    return { message: t('worldInstalledOn', r.name || d.mod_id, A.S.server) + (r.modBackup ? ' ' + t('worldModBackup', r.modBackup) : '') };
  }

  // The editor's button: start it, or, when it is not here, say where to get it.
  async function openEditor(modId) {
    if (embedded()) {
      if (modId) frame().goto({ mod: modId });
      return;
    }
    const ed = W.state?.editor;
    if (!ed?.dir || !ed.canStart) { notFound(); return; }
    const r = await busy(() => call('worldEditorOpen', { modId: modId ?? null }));
    if (!r) return;
    if (r.started && !r.running) toast(t('worldEditorSlow'), true);
    else if (!r.started) toast(modId && !r.moved ? t('worldEditorOpenAlready', modId) : t('worldEditorAlready'));
  }

  function notFound() {
    const ed = W.state?.editor;
    const dlg = document.getElementById('dlg');
    const body = document.getElementById('dlgBody');
    body.replaceChildren(
      el('h3', { text: t('worldEditor') }),
      el('p', { text: ed?.dir ? t('worldEditorBroken', ed.dir) : t('worldEditorMissing') }),
      el('p', {}, el('a', { href: ed?.repo ?? 'https://github.com/RiasJ1Dar/pz-world-editor', target: '_blank', rel: 'noopener', text: t('worldEditorGet') })),
      el('p', { class: 'hint', text: t('worldEditorWhere') }),
      el('div', { class: 'row' }, el('button', { class: 'btn', type: 'button', onclick: async () => { dlg.close(); await pick(); } }, icon('folder'), el('span', { text: t('worldEditorPickBtn') }))));
    dlg.showModal();
  }

  async function pick() {
    const st = await guard(() => call('worldEditorPick', { server: A.S.server }));
    if (st) { W.state = st; render(); toast(t('worldEditorFound', st.editor.dir)); }
  }

  function editorPanel(s) {
    const ed = s.editor;
    if (ed.embedded) return panel(t('worldEditor'),
      el('p', { class: 'hint', text: t('worldEditorEmbeddedIntro', ed.modsDir ?? '—') }),
      el('div', { class: 'row wrap' },
        el('button', { class: 'btn primary', type: 'button', onclick: () => openEditor(null) }, icon('map'), el('span', { text: t('worldEditorShow') }))));
    const ok = ed.dir && ed.canStart;
    return panel(t('worldEditor'),
      el('p', { class: 'hint', text: t('worldEditorIntro') }),
      ok ? el('p', { class: 'hint mono world-path', text: ed.dir }) : el('div', { class: 'banner', text: t('worldEditorMissing') }),
      el('div', { class: 'row wrap' },
        el('button', { class: 'btn primary', type: 'button', disabled: W.busy, onclick: () => openEditor(null) }, icon('map'), el('span', { text: t('worldEditorOpen') })),
        ok ? null : el('a', { class: 'btn', href: ed.repo, target: '_blank', rel: 'noopener' }, icon('download'), el('span', { text: t('worldEditorGet') })),
        el('button', { class: 'btn ghost sm', type: 'button', onclick: pick }, icon('folder'), el('span', { text: t('worldEditorPickBtn') }))));
  }

  function modCard(m, s) {
    const tags = [];
    if (m.basements) tags.push(el('span', { class: 'badge', text: t('worldBasements', m.basements) }));
    if (m.maps.length) tags.push(el('span', { class: 'badge', title: m.maps.join(', '), text: t('worldOwnMap') }));
    if (m.lift) tags.push(el('span', { class: 'badge', title: t('worldLiftHint'), text: t('worldLift') }));
    let status, cls = 'hint';
    if (!m.built) status = t('worldNotBuilt');
    else if (m.inMods && m.upToDate) { status = t('worldOn'); cls = 'hint ok-text'; }
    else if (m.installed && !m.upToDate) { status = t('worldNewer'); cls = 'hint warn-text'; }
    else if (m.installed) { status = t('worldInstalledOff'); cls = 'hint warn-text'; }
    else status = t('worldNotInstalled');
    const acts = el('div', { class: 'row' });
    if (m.inEditor && m.built && (!m.installed || !m.upToDate))
      acts.append(el('button', { class: 'btn primary sm', type: 'button', 'data-tip': 'tipInstall', disabled: W.busy, onclick: () => install(m) }, icon('download'),
        el('span', { text: m.installed ? t('worldUpdate') : t('worldInstall') })));
    else if (m.installed && m.needs?.length && m.needs.every(n => n.installed)) acts.append(needsButton(m));
    else if (m.installed && m.mapOff?.length) acts.append(mapButton(m));
    else if (m.installed && !m.inMods)
      acts.append(el('button', { class: 'btn primary sm', type: 'button', 'data-tip': 'worldInstalledOff', disabled: W.busy, onclick: () => enable(m) }, icon('puzzle'), el('span', { text: t('worldEnable') })));
    if (m.project) acts.append(el('button', { class: 'btn ghost sm', type: 'button', 'data-tip': 'tipEditMod', disabled: W.busy, onclick: () => openEditor(m.id) }, icon('map'), el('span', { text: t('worldEdit') })));
    return el('div', { class: 'world-mod' },
      el('div', { class: 'head' }, el('b', { text: m.name }), m.name !== m.id ? el('span', { class: 'muted mono', text: m.id }) : null, el('span', { class: 'tags' }, ...tags)),
      el('p', { class: cls, text: status }),
      m.stale ? el('p', { class: 'hint warn-text', text: t('worldStale') }) : null,
      m.lift && m.inMods && !s.liftMod.inMods ? el('p', { class: 'hint warn-text', text: t('worldLiftMissing') }) : null,
      m.needs?.length ? el('p', { class: 'hint warn-text', text: needsText(m) }) : null,
      m.mapOff?.length ? el('p', { class: 'hint warn-text', text: mapOffText(m) }) : null,
      acts.childElementCount ? acts : null);
  }

  async function install(m) {
    if (m.installed && !window.confirm(t('worldUpdateConfirm', m.name))) return;
    const r = await busy(() => call('worldInstall', { server: A.S.server, modId: m.id }));
    if (r?.modBackup) toast(t('worldModBackup', r.modBackup));
    await afterMods(r, t('worldInstalled', m.name));
  }

  // The mod is on, but a mod it requires is not in the server's list (see "needs" in BridgeWorld).
  const needsText = m => t(m.needs.every(n => n.installed) ? 'worldNeedsOff' : 'worldNeedsMissing', m.name, m.needs.filter(n => !n.installed).concat(m.needs.filter(n => n.installed)).map(n => n.name).join(', '));
  const needsButton = m => el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, title: needsText(m), onclick: () => enable(m) }, icon('puzzle'), el('span', { text: t('worldNeedsOn') }));

  // The mod is on, but its map is not in Map= (somebody edited the line by hand): turning the mod on again writes it there.
  const mapOffText = m => t('worldMapOff', m.name, m.mapOff.join('; '));
  const mapButton = m => el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, title: mapOffText(m), onclick: () => enable(m) }, icon('map'), el('span', { text: t('worldMapOn') }));

  async function enable(m) {
    const r = await busy(() => call('worldEnable', { server: A.S.server, modId: m.id }));
    await afterMods(r, t('worldEnabled', m.name));
  }

  const spawnText = m => m.spawns.map(p => p.inside ? t('worldSpawnInside', p.x, p.y, p.z) : t('worldSpawnEntrance', p.x, p.y)).join('; ');

  // New characters start in this mod's bunkers: the server's spawn regions become one region with its points.
  async function spawnHere(m) {
    const old = (m.spawns.some(p => p.guess) ? '\n\n' + t('worldSpawnGuess') : '') + (m.spawnMissing ? '\n\n' + t('worldSpawnMissing', m.spawnMissing) : '');
    if (!window.confirm(t('worldSpawnConfirm', A.S.server, m.name) + old)) return;
    const r = await busy(() => call('worldSpawnSet', { server: A.S.server, mod: m.id }));
    if (!r) return;
    toast(t('worldSpawnDone', r.name, r.count, r.backup ?? '—'));
    await load(true);
  }

  const onlyNew = why => why !== 'zones';

  // The world was made before these mods: put their basements and house changes into it (server stopped, copy first).
  async function resetWorld() {
    const r = W.state.reset;
    let text = t('worldResetConfirm', r.mods.join(', '), A.S.server, r.added.length, r.chunks);
    if (r.wholeMap) text += '\n\n' + t('worldResetWholeMap');
    if (r.refused.length) text += '\n\n' + t('worldResetRefused', r.refused.join('; '));
    if (!window.confirm(text)) return;
    const res = await busy(() => call('worldResetApply', { server: A.S.server }));
    if (!res) return;
    toast(res.nothing ? t('worldResetNothing') : t('worldResetDone', res.added.length, res.chunks, res.backup));
    await load(true);
  }

  async function addLift() {
    const r = await busy(() => call('worldAddLift', { server: A.S.server }));
    await afterMods(r, t('worldLiftAdded'));
  }

  async function newWorld() {
    if (!window.confirm(t('worldNewConfirm', A.S.server))) return;
    const r = await busy(() => call('worldNewWorld', { server: A.S.server }));
    if (!r) return;
    toast(t('worldMoved', r.dir));
    await load(true);
  }

  async function copyWorld() {
    const r = await busy(() => call('worldCopy', { server: A.S.server }));
    if (!r) return;
    toast(t('worldCopied', r.dir));
    await load(true);
  }

  const size = A.size;

  // The server under the embedded editor: its world mods, the Bunker Lift and the world itself, in one line.
  function strip(s) {
    const box = el('div', { class: 'world-strip' }, el('b', { text: t('worldStripServer', A.S.server) }));
    // An old map the editor turned into a B42 mod has no project, so the editor's own "Put on the server" is not there for it.
    const onServer = s.mods.filter(m => m.installed || (m.inEditor && m.built && !m.project));
    if (!onServer.length) box.append(el('span', { class: 'hint', text: t('worldStripNone') }));
    for (const m of onServer) {
      const chip = el('span', { class: 'ws-mod', title: m.id });
      chip.append(el('span', { text: m.name }));
      if (m.needs?.length) chip.append(' ', el('span', { class: 'warn-text', 'data-needs': '', title: needsText(m), text: '⚠ ' + t('worldNeeds', m.needs.map(n => n.name).join(', ')) }));
      if (m.mapOff?.length) chip.append(' ', el('span', { class: 'warn-text', 'data-map-off': '', title: mapOffText(m), text: '⚠ ' + t('worldMapOffShort') }));
      if (m.needs?.length && m.upToDate) { if (m.needs.every(n => n.installed)) chip.append(' ', needsButton(m)); }
      else if (m.mapOff?.length && m.upToDate) chip.append(' ', mapButton(m));
      else if (m.inMods && m.upToDate) chip.append(el('span', { class: 'ok-text', text: ' ✓' }));
      else if (m.inEditor && m.built && !m.upToDate) chip.append(' ', el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, title: t(m.installed ? 'worldNewer' : 'worldNotInstalled'), onclick: () => install(m) }, el('span', { text: t(m.installed ? 'worldUpdate' : 'worldInstall') })));
      else if (!m.inMods) chip.append(' ', el('button', { class: 'btn sm', type: 'button', disabled: W.busy, title: t('worldInstalledOff'), onclick: () => enable(m) }, el('span', { text: t('worldEnable') })));
      if (m.project) chip.append(el('button', { class: 'btn icon ghost sm', type: 'button', title: t('worldEdit'), 'aria-label': t('worldEdit') + ': ' + m.name, onclick: () => frame().goto({ mod: m.id }) }, icon('map')));
      // What the server's world cannot take from this mod: all of it (a world of its own, a town in place of the game's), or only its zones
      const lacks = m.inMods ? m.newWorld ?? [] : [];
      if (lacks.length) chip.append(' ', el('span', { class: lacks.some(onlyNew) ? 'warn-text' : 'hint', 'data-lacks': lacks.join(' '),
        title: lacks.map(w => t('worldLacks_' + w)).join('\n'), text: lacks.some(onlyNew) ? '⚠ ' + t('worldLacksAll') : t('worldLacksZones') }));
      if (m.spawns.length && m.spawnHere) chip.append(' ', el('span', { class: 'ok-text', title: t('worldSpawnHereTitle', spawnText(m)), text: t('worldSpawnHere') }));
      if (m.spawns.some(p => p.guess) && m.inMods) chip.append(' ', el('span', { class: 'warn-text', title: t('worldSpawnGuess'), text: '⚠ ' + t('worldSpawnOld') }));
      else if (m.spawnMissing && m.inMods) chip.append(' ', el('span', { class: 'warn-text', title: t('worldSpawnMissing', m.spawnMissing), text: '⚠ ' + t('worldSpawnOld') }));
      else if (m.spawns.length && m.inMods) chip.append(' ', el('button', { class: 'btn ghost sm', type: 'button', disabled: W.busy, title: t('worldSpawnTitle', spawnText(m)), onclick: () => spawnHere(m) }, icon('pin'), el('span', { text: t('worldSpawnSet') })));
      box.append(chip);
    }
    if (s.mods.some(m => m.lift && m.inMods) && !s.liftMod.inMods)
      box.append(el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, title: t('worldLiftMissing'), onclick: addLift }, icon('puzzle'), el('span', { text: t('worldLiftAdd') })));
    if (s.world && s.mods.some(m => m.inMods && (m.newWorld ?? []).some(onlyNew))) box.append(el('button', { class: 'btn warn sm', type: 'button', disabled: W.busy,
      title: t('worldLacksTitle'), 'data-act': 'new-world', onclick: newWorld }, icon('refresh'), el('span', { text: t('worldNew') + '…' })));
    if (s.reset) box.append(el('button', { class: 'btn warn sm', type: 'button', disabled: W.busy,
      title: t('worldResetTitle', s.reset.mods.join(', '), s.reset.added.length, s.reset.chunks), onclick: resetWorld }, icon('refresh'), el('span', { text: t('worldResetBtn') })));
    box.append(el('span', { class: 'grow' }));
    // The world itself and the editor's folder: seldom needed, so in a menu over the line.
    const item = (name, text, title, onclick, cls = null) => el('button', { type: 'button', class: cls, disabled: W.busy, title, onclick: () => { menu.hidePopover(); onclick(); } }, icon(name), el('span', { text }));
    const menu = el('div', { id: 'worldMenu', class: 'menu', popover: 'auto' },
      el('div', { class: 'menu-head' }, el('span', { text: t(s.world ? 'worldFolder' : 'worldNone') }), s.world ? el('code', { text: s.worldDir }) : null),
      s.world ? item('save', t('worldCopy'), s.worldDir, copyWorld) : null,
      s.world ? item('refresh', t('worldNew'), t('worldSaveIntro'), newWorld, 'danger') : null,
      item('folder', t('worldWorkChange'), t('worldWorkTitle', s.editor.work ?? '—'), pickWork),
      item('key', t('worldKey'), t('worldKeyTitle'), askKey));
    const open = el('button', { class: 'btn sm', type: 'button', popovertarget: 'worldMenu' }, icon('more'), el('span', { text: t('worldMenu') }));
    menu.addEventListener('beforetoggle', () => {
      const r = open.getBoundingClientRect();
      Object.assign(menu.style, { top: 'auto', left: 'auto', bottom: innerHeight - r.top + 6 + 'px', right: document.documentElement.clientWidth - r.right + 'px' });
    });
    box.append(open, menu);
    // Mods on the server that get in each other's way on the map (the editor works it out)
    if (s.conflicts?.length) box.append(el('div', { class: 'ws-conflicts' },
      el('b', { text: '⚠ ' + t('worldConflicts', s.conflicts.length) }),
      el('ul', {}, ...s.conflicts.map(c => el('li', { title: (c.mods ?? []).join(' ↔ ') + (c.at ? ' · ' + c.at.join(',') : ''), text: c.text || (c.mods ?? []).join(' ↔ ') })))));
    return box;
  }

  // The editor's work folder (its projects, mods and tools): chosen here, then the editor starts again there.
  async function pickWork() {
    const r = await guard(() => call('worldEditorWorkPick'));
    if (!r) return;
    if (!r.known && !window.confirm(t('worldWorkUnknown', r.dir))) return;
    await setWork(r.dir);
  }
  async function setWork(dir) {
    const r = await busy(() => call('worldEditorWorkSet', { dir }));
    if (!r) return null;
    await editorAgain(t('worldWorkSet', r.work));
    return r;
  }
  async function editorAgain(said) {
    if (W.ed) { W.ed.destroy(); W.ed = null; }
    toast(said);
    await load(true);
  }

  // The key for street pictures in the editor's photos. It is only ever sent to the app, never read back.
  function askKey() {
    const dlg = A.$('dlg');
    const has = W.state.editor.mapillary;
    const key = el('input', { type: 'password', id: 'mapillaryKey', autocomplete: 'off', spellcheck: 'false', maxlength: '4096', placeholder: has === 'saved' ? '••••••••' : 'MLY|…' });
    const save = el('button', { class: 'btn primary', type: 'button', disabled: true, onclick: () => keep(key.value.trim()) }, icon('save'), el('span', { text: t('worldKeySave') }));
    const keep = async value => {
      dlg.close();
      const r = await busy(() => call('worldEditorKeySet', { key: value }));
      if (r) await editorAgain(t(r.saved ? 'worldKeySaved' : 'worldKeyRemoved'));
    };
    key.addEventListener('input', () => { save.disabled = !key.value.trim(); });
    key.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); if (!save.disabled) save.click(); } });
    A.$('dlgBody').replaceChildren(
      el('h3', { text: t('worldKeyHead') }),
      el('p', { text: t('worldKeyWhat') }),
      el('p', { class: 'hint' }, t('worldKeyHow') + ' ', el('a', { href: 'https://www.mapillary.com/dashboard/developers', target: '_blank', rel: 'noopener', text: 'mapillary.com/dashboard/developers' })),
      has !== 'none' ? el('p', { class: 'hint', text: t(has === 'saved' ? 'worldKeyHas' : 'worldKeyVariable') }) : '',
      el('label', { class: 'kick-reason' }, el('span', { text: t('worldKeyField') }), key),
      el('p', { class: 'hint', text: t('worldKeyWhere') }),
      el('div', { class: 'row' }, save,
        has === 'saved' ? el('button', { class: 'btn', type: 'button', onclick: () => keep('') }, icon('x'), el('span', { text: t('worldKeyRemove') })) : ''));
    dlg.showModal();
    key.focus();
  }

  function render() {
    const main = document.getElementById('worldMain');
    if (!main) return;
    const box = document.getElementById('worldEditorBox');
    const bar = document.getElementById('worldStrip');
    const s = W.state;
    const inEditor = embedded() && !!A.S.server;
    box.hidden = !inEditor;
    bar.hidden = !inEditor;
    main.hidden = inEditor;
    if (inEditor) {
      frame();
      bar.replaceChildren(strip(s));
      return;
    }
    main.replaceChildren();
    main.append(el('h2', {}, t('viewWorld'), el('span', { class: 'sub', text: A.S.server ?? '' })));
    if (!A.S.server) { main.append(el('div', { class: 'empty', text: t('noServers') })); return; }
    if (!s) return;
    main.append(editorPanel(s));

    main.append(panel(t('worldMods'),
      el('p', { class: 'hint', text: t('worldModsIntro', s.editor.modsDir ?? '—', s.profileMods) }),
      s.mods.length ? el('div', { class: 'world-mods' }, ...s.mods.map(m => modCard(m, s))) : el('p', { class: 'hint', text: t('worldNoMods') })));

    const needLift = s.mods.some(m => m.lift && m.inMods);
    main.append(panel(t('worldLiftTitle'),
      el('p', { class: 'hint', text: t('worldLiftIntro', s.liftMod.workshopId) }),
      s.liftMod.inMods ? el('p', { class: 'hint ok-text', text: t('worldLiftOn') })
        : el('div', { class: 'row' }, el('button', { class: needLift ? 'btn primary sm' : 'btn sm', type: 'button', disabled: W.busy, onclick: addLift }, icon('puzzle'), el('span', { text: t('worldLiftAdd') })))));

    main.append(panel(t('worldSave'),
      el('p', { class: 'hint', text: t('worldSaveIntro') }),
      s.world ? el('div', {},
        el('p', { class: 'hint mono world-path', text: s.worldDir }),
        el('div', { class: 'row' },
          el('button', { class: 'btn sm', type: 'button', disabled: W.busy, onclick: copyWorld }, icon('save'), el('span', { text: t('worldCopy') })),
          el('button', { class: 'btn danger sm', type: 'button', disabled: W.busy, onclick: newWorld }, icon('refresh'), el('span', { text: t('worldNew') }))))
        : el('p', { class: 'hint', text: t('worldNone') })));
  }

  // The world copies, shown in the "Backups" dialog (restoring replaces the world, so it sits with the other restores).
  async function backupsSection(server, done) {
    const st = await guard(() => call('worldState', { server }));
    if (!st) return null;
    const rows = (st.backups ?? []).map(b => el('div', { class: 'world-backup', title: b.path },
      el('div', { class: 'wb-main' },
        el('strong', { text: b.time }),
        el('span', { class: 'hint', text: t('worldSrc_' + b.source) + ' · ' + t('worldFiles', b.files, size(b.size)) })),
      el('button', { class: 'btn sm', type: 'button', onclick: async () => {
        if (!window.confirm(t('worldRestoreConfirm', b.time, server))) return;
        const r = await guard(() => call('worldRestore', { server, id: b.id }));
        if (!r) return;
        toast(r.aside ? t('worldRestoredAside', b.time, r.aside) : t('worldRestored', b.time));
        W.state = null;
        if (done) done();
      } }, icon('undo'), el('span', { text: t('worldRestore') })),
      b.id.startsWith('app:') ? el('button', { class: 'btn icon ghost sm danger', type: 'button', title: t('worldBackupDelete'), 'aria-label': t('worldBackupDelete'), onclick: async () => {
        if (!window.confirm(t('worldBackupDeleteConfirm', b.time))) return;
        const r = await guard(() => call('worldBackupDelete', { server, id: b.id }));
        if (!r) return;
        toast(t('worldBackupDeleted', r.path));
        W.state = null;
        if (done) done();
      } }, icon('x')) : null));
    const sp = await guard(() => call('backupSpace', { server }));
    const space = sp ? el('div', { class: 'world-space' },
      el('h3', { text: t('spaceTitle') }),
      el('p', { class: 'hint', text: t('spaceLine', sp.root, size(sp.total), size(sp.settings), sp.settingsCount, size(sp.worlds), sp.worldsCount,
        size(sp.mods), sp.modsCount, size(sp.deleted), sp.deletedCount) }),
      el('p', { class: 'hint', text: t('spaceRules') }),
      sp.deletedCount ? el('div', { class: 'row' }, el('button', { class: 'btn sm', type: 'button', onclick: async () => {
        if (!window.confirm(t('spaceDeletedConfirm', sp.deletedCount))) return;
        const r = await guard(() => call('deletedRecycle'));
        if (!r) return;
        toast(t('spaceDeletedDone', r.count));
        if (done) done();
      } }, icon('x'), el('span', { text: t('spaceDeleted') }))) : null) : null;
    return el('div', { class: 'world-backups-section' },
      el('h3', { text: t('worldBackups') }),
      el('p', { class: 'hint', text: t('worldBackupsIntro') }),
      st.world ? el('div', { class: 'row' }, el('button', { class: 'btn sm', type: 'button', onclick: async () => {
        const r = await guard(() => call('worldCopy', { server }));
        if (r) { toast(t('worldCopied', r.dir)); W.state = null; if (done) done(true); }
      } }, icon('save'), el('span', { text: t('worldCopy') }))) : null,
      rows.length ? el('div', { class: 'world-backups' }, ...rows) : el('p', { class: 'hint', text: t('worldBackupsNone') }),
      space);
  }

  // The editor answers for old mods' spawns (api/mod_spawns) only once it runs: ask again when it says it is ready,
  window.addEventListener('message', e => {
    const d = e.data;
    // and the conflicts between the server's mods
    if (d && d.source === 'pzwe' && d.type === 'ready' && A.S.view === 'world' && W.state)
      guard(() => load(true));
  });

  window.addEventListener('host:editorConverted', () => { if (A.S.view === 'world') guard(() => load(true)); });

  // A place from the live map or from the tablet in the game.
  async function goto(x, y) {
    A.showView('world');
    await load();
    if (embedded()) frame().goto({ x, y });
  }

  return {
    goto,
    backupsSection,
    setWork,
    // The work folder was changed elsewhere (the first start): the editor's page is made anew when it is next shown.
    editorMoved: async () => {
      if (W.ed) { W.ed.destroy(); W.ed = null; }
      W.state = null;
      if (A.S.view === 'world') await load(true);
    },
    show: () => guard(() => load(true)),
    serverChanged: () => { W.state = null; if (A.S.view === 'world') guard(() => load(true)); },
    texts: () => render(),
    _state: W,
  };
})();
