'use strict';
// "Servers…" dialog: a new server with the game's defaults, a copy, a new name, taking a server off the list.
(() => {
  const A = window.App;
  const { t, el, icon, toast, guard, call, $ } = A;

  function section(title, hint, ...rows) {
    return el('section', { class: 'srv-sec' }, el('h4', { text: title }), hint ? el('p', { class: 'hint', text: hint }) : null, ...rows);
  }

  function nameInput(value, label) {
    return el('input', { type: 'text', value: value ?? '', 'aria-label': label, placeholder: t('srvName'), maxlength: '64', spellcheck: 'false' });
  }

  function check(label) {
    const cb = el('input', { type: 'checkbox' });
    return [cb, el('label', { class: 'check' }, cb, el('span', { text: label }))];
  }

  async function done(r, message) {
    $('dlg').close();
    await A.setServers(r.servers, r.server);
    toast(message);
  }

  function open() {
    const cur = A.S.server;
    const body = $('dlgBody');
    const newName = nameInput('', t('srvNew'));
    const newBtn = el('button', { class: 'btn primary', type: 'button' }, icon('plus'), el('span', { text: t('srvCreate') }));
    newBtn.addEventListener('click', async () => {
      if (!A.confirmLeave()) return;
      const r = await guard(() => call('serverCreate', { name: newName.value.trim() }));
      if (r) await done(r, t('srvCreated', r.server));
    });
    const parts = [
      section(t('srvNew'), t('srvNewHint'), el('div', { class: 'row' }, newName, newBtn)),
      section(t('bundleOpenHead'), t('bundleOpenHint'), el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', onclick: () => openFile() }, icon('folder'), el('span', { text: t('bundleOpenBtn') })))),
    ];
    const own = [];
    if (cur) {
      const copyName = nameInput(cur + '_copy', t('srvCopy', cur));
      const [copyWorld, copyWorldLabel] = check(t('srvWithWorld'));
      const copyBtn = el('button', { class: 'btn', type: 'button' }, icon('layers'), el('span', { text: t('srvCopyBtn') }));
      copyBtn.addEventListener('click', async () => {
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverCopy', { from: cur, to: copyName.value.trim(), world: copyWorld.checked }));
        if (r) await done(r, t('srvCopied', cur, r.server));
      });

      const renName = nameInput(cur, t('srvRename', cur));
      const renBtn = el('button', { class: 'btn', type: 'button' }, icon('undo'), el('span', { text: t('srvRenameBtn') }));
      renBtn.addEventListener('click', async () => {
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverRename', { from: cur, to: renName.value.trim() }));
        if (r) await done(r, t('srvRenamed', cur, r.renamed, r.backup));
      });

      const [delWorld, delWorldLabel] = check(t('srvDeleteWorld'));
      const delBtn = el('button', { class: 'btn danger', type: 'button' }, icon('x'), el('span', { text: t('srvDeleteBtn', cur) }));
      delBtn.addEventListener('click', async () => {
        if (!window.confirm(t(delWorld.checked ? 'srvDeleteConfirmWorld' : 'srvDeleteConfirm', cur))) return;
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverDelete', { name: cur, world: delWorld.checked }));
        if (r) await done(r, t('srvDeleted', cur, r.dir));
      });

      own.push(
        section(t('bundleSaveHead', cur), t('bundleSaveHint'), el('div', { class: 'row' },
          el('button', { class: 'btn', type: 'button', onclick: () => saveFile(cur) }, icon('save'), el('span', { text: t('bundleSaveBtn') })))),
        section(t('srvCopy', cur), t('srvCopyHint'), el('div', { class: 'row' }, copyName, copyBtn), copyWorldLabel),
        section(t('srvRename', cur), t('srvRenameHint'), el('div', { class: 'row' }, renName, renBtn)),
        section(t('srvDelete', cur), t('srvDeleteHint'), delWorldLabel, el('div', { class: 'row' }, delBtn)));
    }
    const items = [{ id: 'new', title: t('srvNew'), body: () => parts }];
    if (cur) items.push({ id: 'own', title: t('srvTabOwn', cur), body: () => own });
    const draw = () => body.append(el('h3', { text: t('srvTitle') }), A.tabs('servers', items, () => A.redraw(body, draw)));
    body.replaceChildren();
    draw();
    $('dlg').showModal();
    if (newName.isConnected) newName.focus();
  }

  // The server's settings, mods and spawn points in one file. "path" is for the window tests: they have no file dialog.
  async function saveFile(server, path) {
    if (A.dirtyCount() && !window.confirm(t('bundleDirty'))) return;
    const r = await guard(() => call('bundleSave', { server, path }));
    if (!r || r.cancelled) return;
    const optionName = k => A.optionName('server', k);
    $('dlgBody').replaceChildren(...[
      el('h3', { text: t('bundleSaved', server) }),
      el('p', {}, el('code', { class: 'val', text: r.path })),
      el('p', { text: r.leftOut.length ? t('bundleLeftOut', r.leftOut.map(optionName).join(', ')) : t('bundleNoSecrets') }),
      r.mentions.length ? el('div', { class: 'banner' }, el('div', { text: t('bundleMentions', r.mentions.map(optionName).join(', ')) })) : null,
      r.skippedRegions.length ? el('div', { class: 'banner' }, el('div', { text: t('bundleSkipped', r.skippedRegions.join(', ')) })) : null,
      el('p', { class: 'hint', text: t('bundleNext') }),
    ].filter(Boolean));
  }

  async function openFile(path) {
    const b = await guard(() => call('bundleOpen', { path }));
    if (!b || b.cancelled) return;
    const name = nameInput(b.free, t('srvName'));
    const make = el('button', { class: 'btn primary', type: 'button' }, icon('plus'), el('span', { text: t('srvCreate') }));
    make.addEventListener('click', async () => {
      if (!A.confirmLeave()) return;
      const r = await guard(() => call('bundleCreate', { name: name.value.trim() }));
      if (r) await done(r, t('bundleCreated', r.server));
    });
    // A mod its owner did not have either came without its Workshop number: the numbers left over are shown on their own.
    const missing = [...b.mods.filter(m => !m.installed), ...b.extra.map(id => ({ id: t('bundleExtra', id), workshop: id }))];
    const page = id => 'https://steamcommunity.com/sharedfiles/filedetails/?id=' + id;
    $('dlgBody').replaceChildren(...[
      el('h3', { text: t('bundleOpened', b.file) }),
      el('p', { text: t('bundleFacts', b.settings, b.mods.length, b.regions, b.points) }),
      b.game && b.game !== b.gameHere ? el('div', { class: 'banner info' }, el('div', { text: t('bundleGame', b.game, b.gameHere) })) : null,
      missing.length ? el('section', { class: 'srv-sec' },
        el('h4', { text: t('bundleMissing') }),
        el('p', { class: 'hint', text: t('bundleMissingHint') }),
        el('div', { class: 'bundle-mods' }, el('table', { class: 'list' }, el('tbody', {}, ...missing.map(m => el('tr', {},
          el('td', {}, el('b', { text: m.name ?? m.id }), m.name ? el('div', { class: 'muted', text: m.id }) : null),
          el('td', { class: 'actions' }, m.workshop
            ? el('a', { class: 'btn sm', href: page(m.workshop), target: '_blank', rel: 'noopener', text: t('bundleWorkshop') })
            : el('span', { class: 'muted', text: t(m.name ? 'bundleLocal' : 'bundleUnknown') })))))))) : b.mods.length ? el('p', { class: 'hint', text: t('bundleAllMods') }) : null,
      section(t('srvName'), t('bundleNoPasswords'), el('div', { class: 'row' }, name, make)),
    ].filter(Boolean));
    if (!$('dlg').open) $('dlg').showModal();
    name.focus();
  }

  window.ServersView = { open, saveFile, openFile };
})();
