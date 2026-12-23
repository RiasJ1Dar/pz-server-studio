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
  T.check('no mark while stopped', T.$('srvMods').hidden);

  Object.assign(server, { running: true, connected: true, host: 'hoster', players: ['hoster', 'friend'] });
  await ServerStatus.refresh(); await ConsoleView.polled(true);
  await T.wait('running with two players', () => chip().includes(App.t('srvPlayers', 2)), chip);
  await T.wait('outdated mods are marked', () => !T.$('srvMods').hidden && T.$('srvMods').textContent.includes('1'), () => T.$('srvMods').outerHTML);
  T.check('and explained', main.textContent.includes('Lift') && main.textContent.includes(App.t('modNewsRestartServer')), main.textContent);
  T.check('no field for a reason in the list', !main.querySelector('table.list').closest('.panel').querySelector('input'));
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
