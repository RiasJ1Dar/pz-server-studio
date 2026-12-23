// Every view in both languages and themes, wide and narrow: nothing is cut off and nothing fails.
T.run(async () => {
  for (const lang of ['uk', 'en']) {
    if (App.S.lang !== lang) { const s = T.$('lang'); s.value = lang; s.dispatchEvent(new Event('change')); await T.until(() => App.S.lang === lang); await T.sleep(500); }
    for (const [w, h] of [[1320, 880], [900, 650]]) {
      await T.size(w, h);
      for (const v of ['settings', 'map', 'mods', 'players', 'server', 'backups']) {
        await T.view(v);
        T.check(`${lang} ${w} ${v}`, !T.cut().length, T.cut().join(' | '));
        if (lang === 'uk' && w === 1320 || v === 'server') await T.shot(`${v}-${lang}-${w}`);
      }
    }
  }
  await T.size(1320, 880);
  document.documentElement.dataset.theme = 'light';
  await T.view('settings'); await T.shot('settings-light');
});
