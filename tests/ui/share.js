// Mods for friends, the notice about another game version, starting after a crash and the error report.
T.run(async () => {
  const mods = T.$('modsMain'), srv = T.$('consoleMain');
  await T.view('mods');
  await T.wait('the mods page names a mod that is not in the Workshop', () => mods.querySelector('.friends')?.textContent.includes('Home-made test mod'), () => mods.textContent.slice(0, 300));
  T.check('and not the one that is', !mods.querySelector('.friends').textContent.includes('UiTestLift'));
  await T.shot('mods');

  window.__fake.rcon = () => ({ server: App.S.server, running: false, connected: false, hasPassword: true, port: 27015, host: null });
  await T.view('server');
  await T.wait('the server page reminds of the archive', () => T.$('friendsTodo')?.textContent.includes(App.t('friendsPack')), () => srv.textContent.slice(0, 300));
  await T.shot('server');

  const zip = T.dir + '\\friends.zip';
  const r = await App.call('friendPack', { server: App.S.server, path: zip });
  T.check('the archive is written', r.path === zip && r.size > 200 && r.state === 'ready', JSON.stringify(r));
  await Friends.check();
  await T.wait('no reminder once it is made', () => !T.$('friendsTodo'));
  await T.view('mods');
  await T.wait('the mods page says when it was made', () => mods.querySelector('.friends')?.textContent.includes(App.t('friendsReady', '').slice(0, 10)), () => mods.querySelector('.friends')?.textContent);
  window.__fake.friendMods = () => ({ ...r, state: 'old' });
  await Friends.check();
  await T.wait('and when the mods changed after it', () => mods.querySelector('.friends .badge.warn'));
  await T.shot('mods-old');
  await T.view('server');
  await T.wait('then the server page reminds again', () => T.$('friendsTodo'));
  delete window.__fake.friendMods;
  T.button(T.$('friendsTodo'), App.t('friendsOff')).click();
  // Writing the settings has taken Windows over 20 seconds while many windows were starting.
  await T.wait('the reminder can be switched off', () => !T.$('friendsTodo'), null, 60);
  T.check('and stays off', (await App.call('friendMods', { server: App.S.server })).state === 'off');

  // Starting after a crash.
  const la = T.$('launchMain');
  la.querySelector('.fold > summary').click(); await T.sleep(200);
  const box = () => [...la.querySelectorAll('.launch-check')].find(x => x.textContent.includes(App.t('launchCrashOn')))?.querySelector('input');
  T.check('starting after a crash is off at first', box() && !box().checked);
  box().click();
  await T.wait('it can be switched on', () => box()?.checked);
  T.check('and is remembered', (await App.call('launch', { server: App.S.server })).crash.on === true);
  const real = await App.call('launch', { server: App.S.server });
  window.__fake.launch = () => ({ ...structuredClone(real), crash: { on: true, max: 3, last: { at: new Date().toISOString(), code: 1, what: 'gaveup' } } });
  LaunchView.serverChanged();
  await T.wait('a server left stopped after crashes says so', () => T.$('crashNote')?.textContent.includes('3'), () => srv.textContent.slice(0, 300));
  await T.shot('crash');
  window.__fake.launch = () => ({ ...structuredClone(real), crash: { on: false, max: 3, last: { at: new Date().toISOString(), code: 1, what: 'gaveup' } } });
  LaunchView.refresh();
  await T.wait('but not when it is switched off', () => !T.$('crashNote'));
  delete window.__fake.launch;
  LaunchView.serverChanged();
  await T.wait('and no more after a normal start', () => !T.$('crashNote') && box()?.checked);
  box().click();
  await T.wait('it can be switched off', () => box() && !box().checked);

  // Another version of the game.
  const bar = T.$('gameBar');
  const init = { ...App.S.init };
  Object.assign(App.S.init, { gameVersion: '42.99.0', gameDiffers: 1 }); renderGame();
  T.check('a newer game is told about', !bar.hidden && bar.textContent.includes('42.99.0') && bar.textContent.includes(init.schemaVersion), bar.textContent);
  await T.shot('newer-game');
  App.S.update = { newer: true }; renderGame();
  T.check('but not beside the offer of a newer program', bar.hidden);
  App.S.update = null; renderGame();
  T.button(bar, App.t('gameHide')).click();
  T.check('it can be hidden for this version', bar.hidden);
  Object.assign(App.S.init, { gameVersion: '42.10.0', gameDiffers: -1 }); renderGame();
  T.check('an older game too', !bar.hidden && bar.textContent.includes(App.t('gameOlder', '42.10.0', init.schemaVersion)));
  Object.assign(App.S.init, { gameVersion: init.gameVersion, gameDiffers: 0 }); renderGame();
  T.check('nothing when they are the same', bar.hidden);

  // The error report.
  await App.call('pageError', { text: 'test failure token=verysecret at 8.8.4.4' });
  let copied = '';
  T.$('reportBtn').click();
  await T.wait('the report opens', () => T.$('dlg').open && T.$('reportText'));
  const text = T.$('reportText').textContent;
  T.check('it has the version and the log', text.includes('PZ Server Studio: ' + init.version) && text.includes('test failure'), text);
  T.check('and no secrets', !text.includes('verysecret') && !text.includes('8.8.4.4'), text);
  await T.shot('report');
  window.__fake.copy = p => { copied = p.text; };
  T.$('reportCopy').click();
  await T.wait('it is copied as shown', () => copied === text);
  T.$('dlg').close();
});
