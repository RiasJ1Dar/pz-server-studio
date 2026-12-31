// A running server without a server: its state in the header, the players, kicking one, outdated mods, stopping.
T.run(async () => {
  const main = T.$('consoleMain');
  const chip = () => T.$('srvChip').textContent;
  const sent = [];
  const server = { port: 27015, hasPassword: true, running: false, connected: false, host: null, players: [] };
  const news = { checked: true, running: false, where: 'server', autoUpdate: true, items: [
    { id: '1', title: 'Lift', updated: '2026-12-20T10:00:00Z', installed: '2026-12-01T10:00:00Z', status: 'restart' },
    { id: '2', title: null, updated: null, installed: null, status: 'gone' },
    { id: '3', title: 'Fine', updated: '2026-12-01T10:00:00Z', installed: '2026-12-01T10:00:00Z', status: 'current' }] };
  Object.assign(window.__fake, {
    rcon: () => structuredClone(server),
    rconAction: p => { sent.push(p); if (p.action === 'quit') server.connected = false; return { command: p.action, reply: 'ok' }; },
    modNews: () => structuredClone({ ...news, running: server.running }),
  });
  await T.view('server'); await ServerStatus.refresh(); await ModNews.check(true);
  T.check('stopped', chip().includes(App.t('srvSt_stopped')), chip());
  await T.wait('the start settings are read', () => LaunchView._state.state?.workshop);
  const launch = structuredClone(LaunchView._state.state);
  const set = async x => { window.__fake.launch = () => ({ ...structuredClone(launch), updateMods: true, ...x }); LaunchView.serverChanged(); await T.sleep(500); };
  await set({ installOk: false, install: '', steamCmd: null });
  await T.wait('says what is missing', () => main.textContent.includes(App.t('srvTodoInstall')) && !main.textContent.includes(App.t('srvReady')), () => main.textContent);
  await T.shot('not-ready');
  T.button(main, App.t('srvFix')).click(); await T.sleep(500);
  T.check('and opens the settings', T.$('launchMain').querySelector('.fold').open);
  await set({ installOk: true, install: 'C:\\Server', steamCmd: 'C:\\steamcmd\\steamcmd.exe', game: { version: '42.23.0' }, serverInfo: { version: '42.23.0' } });
  await T.wait('ready', () => main.textContent.includes(App.t('srvReady')), () => main.textContent);
  await T.shot('ready-open');
  T.$('launchMain').querySelector('.fold > summary').click(); await T.sleep(100); await T.shot('ready');
  document.documentElement.dataset.theme = 'light'; await T.sleep(200); await T.shot('ready-light'); document.documentElement.dataset.theme = 'dark';
  T.check('no mark while stopped', T.$('srvMods').hidden);

  Object.assign(server, { running: true, connected: true, host: 'hoster', players: ['hoster', 'friend'] });
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  await T.wait('running with two players', () => chip().includes(App.t('srvPlayers', 2)), chip);
  await T.wait('outdated mods are marked', () => !T.$('srvMods').hidden && T.$('srvMods').textContent.includes('1'), () => T.$('srvMods').outerHTML);
  // Saved while the server runs: how much waits for a restart, and the button to make the server read it now.
  const hint = T.$('saveHint');
  T.check('nothing waits, no line', hint.hidden);
  server.waiting = { count: 3, reload: true }; await ServerStatus.refresh();
  T.check('what waits is counted', !hint.hidden && hint.textContent.includes(App.t('editsWaiting', 3)), hint.outerHTML);
  await T.shot('edits-waiting');
  const now = T.$('reloadNow'); now.focus(); await ServerStatus.refresh();
  T.check('a poll leaves the button alone', document.activeElement === now && now.isConnected);
  server.waiting = { count: 1, reload: false }; now.click();
  await T.wait('the server was told to read', () => sent.some(p => p.action === 'reload') && !T.$('reloadNow') && hint.textContent.includes(App.t('editsWaiting', 1)), () => hint.outerHTML);
  server.connected = false; server.waiting = { count: 2, reload: true }; await ServerStatus.refresh();
  T.check('no button without an answering server', !hint.hidden && !T.$('reloadNow'));
  server.connected = true; delete server.waiting; server.kept = ['server:PublicName']; await ServerStatus.refresh(); delete server.kept;
  await T.wait('what the game threw out is named', () => T.$('toast').textContent.includes(App.S.byId.get('server:PublicName').name), () => T.$('toast').textContent);
  T.check('and the line is gone', hint.hidden);
  T.check('and explained', main.textContent.includes('Lift') && main.textContent.includes(App.t('modNewsRestartServer')), main.textContent);
  T.check('no field for a reason in the list', !main.querySelector('table.list input') && !T.$('kickReason'));
  T.check('warnings are a line each', [...main.querySelectorAll('.banner.fold')].length === 2 && !main.querySelector('.banner.fold[open]'));
  T.check('the log and the start settings are folded', !main.querySelector('.panel.fold[open]') && !T.$('launchMain').querySelector('.fold').open);
  T.check('Start and Stop are in the header alone', !T.button(T.$('serverMain'), App.t('srvStop')));
  main.querySelector('.banner.fold summary').click(); await T.sleep(100); await ConsoleView.polled(true);
  T.check('what was opened stays open', main.querySelector('.banner.fold').open);
  main.querySelector('.banner.fold summary').click(); await T.sleep(100);
  server.modsNotFound = ['CoolMod', 'Other Mod'];
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  T.check('mods the server did not find are marked before the outdated ones', T.$('srvMods').textContent === App.t('modLostMark') + '2' && T.$('srvMods').title.includes('Lift'), T.$('srvMods').outerHTML);
  T.check('and explained first', main.querySelector('.banner.fold').textContent.includes('CoolMod, Other Mod'), main.textContent);
  main.querySelector('.banner.fold summary').click(); await T.sleep(100); await T.shot('mods-not-found');
  T.check('with a way to the list of mods', T.button(main.querySelector('.banner.fold'), App.t('modLostOpen')));
  main.querySelector('.banner.fold summary').click(); await T.sleep(100);
  server.modsNotFound = [];
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  T.check('nothing is left of it when they are found', !main.textContent.includes('CoolMod') && T.$('srvMods').textContent.includes(App.t('modNewsMark')), main.textContent);

  T.check('no line about the load until it is known', !T.$('srvLoad'));
  Object.assign(server, { upMinutes: 187, memory: { used: 1415, max: 3221 } });
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  const num = x => x.toLocaleString(App.S.lang === 'en' ? 'en-GB' : 'uk-UA');
  T.check('how long it runs and its memory', T.$('srvLoad')?.textContent === App.t('srvUp', App.t('durHM', 3, 7)) + ' · ' + App.t('srvMemory', num(1.3), num(3)), T.$('srvLoad')?.textContent);
  T.check('with a hint about the memory', T.$('srvLoad').querySelector('[data-tip=tipSrvMemory]'));
  Object.assign(server, { upMinutes: 1570, memory: null });
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  T.check('days, and no memory when the server does not tell', T.$('srvLoad').textContent === App.t('srvUp', App.t('durDH', 1, 2)), T.$('srvLoad').textContent);
  Object.assign(server, { upMinutes: 187, memory: { used: 1415, max: 3221 } });
  await ServerStatus.refresh(); await ConsoleView.polled(true);

  Object.assign(server, { connected: false, hasPassword: false, memory: null, players: [] });
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  T.check('without RCON only how long it runs', T.$('srvLoad')?.textContent === App.t('srvUp', App.t('durHM', 3, 7)), T.$('srvLoad')?.textContent);
  await T.shot('running-no-rcon');
  Object.assign(server, { connected: true, hasPassword: true, players: ['hoster', 'friend'] });
  await ServerStatus.refresh(); await ConsoleView.polled(true);

  const kicks = [...main.querySelectorAll('button')].filter(b => b.textContent === App.t('rcKick'));
  T.check('the host cannot be kicked', kicks.length === 1, kicks.length);
  T.check('nothing is cut', !T.cut().length, T.cut().join(' | '));
  await T.shot('running');
  await T.size(900, 650); T.check('nothing is cut when narrow', !T.cut().length, T.cut().join(' | ')); await T.shot('running-narrow'); await T.size(1320, 880);

  [...main.querySelectorAll('button')].find(b => b.textContent === App.t('rcKick')).click();
  T.check('the reason is asked for', T.$('dlg').open && T.$('dlgBody').textContent.includes('friend'));
  await T.shot('kick');
  T.$('kickReason').value = 'cheating';
  T.button(T.$('dlgBody'), App.t('rcKick')).click();
  await T.wait('kicked with the reason', () => sent.some(p => p.action === 'kick' && p.user === 'friend' && p.text === 'cheating'), () => JSON.stringify(sent));

  T.$('srvRun').click();
  await T.wait('stopping is shown', () => ServerStatus.phase() === 'stopping' && chip().includes(App.t('srvSt_stopping')), chip);
  T.check('after a question', T.asked.includes(App.t('rcQuitConfirm')), T.asked.join());
  server.running = false; await ServerStatus.refresh();
  await T.wait('stopped again', () => chip().includes(App.t('srvSt_stopped')) && T.$('srvMods').hidden, chip);
});
