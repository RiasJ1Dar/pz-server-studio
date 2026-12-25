// The "Servers..." dialog: create, copy, rename, delete; a server saved to a file and opened again.
T.run(async () => {
  const body = T.$('dlgBody');
  const file = T.dir + '\\main.pzserver';
  const input = i => body.querySelectorAll('input[type=text]')[i];
  const press = text => T.button(body, text).click();

  await ServersView.saveFile('main', file);
  T.check('the password is named as left out', body.textContent.includes(App.optionName('server', 'Password')), body.textContent);
  T.check('a password in the welcome text is noticed', body.querySelector('.banner')?.textContent.includes(App.optionName('server', 'ServerWelcomeMessage')), body.textContent);
  if (!T.$('dlg').open) T.$('dlg').showModal();
  await T.shot('file-saved');
  await ServersView.openFile(file);
  T.check('a free name is offered', input(0).value === 'main2', input(0).value);
  T.check('missing mods are listed', body.querySelectorAll('table tr').length === 3, body.textContent);
  T.check('a Workshop mod has its page', body.querySelector('a')?.href.endsWith('?id=99999999999'));
  await T.shot('file-opened');
  press(App.t('srvCreate'));
  await T.wait('the server from the file is chosen', () => App.S.server === 'main2' && App.S.data, () => App.S.server + ' ' + T.$('toast').textContent);
  const value = k => App.S.data.options.find(o => o.id === 'server:' + k)?.value;
  T.check('its settings came along', value('MaxPlayers') === '12', value('MaxPlayers'));
  T.check('its password did not', !value('Password'), value('Password'));
  const spawns = await App.call('spawns', { server: 'main2' });
  T.check('its own points came along', JSON.stringify(spawns).includes('10600'), JSON.stringify(spawns).slice(0, 300));

  const bad = await App.call('bundleOpen', { path: T.dir + '\\profile\\Server\\main.ini' }).then(() => null, e => e.message);
  T.check('another file is refused in words', bad === App.S.texts.err['bundle.bad'], bad);

  const open = async () => { T.$('dlg').close(); ServersView.open(); await T.sleep(200); };
  const part = async n => { body.querySelectorAll('.tabbar button')[n].click(); await T.sleep(100); };
  await open(); await T.shot('servers');
  await part(1); await T.shot('servers-own'); await part(0);
  input(0).value = 'fresh'; press(App.t('srvCreate'));
  await T.wait('created', () => App.S.server === 'fresh');
  await open(); await part(1); input(0).value = 'copy'; press(App.t('srvCopyBtn'));
  await T.wait('copied', () => App.S.server === 'copy');
  await open(); input(1).value = 'named'; press(App.t('srvRenameBtn'));
  // Windows may hold a folder whose files were just written for up to 60 seconds before it renames it (measured without the app, too).
  await T.wait('renamed', () => App.S.server === 'named', () => App.S.server + ' ' + T.$('toast').textContent, 100);
  await open(); press(App.t('srvDeleteBtn', 'named'));
  await T.wait('deleted', () => App.S.server !== 'named' && !App.S.servers.includes('named'), null, 60);
  T.check('the others are left', ['fresh', 'main', 'main2'].every(s => App.S.servers.includes(s)), App.S.servers.join());
});
