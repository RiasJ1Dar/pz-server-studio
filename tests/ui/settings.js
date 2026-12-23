// A changed option is written to the file, and "Discard" and the option's own reset take a change back.
T.run(async () => {
  await T.view('settings');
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
