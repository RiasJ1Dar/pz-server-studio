// The parts a page is divided into: everything that was on one page is still there, a click away.
T.run(async () => {
  const role = (id, name, readOnly) => ({ id, name, description: '', color: [0.5, 0.7, 0.9], readOnly, technical: name === 'user', players: 1, capabilities: ['LoginOnServer'] });
  const roles = [role(1, 'banned', true), role(2, 'user', true), role(3, 'admin', true), role(4, 'Helper', false)];
  const state = { exists: true, path: 'C:\\profile\\db\\main.db', running: [], roles, capabilities: ['LoginOnServer'], groups: [{ id: 'login', capabilities: ['LoginOnServer'] }],
    players: ['anna', 'bohdan'].map((username, i) => ({ username, displayName: username, role: 2 + i, steamId: null, lastConnection: null })),
    defaults: [{ key: 'defaultForNewUser', role: 2 }, { key: 'defaultForBanned', role: 1 }], bannedIds: [{ steamId: '76561190000000000', reason: '' }], bannedIps: [] };
  window.__fake.players = () => structuredClone(state);
  const has = (root, ...keys) => keys.filter(k => !root.textContent.includes(App.t(k)) && !root.querySelector(`[placeholder="${App.t(k)}"], [aria-label="${App.t(k)}"]`));
  const tab = async (root, n) => { [...root.querySelectorAll('.tabbar button')][n].click(); await T.sleep(150); };

  await T.view('players');
  const pl = T.$('playersMain');
  const players = [['plUser', 'plRole', 'plSetPassword', 'plBan', 'plRemove', 'plAdd', 'plPassword', 'connectOpen'],
    ['plNewRole', 'plEdit', 'plCopy', 'plDeleteRole', 'plDefaults', 'plDef_defaultForNewUser'], ['plSteamId', 'plIp', 'plReason', 'plBanAdd', 'plUnban']];
  for (const [n, keys] of players.entries()) {
    await tab(pl, n);
    T.check('players, part ' + n, !has(pl, ...keys).length, has(pl, ...keys).join());
    await T.shot('players-' + n);
  }
  pl.querySelector('.tabbar .on').dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true })); await T.sleep(150);
  T.check('the arrows change the part and keep the focus', [...pl.querySelectorAll('.tabbar button')].indexOf(document.activeElement) === 1);
  await tab(pl, 0);
  window.__fake.players = () => { throw new Error('locked'); };
  PlayersView.serverChanged();
  await T.wait('a database that cannot be read is told on the page', () => pl.textContent.includes(App.t('plReadFailed', 'locked')) && T.button(pl, App.t('plRecheck')), () => pl.textContent);
  window.__fake.players = () => structuredClone(state);
  T.button(pl, App.t('plRecheck')).click();
  await T.wait('and is asked again', () => pl.textContent.includes('bohdan'), () => pl.textContent);

  await T.view('server');
  const la = T.$('launchMain');
  la.querySelector('.fold > summary').click(); await T.sleep(200);
  const launch = [['launchUpdateMods', 'launchUpdateServer', 'launchSteam', 'launchMemory', 'launchRestartOn', 'launchWriteScript'],
    ['launchInstall', 'launchPick', 'launchSteamCmdPath'], ['launchUpdateNow', 'modNewsCheck'], ['hostTitle']];
  for (const [n, keys] of launch.entries()) {
    await tab(la, n);
    T.check('start settings, part ' + n, !has(la, ...keys).length, has(la, ...keys).join());
    await T.shot('launch-' + n);
  }

  await T.view('mods');
  const mm = T.$('modsMain');
  mm.querySelector('.fold > summary').click(); await T.sleep(100);
  T.check('what the program fills in', mm.textContent.includes('99999999999') && mm.textContent.includes('Muldraugh, KY'));
  await T.shot('mods');

  await T.view('settings');
  const main = T.$('main');
  const lock = main.querySelector('.fold');
  T.check('locked options are folded, not gone', lock && !lock.open && lock.querySelectorAll('.opt.locked').length > 0 && !main.querySelector(':scope > .opt.locked'));
  const search = T.$('search'); search.value = 'DefaultPort'; search.dispatchEvent(new Event('input')); await T.sleep(400);
  T.check('a locked option is found by its key', main.querySelector('.fold')?.open && main.textContent.includes('DefaultPort'), main.textContent.slice(0, 200));
  await T.shot('search');

  await T.view('map');
  T.check('the map has its help', !has(T.$('mapSide'), 'mapHelp', 'mapHint', 'profession').length);
});
