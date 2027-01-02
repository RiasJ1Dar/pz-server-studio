// The "World" page: what the server's world lacks of its mods, and what the page offers for it.
T.run(async () => {
  const mod = (id, more) => ({ id, name: id, inEditor: true, project: true, built: true, stale: false, maps: [], lift: false, basements: 0, installed: true, linked: false, upToDate: true, inMods: true, newWorld: [], spawns: [], spawnMissing: 0, spawnHere: false, ...more });
  const reset = { mods: ['Town'], added: ['Town: cellar'], present: 0, refused: [], chunks: 12, chunkList: [], edits: 0, wholeMap: true };
  const state = {
    server: App.S.server, mods: [mod('City', { newWorld: ['alone', 'zones'] }), mod('Town', { newWorld: ['zones'] }), mod('Plain'), mod('Off', { inMods: false, newWorld: ['alone'] })],
    editor: { dir: null, modsDir: null, canStart: false, repo: '', embedded: true, work: 'C:\\work', mapillary: 'none' }, profileMods: '', conflicts: [], reset, world: true, worldDir: 'C:\\world', backups: [],
    liftMod: { id: 'BunkerLift', workshopId: '1', inMods: false },
  };
  window.__fake.worldState = () => structuredClone(state);
  const said = [];
  window.__fake.worldNewWorld = () => { said.push('new'); return { dir: 'C:\\old' }; };
  window.__fake.worldResetApply = () => { said.push('reset'); return { ok: true, added: reset.added, chunks: 12, backup: 'C:\\copy', refused: [] }; };
  await T.view('world');
  const page = document.getElementById('view-world');
  const lacks = () => [...page.querySelectorAll('[data-lacks]')];
  await T.wait('mods whose map or zones the old world lacks are marked', () => lacks().length === 2, () => page.textContent);
  T.check('a world of its own says a new world is needed', lacks()[0].textContent.includes(App.t('worldLacksAll')) && lacks()[0].title.includes(App.t('worldLacks_alone')) && lacks()[0].title.includes(App.t('worldLacks_zones')), lacks()[0].outerHTML);
  T.check('missing zones alone are only a note', lacks()[1].textContent === App.t('worldLacksZones') && !lacks()[1].classList.contains('warn-text'), lacks()[1].outerHTML);
  await T.shot('world');
  Tips.again(); Tips.visit('world');
  await T.wait('the hint of the page points at the menu of the world', () => document.getElementById('pageTip') && document.querySelector('.hint-on')?.getAttribute('popovertarget') === 'worldMenu', () => page.textContent.slice(0, 200));
  await T.shot('hint-world');
  Tips.end();
  page.querySelector('[data-act="new-world"]').click();
  await T.wait('a new world is made after a question', () => said.join() === 'new' && T.asked.length === 1);
  await T.until(() => T.button(page, App.t('worldResetBtn')) && !T.button(page, App.t('worldResetBtn')).disabled);
  T.button(page, App.t('worldResetBtn')).click();
  await T.wait('the question about rebuilding names the whole new map', () => said.join() === 'new,reset' && T.asked[1].includes(App.t('worldResetWholeMap')), () => T.asked[1]);

  // An old map just turned into a B42 mod: no project, not on the server yet
  Object.assign(state, { reset: null, mods: [mod('Plain'), mod('Old_B42', { project: false, installed: false, upToDate: false, inMods: false, maps: ['Old'] }), mod('Draft', { installed: false, upToDate: false, inMods: false })] });
  dispatchEvent(new CustomEvent('host:editorConverted'));
  const chips = () => [...page.querySelectorAll('.ws-mod')].map(c => c.title).join();
  await T.wait('a converted map is offered at once, a project not', () => chips() === 'Plain,Old_B42' && T.button(page, App.t('worldInstall')), chips);
  T.check('there is no project to open', page.querySelectorAll('.ws-mod')[1].querySelectorAll('button').length === 1, page.querySelectorAll('.ws-mod')[1].outerHTML);
  await T.shot('converted');
  window.__fake.worldInstall = () => ({ ok: false, error: 'errors in the mods', notes: ['needs Tiles'] });
  T.button(page, App.t('worldInstall')).click();
  await T.wait('a refusal names the mod that is missing', () => T.$('toast').textContent === 'needs Tiles', () => T.$('toast').textContent);
  window.__fake.worldInstall = p => { said.push('install ' + p.modId); state.mods[1] = mod('Old_B42', { project: false }); return { ok: true, backup: null }; };
  T.button(page, App.t('worldInstall')).click();
  await T.wait('and is put on the server', () => said.at(-1) === 'install Old_B42' && !T.button(page, App.t('worldInstall')), () => said.join());

  // A map whose new build requires more mods than the server's list has
  Object.assign(state, { mods: [mod('Lone', { needs: [{ name: 'Tiles', installed: true }, { name: 'Gone', installed: false }] }), mod('Easy', { needs: [{ name: 'Tiles', installed: true }] }), mod('Plain', { needs: [] })] });
  await T.view('settings'); await T.view('world');
  const needs = () => [...page.querySelectorAll('[data-needs]')];
  await T.wait('mods that lack a required one are marked, without the tick', () => needs().length === 2 && [...page.querySelectorAll('.ws-mod')].map(c => c.textContent.includes('✓')).join() === 'false,false,true', () => page.textContent);
  T.check('one that is not installed is named first', needs()[0].title === App.t('worldNeedsMissing', 'Lone', 'Gone, Tiles') && needs()[1].title === App.t('worldNeedsOff', 'Easy', 'Tiles'), needs().map(n => n.title).join(' | '));
  const on = () => [...page.querySelectorAll('.ws-mod')].filter(c => T.button(c, App.t('worldNeedsOn'))).map(c => c.title).join();
  T.check('only what is on this PC can be turned on', on() === 'Easy', on());
  await T.shot('needs');
  window.__fake.worldEnable = p => { said.push('enable ' + p.modId); state.mods[1] = mod('Easy'); return { ok: true, backup: null }; };
  T.button(page, App.t('worldNeedsOn')).click();
  await T.wait('and it is turned on', () => said.at(-1) === 'enable Easy' && needs().length === 1, () => said.join());

  // A mod that is on, with its map taken out of Map=
  Object.assign(state, { mods: [mod('Lost', { maps: ['Lost'], mapOff: ['Lost'] }), mod('Plain', { maps: ['Plain'], mapOff: [] })] });
  await T.view('settings'); await T.view('world');
  const mapOff = () => [...page.querySelectorAll('[data-map-off]')];
  await T.wait('a map missing from Map= is marked, without the tick', () => mapOff().length === 1 && mapOff()[0].title === App.t('worldMapOff', 'Lost', 'Lost') && [...page.querySelectorAll('.ws-mod')].map(c => c.textContent.includes('✓')).join() === 'false,true', () => page.textContent);
  await T.shot('map-off');
  window.__fake.worldEnable = p => { said.push('enable ' + p.modId); state.mods[0] = mod('Lost', { maps: ['Lost'] }); return { ok: true, backup: null }; };
  T.button(page, App.t('worldMapOn')).click();
  await T.wait('and is put back', () => said.at(-1) === 'enable Lost' && !mapOff().length, () => said.join());

  Object.assign(state, { reset: null, mods: [mod('Plain')] });
  await T.view('settings'); await T.view('world');
  await T.wait('nothing is offered when the world has it all', () => !lacks().length && !page.querySelector('[data-act="new-world"]') && !T.button(page, App.t('worldResetBtn')), () => page.textContent);
});
