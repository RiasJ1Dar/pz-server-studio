// The first start: the window comes on its own, leads through the folders and the server, then the hints next to the tabs.
T.run(async () => {
  const t = App.t, dlg = () => T.$('welcome');
  await T.wait('the window opens on the first start', () => dlg()?.open);
  T.check('the game folder is shown', dlg().textContent.includes(T.$('profile').textContent), dlg().textContent);
  T.check('and the work folder', App.S.init.work && dlg().textContent.includes(App.S.init.work), App.S.init.work);
  T.check('and what was found', dlg().textContent.includes(t('wlFound', App.S.servers.length, App.S.saves.length)), dlg().textContent);
  await T.shot('folders');

  window.__fake.worldEditorWorkPick = () => ({ dir: 'D:\\MyMaps', known: false });
  window.__fake.worldEditorWorkSet = p => ({ work: p.dir });
  [...dlg().querySelectorAll('button')].filter(b => b.textContent.includes(t('wlOther')))[1].click();
  await T.wait('another work folder is taken', () => dlg().textContent.includes('D:\\MyMaps'), () => dlg().textContent);
  T.check('without a question', !T.asked.length, T.asked.join());

  // Writing the settings has taken Windows over 20 seconds while many windows were starting.
  T.button(dlg(), 'English').click();
  await T.wait('the language changes in place', () => dlg().textContent.includes('Work folder') && T.$('lang').value === 'en', () => dlg().textContent, 60);
  T.button(dlg(), 'Українська').click();
  await T.wait('and back', () => dlg().textContent.includes('Робоча тека'), () => dlg().textContent, 60);

  App.setLang('en'); App.setLang('uk'); App.setLang('en'); await App.setLang('uk');
  T.check('quick changes of the language end with the last one', T.$('viewTitle').textContent === 'Налаштування' && App.S.lang === 'uk' && T.$('main').textContent.includes('Типово'), T.$('viewTitle').textContent);

  T.$('wlNext').click(); await T.sleep(200);
  T.check('the servers to choose from', T.$('wlServer')?.options.length === App.S.servers.length, T.$('wlServer')?.options.length);
  await T.shot('kind');
  T.button(dlg(), t('targetSave')).click();
  await T.wait('single player', () => App.S.target === 'save' && !T.$('wlServer'), () => App.S.target);
  T.button(dlg(), t('targetServer')).click();
  await T.wait('and the server again', () => App.S.target === 'server' && T.$('wlServer') && App.S.server, () => App.S.target);
  // Someone who has no server yet makes one here.
  const servers = App.S.servers; App.S.servers = []; T.$('wlBack').click(); T.$('wlNext').click();
  T.check('no server yet: one can be made', T.$('wlName')?.value === 'servertest', dlg().textContent);
  await T.shot('no-server');
  T.$('wlName').value = 'firstone'; T.button(dlg(), t('srvCreate')).click();
  await T.wait('it is made and opened', () => App.S.server === 'firstone' && T.$('wlServer')?.value === 'firstone', () => App.S.server);
  T.check('next to the others', servers.every(s => App.S.servers.includes(s)), App.S.servers.join());

  T.$('wlNext').click(); await T.sleep(200); await T.shot('done');
  T.$('wlTour').click(); await T.sleep(300);
  T.check('the window is closed', !dlg().open);
  const seen = []; let bad = '';
  for (let i = 0; i < 20 && T.$('hintTip'); i++) {
    const m = document.querySelector('.hint-on'), r = T.$('hintTip').getBoundingClientRect(), b = m.getBoundingClientRect();
    seen.push(m.id);
    if (r.left < 0 || r.top < 0 || r.right > innerWidth || r.bottom > innerHeight) bad += m.id + ' is off the window; ';
    if (r.left < b.right && r.right > b.left && r.top < b.bottom && r.bottom > b.top) bad += m.id + ' is covered; ';
    if (i === 1) { T.$('hintBack').click(); T.check('a hint back', document.querySelector('.hint-on').id === seen[0]); T.$('hintNext').click(); }
    if (['tabServer', 'moreBtn'].includes(m.id)) await T.shot('hint-' + m.id);
    T.$('hintNext').click(); await T.sleep(60);
  }
  T.check('a hint for each tab, whole and beside it', seen.length === 9 && !bad, seen.join() + ' ' + bad);
  T.check('nothing is left marked', !document.querySelector('.hint-on') && !T.$('hintTip'));
  T.check('it will not come again', (await App.call('init')).firstRun === false);

  T.$('moreMenu').showPopover(); T.$('welcomeBtn').click(); await T.sleep(200);
  T.check('the menu opens it again', dlg().open);
  T.$('wlSkip').click(); T.check('and it can be skipped', !dlg().open);
  App.S.target = 'server'; Welcome.tour(); document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
  T.check('Esc ends the hints', !T.$('hintTip'));
});
