// The "Live map" page with the real LiveMap service (in the test's own folder) and a stand-in for the game (livemap.game.ps1).
T.run(async () => {
  const L = LiveMap._state, page = T.$('view-livemap');
  const toast = () => T.$('toast').textContent;
  const inner = () => page.querySelector('iframe').contentDocument;
  if (!App.S.init.liveMap) { T.check('this build has LiveMap', false, 'artifacts/livemap/embed is missing'); return; }

  // ---------- turning it on ----------
  await T.view('livemap');
  await T.wait('asks whose map it is', () => T.$('lmOwner') && T.$('lmSetup'), () => page.textContent);
  T.check('starts with Windows unless told otherwise', T.$('lmAuto').checked);
  T.check('names the server the mods go to', page.textContent.includes(App.t('lmSetupMods', 'main')), page.textContent);
  const names = L.state.owners.join();
  T.$('lmOwner').value = 'Boss'; T.$('lmOwner').dispatchEvent(new Event('input'));
  T.$('lmLan').click();
  await T.shot('setup');
  T.$('lmSetup').click();
  await T.wait('the service runs and its page is shown', () => L.state?.running && L.ready, () => JSON.stringify(L.state) + toast(), 40);
  await T.wait('its mods and RCON are on the server', () => L.state.mods?.missing.length === 0 && L.state.mods.rcon, () => JSON.stringify(L.state.mods) + toast(), 20);
  const opt = k => App.S.byId.get('server:' + k).value;
  await T.wait('in Mods=, without the tablet that is not in the Workshop yet', () => ['LiveMapAdmin', 'LiveMapMinimap'].every(m => opt('Mods').includes(m)) && !opt('Mods').includes('Tablet'), () => opt('Mods'));
  T.check('and in WorkshopItems=, next to what was there', opt('WorkshopItems').includes('3857724728') && opt('WorkshopItems').includes('99999999999'), opt('WorkshopItems'));
  await T.wait('the strip names the server and the players', () => page.textContent.includes(App.t('lmServer', 'main')) && page.textContent.includes(App.t('lmPlayers', 3)), () => T.$('liveStrip').textContent);
  await T.wait('the map is drawn', () => inner().querySelector('.leaflet-container') && inner().body.textContent.includes('Olena'), () => inner().body.innerText);
  await T.shot('map');
  T.check('no label is cut', !T.cut().length, T.cut().join(' | '));

  // ---------- the token stays in the app ----------
  const get = async (p, o) => (await fetch('/livemap/' + p, o)).status;
  T.check('the page cannot reach the service\'s own controls', await get('api/host/status') === 403 && await get('api/%68ost/status') === 403 && await get('api//host/status') !== 200 && await get('x/../api/host/audit') === 403
    && await get('api/host/shutdown', { method: 'POST', body: '{}' }) === 403);
  T.check('but what a phone may', await get('api/state') === 200);
  T.check('and gets no token', !/token/i.test(JSON.stringify(L.state)));

  // ---------- from the map to the app ----------
  const host = async (type, key) => {
    page.querySelector('iframe').contentWindow.postMessage({ livemap: 1, type, ...(type === 'player' ? { user: 'Olena' } : { x: 10950, y: 10150 }) }, location.origin);
    let b = null;
    await T.until(() => (b = [...inner().querySelectorAll('button.host')].find(x => x.textContent === key)));
    if (!b) throw new Error('no button "' + key + '": ' + [...inner().querySelectorAll('.leaflet-popup')].map(x => x.innerText));
    await T.shot('popup-' + type);
    b.click();
  };
  const asked = T.asked.length;
  await host('goto', 'Зробити точкою появи');
  await T.wait('a place becomes a spawn point after a question', () => T.asked.length === asked + 1 && toast().includes('main'), toast);
  const has = async (x, y) => (await App.call('spawns', { server: 'main' })).regions.some(r => r.editable && r.professions.some(p => p.name === 'unemployed' && p.points.some(q => q[0] === x && q[1] === y)));
  T.check('it is in the server\'s own region', await has(10950, 10150));
  await host('player', 'Відкрити у «Гравцях»');
  await T.wait('a player opens in "Players"', () => App.S.view === 'players' && PlayersView._state.query === 'Olena', () => App.S.view);

  // ---------- from the app to the map ----------
  window.__fake.rcon = () => ({ port: 27015, hasPassword: true, running: true, connected: true, host: null, players: ['Boss', 'Olena', 'Ghost'] });
  await T.view('server'); await ServerStatus.refresh();
  const slot = n => T.$('consoleMain').querySelector(`[data-lm="${n}"] button`);
  await T.wait('players on the map have the menu, others do not', () => slot('Olena') && slot('Boss') && !slot('Ghost'), () => T.$('consoleMain').innerText);
  const menu = () => T.$('lmPlayerMenu');
  const pick = async (n, text) => { slot(n).click(); await T.until(() => menu()); T.button(menu(), text).click(); };
  slot('Olena').click(); await T.until(() => menu()); await T.shot('menu');
  T.button(menu(), App.t('lm_god')).click();
  await T.wait('god mode is on', () => L.view.players.find(p => p.u === 'Olena').god, toast, 15);
  await pick('Olena', App.t('lmHeal'));
  await T.wait('healed', () => toast() === App.t('lmHealed', 'Olena'), toast);
  await pick('Olena', App.t('lmTp'));
  await T.until(() => T.$('lmTo')); T.$('lmTo').value = 'Max'; T.button(T.$('dlg'), App.t('lmTp')).click();
  await T.wait('teleported to another player', () => L.view.players.find(p => p.u === 'Olena').x === 11700, toast, 15);
  await T.until(() => !T.$('dlg').open);
  await pick('Olena', App.t('lmGive'));
  await T.until(() => T.$('lmItem'));
  const give = async (word, name) => {
    T.$('lmItem').value = word; T.$('lmItem').dispatchEvent(new Event('input'));
    T.button(T.$('dlg'), name).click();
  };
  await give('axe', 'Fire Axe'); T.$('lmCount').value = '3'; await T.shot('give');
  T.button(T.$('dlg'), App.t('lmGive')).click();
  await T.wait('an item is given', () => toast() === App.t('lmGiven', 'Olena', 'Fire Axe', 3), toast);
  await T.until(() => !T.$('dlg').open);
  await pick('Olena', App.t('lmGive')); await T.until(() => T.$('lmItem')); await give('app', 'Apple'); T.button(T.$('dlg'), App.t('lmGive')).click();
  await T.wait('a refusal is told in words and the window stays', () => toast() === App.t('lmErr_bad_item') && T.$('dlg').open, toast);
  T.$('dlg').close();
  await pick('Olena', App.t('lmShow'));
  await T.wait('and is shown on the map', () => App.S.view === 'livemap' && inner().querySelector('.leaflet-popup')?.textContent.includes('Olena'), () => inner().body.innerText);

  // ---------- asked from the tablet ----------
  const tablet = op => App.call('liveMapAction', { request: { action: 'give', target: 'Boss', item: 'Host.' + op, count: 1 } });
  const heard = [];
  window.addEventListener('host:liveMapRequest', e => heard.push(e.detail));
  await tablet('spawn');
  await T.wait('a spawn point asked in the game is made', () => heard.some(h => h.op === 'spawn' && h.state === 'ok' && h.by === 'Boss'), () => JSON.stringify(heard), 15);
  T.check('where the player stands', await has(10900, 10100));
  await tablet('restart');
  window.__fake.worldState = () => ({ server: 'main', mods: [], editor: { dir: null, modsDir: null, canStart: false, repo: '', embedded: false }, profileMods: '', conflicts: [], reset: null, world: false, worldDir: '', backups: [], liftMod: { id: 'BunkerLift', workshopId: '1', inMods: false } });
  if (App.S.init.editor) {
    await tablet('world');
    await T.wait('a place asked in the game opens in the world editor', () => App.S.view === 'world', () => JSON.stringify(heard), 15);
  }

  // ---------- the log ----------
  await T.view('server');
  const log = () => T.$('lmLog')?.textContent ?? '';
  T.$('consoleMain').querySelector('[data-fold="lmLog"]').click();
  await T.wait('the log tells who did what', () => log().includes('Olena · ' + App.t('lmAct_heal')) && log().includes('Base.Axe ×3') && log().includes(App.t('lmLogAsked', 'Boss', App.t('lmOp_spawn'))), log);
  T.check('a restart is not offered while no server of ours runs', log().includes(App.t('lmErr_host_cannot')) && !heard.some(h => h.op === 'restart'), log());
  await T.shot('log');

  // ---------- off and on ----------
  await T.view('livemap');
  T.button(T.$('liveStrip'), App.t('lmMenu')).click(); await T.sleep(200); await T.shot('live-menu');
  T.check('the shortcut is made', L.state.autostart === true);
  T.button(T.$('liveMenu'), App.t('lmAuto')).click();
  await T.wait('and taken away from the menu', () => L.state.autostart === false && toast() === App.t('lmAutoOff'), toast);
  // The names are read from the server's database only for this panel.
  T.check('no names are read while the map is open', L.state.owners.length === 0);
  T.button(T.$('liveMenu'), App.t('lmChange')).click();
  await T.wait('the owner can be changed, with the names of the server', () => T.$('lmOwner')?.value === 'Boss' && names && L.state.owners.join() === names, () => names + ' / ' + L.state.owners.join());
  T.button(T.$('liveMain'), App.t('lmBack')).click();
  await T.wait('and left as it was', () => !T.$('liveBox').hidden && T.$('liveMain').hidden && !L.again);
  T.button(T.$('liveMenu'), App.t('lmStop')).click();
  await T.wait('stopped', () => T.$('lmStart') && !L.state.running, () => page.textContent, 20);
  await T.shot('stopped');
  T.check('a stopped one of our version is only started', L.state.outdated === false && T.$('lmStart').textContent.trim() === App.t('lmStart'), T.$('lmStart').textContent);
  L.state.outdated = true; LiveMap.texts();
  T.check('an older one is said to be updated first', page.innerText.includes(App.t('lmOutdated', L.state.bundled)) && T.$('lmStart').textContent.trim() === App.t('lmUpdateStart'), page.innerText);
  T.$('lmStart').click();
  await T.wait('and started again', () => L.state.running && L.ready, () => page.textContent + toast(), 30);
  await App.call('liveMapStop', { server: 'main' });
});
