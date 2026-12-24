// A changed option is written to the file, and "Discard" and the option's own reset take a change back.
T.run(async () => {
  await T.view('settings');
  // A list shows the names of its values (water, animals), and only once where the value is itself a number (the day).
  const search = async q => { T.$('search').value = q; T.$('search').dispatchEvent(new Event('input')); await T.sleep(500); };
  const list = key => [...(document.getElementById('opt-sandbox:' + key)?.querySelector('select')?.options ?? [])].map(x => x.text);
  for (const key of ['WaterShut', 'AnimalMilkIncModifier', 'Helicopter']) {
    await search(key);
    T.check('named values: ' + key, list(key).length > 3 && list(key).every(x => /^\d+ — .*\p{L}/u.test(x)), list(key).join(' | '));
  }
  await search('StartDay');
  T.check('a number is shown once', list('StartDay')[8] === '9', list('StartDay')[8]);
  await search('Generator');
  await T.shot('generator');
  await search('Animal');
  await T.shot('animals');
  await search('');
  // Some choices only fill in the numbers the server reads: they come along, and a difference is said on the card.
  await search('Respawn');
  const pick = (key, v) => { const x = document.getElementById('opt-sandbox:' + key).querySelector('select'); x.value = v; x.dispatchEvent(new Event('change')); };
  const num = key => document.getElementById('opt-sandbox:ZombieConfig.' + key).querySelector('input');
  const note = () => document.querySelector('[id="opt-sandbox:ZombieRespawn"] [data-link]');
  T.check('no note while the numbers agree', note().hidden, note().textContent);
  pick('ZombieRespawn', '1');
  await T.wait('a choice brings its numbers', () => num('RespawnHours').value === '16.0' && num('RespawnUnseenHours').value === '6.0' && num('RespawnMultiplier').value === '0.5',
    () => num('RespawnHours').value);
  T.check('all four wait to be saved', App.dirtyCount() === 4, App.dirtyCount());
  num('RespawnHours').value = '99'; num('RespawnHours').dispatchEvent(new Event('input'));
  await T.wait('a different number is said', () => !note().hidden && note().textContent.includes('99'), () => note().textContent);
  await T.shot('respawn');
  note().querySelector('button').click();
  await T.wait('the choice puts it back', () => note().hidden && num('RespawnHours').value === '16.0');
  await T.sleep(300); T.$('discard').click();
  await T.wait('all discarded', () => App.dirtyCount() === 0);
  await search('Shut');
  await T.shot('water');
  await search('');
  const o = App.S.data.options.find(x => x.key === 'PauseEmpty');
  const box = () => T.$('opt-' + o.id);
  const click = () => box().querySelector('input[type=checkbox]').click();
  T.check('nothing to save at first', T.$('save').disabled);
  click();
  await T.wait('a change can be saved', () => !T.$('save').disabled && App.dirtyCount() === 1);
  box().querySelector('[data-reset]').click();
  await T.wait('reset takes it back', () => App.dirtyCount() === 0);
  click(); await T.sleep(200); T.$('discard').click();
  await T.wait('discard takes it back', () => App.dirtyCount() === 0);
  click(); await T.sleep(200); T.$('save').click();
  await T.wait('saved', () => App.dirtyCount() === 0 && T.$('save').disabled);
  const now = (await App.call('load', { server: App.S.server })).options.find(x => x.id === o.id);
  T.check('the file has the new value', now.value === 'false', JSON.stringify(now.value));
  T.check('a backup was made', (await App.call('backups', { server: App.S.server })).length === 1);
});
