// Every view in both languages and themes, wide and narrow: nothing is cut off and nothing fails.
T.run(async () => {
  for (const lang of ['uk', 'en']) {
    if (App.S.lang !== lang) { const s = T.$('lang'); s.value = lang; s.dispatchEvent(new Event('change')); await T.until(() => App.S.lang === lang); await T.sleep(500); }
    for (const [w, h] of [[1320, 880], [900, 650]]) {
      await T.size(w, h);
      for (const v of ['settings', 'map', 'mods', 'players', 'server']) {
        await T.view(v);
        T.check(`${lang} ${w} ${v}`, !T.cut().length, T.cut().join(' | '));
        if (lang === 'uk' && w === 1320 || v === 'server') await T.shot(`${v}-${lang}-${w}`);
      }
    }
  }
  await T.size(1320, 880);
  // The dialogs, with a few backups to choose from.
  window.__fake.backups = () => Array.from({ length: 14 }, (_, i) => ({ id: 'b' + i, time: `2026-12-${String(23 - i).padStart(2, '0')} 11:20:35`, reason: 'save', files: ['main.ini', 'main_SandboxVars.lua', 'main_spawnregions.lua'] }));
  for (const id of ['backupsBtn', 'mcpBtn']) {
    T.$(id).click();
    T.check(id + ' opens its dialog', await T.until(() => T.$('dlg').open));
    await T.shot(id);
    if (id === 'backupsBtn') {
      T.check('the copies of the settings', T.$('dlgBody').querySelectorAll('table.list tr').length === 15);
      T.$('dlgBody').querySelectorAll('.tabbar button')[1].click(); await T.sleep(100);
      T.check('the copies of the world', T.$('dlgBody').querySelector('.world-backups-section'));
      await T.shot('backups-world');
    }
    T.$('dlg').close();
  }
  document.documentElement.dataset.theme = 'light';
  await T.view('settings'); await T.shot('settings-light');
});
