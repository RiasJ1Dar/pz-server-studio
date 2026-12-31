// Tooltips: hover, keyboard, click, disabled buttons, dialogs, and the one hint of a page.
T.run(async () => {
  const { $, check, wait, until, sleep } = T;
  const tip = () => $('tip'), text = () => tip()?.querySelector('.tip-text').innerText ?? '';
  const inside = b => { const r = b.getBoundingClientRect(); return r.left >= 0 && r.top >= 0 && r.right <= innerWidth && r.bottom <= innerHeight; };
  const apart = (a, b) => { const p = a.getBoundingClientRect(), q = b.getBoundingClientRect(); return p.right <= q.left || q.right <= p.left || p.bottom <= q.top || q.bottom <= p.top; };
  const away = async () => { await T.move(innerWidth - 4, innerHeight - 4); await until(() => !tip(), 2); await sleep(350); };
  await T.size(1280, 800);

  // Hover
  await away();
  await T.move($('tabMods'));
  check('nothing flashes at once', !tip());
  await wait('a tab has a tip on hover', () => tip(), () => 'no tip');
  check('the heading is the name of the tab', tip()?.querySelector('b')?.textContent === App.t('viewMods'), text());
  check('the text explains it', text().includes(App.t('wlHintModsText')), text());
  check('it stands to the right of the menu', tip()?.dataset.side === 'right' && inside(tip()) && apart(tip(), $('tabMods')));
  check('screen readers get it', $('tabMods').getAttribute('aria-describedby') === 'tip' && tip()?.getAttribute('role') === 'tooltip');
  await T.shot('tip-tab');
  await away();
  check('it goes away with the pointer', !tip() && !$('tabMods').hasAttribute('aria-describedby'));

  // The system's own tip never shows next to ours
  const mode = document.querySelector('#modeSeg [data-mode=simple]'), was = mode.title;
  await T.move(mode);
  await wait('a title becomes a tip', () => text().includes(was), text);
  check('the system tip is off meanwhile', was && !mode.hasAttribute('title'));
  await away();
  check('the title is back afterwards', mode.title === was, mode.title);

  // Every control with a tip: whole text, in the window, not over the control
  const bad = [];
  let n = 0;
  for (const v of ['settings', 'map', 'mods', 'players', 'server']) {
    await T.view(v);
    for (const b of document.querySelectorAll('button[data-tip], select[data-tip], input[data-tip], label[data-tip]')) {
      if (!b.checkVisibility() || b.closest('[popover]')) continue;
      const r = b.getBoundingClientRect();
      if (r.top < 0 || r.bottom > innerHeight || !r.width) continue;
      n++;
      await T.move(b);
      // A page that has just loaded may have been drawn anew meanwhile.
      if (!b.isConnected) continue;
      if (!await until(() => tip() && b.getAttribute('aria-describedby') === 'tip', 2)) bad.push(v + ' no tip: ' + b.dataset.tip);
      else if (!inside(tip()) || !apart(tip(), b)) bad.push(v + ' badly placed: ' + b.dataset.tip);
      else if (/^tip[A-Z]|\{\d\}/m.test(text())) bad.push(v + ' no text: ' + b.dataset.tip);
    }
    await away();
  }
  check('all visible controls show a whole tip next to them (' + n + ')', n > 25 && !bad.length, n + ' · ' + bad.join('; '));

  await T.view('players'); await sleep(800);
  await T.move($('srvRun')); await until(() => tip());
  const t1 = tip().getBoundingClientRect(), c = $('connectBtn').getBoundingClientRect();
  check('a tip may lie over the next control', t1.bottom > c.top && t1.left < c.right, [t1.bottom, c.top].join());
  await T.move($('connectBtn'));
  await wait('which still works through it', () => text().includes(App.t('tipConnect')), text);
  await away();

  // A button that is off tells why or what for as well
  await T.view('settings');
  const off = document.createElement('button');
  off.className = 'btn'; off.disabled = true; off.textContent = 'Off'; off.title = 'Because'; off.style.cssText = 'position:fixed;left:600px;top:400px;z-index:9';
  document.body.append(off);
  await T.move(off);
  await wait('a disabled button shows its tip', () => text().includes('Because'), text);
  await away(); off.remove();

  // Keyboard
  $('search').focus();
  await T.key('Tab');
  await wait('the keyboard focus shows a tip', () => tip() && document.activeElement.closest('[data-tip], label')?.dataset.tip === 'tipChanged', () => document.activeElement.outerHTML.slice(0, 120));
  await T.key('Escape');
  check('Esc closes it', !tip());
  await T.click($('search'));
  await sleep(700);
  check('a click into a field shows none', !tip(), text());
  await away();

  // A click: a control does its work, a badge explains itself and waits to be closed
  await T.click($('tabMods'));
  await sleep(700);
  check('a clicked tab opens without a tip', App.S.view === 'mods' && !tip(), text());
  await away();
  const badge = document.createElement('span');
  badge.className = 'badge'; badge.textContent = 'Badge'; badge.title = 'What the badge means'; badge.style.cssText = 'position:fixed;left:600px;top:300px;z-index:9';
  document.body.append(badge);
  await T.click(badge);
  check('a click on a badge opens its tip', text().includes('What the badge means') && tip().querySelector('.tip-x'), text());
  await T.move(innerWidth - 4, innerHeight - 4); await sleep(500);
  check('that one stays', !!tip());
  await T.shot('tip-badge');
  await T.click(tip().querySelector('.tip-x'));
  check('the cross closes it', !tip());
  check('and the title is back', badge.title === 'What the badge means');
  badge.remove();

  // A button in a row that has a tip of its own
  const line = document.createElement('div');
  line.title = 'The row'; line.style.cssText = 'position:fixed;left:500px;top:350px;padding:30px;z-index:9;background:#444';
  line.innerHTML = '<button class="btn" title="The button"><svg width="16" height="16"></svg><span>Go</span></button>';
  document.body.append(line);
  const go = line.firstChild;
  await T.move(go); await until(() => text().includes('The button'));
  for (const x of [go.querySelector('svg'), go.querySelector('span'), go]) { await T.move(x); await sleep(250); }
  check('a button keeps its tip inside a row with another', text().includes('The button'), text());
  check('and the system shows none for the row', !line.hasAttribute('title') && !go.hasAttribute('title'));
  const l = line.getBoundingClientRect();
  await T.move(l.left + 8, l.top + 8);
  await wait('next to the button the row has its own', () => text() === 'The row', text);
  await away(); line.remove();
  check('both titles are back', line.title === 'The row' && go.title === 'The button');

  // Inside a window over the page
  await T.view('settings'); await away();
  $('presetsBtn').click();
  await until(() => $('dlg').open && document.querySelector('#dlgBody .btn[data-tip]'));
  await T.move(document.querySelector('#dlgBody .btn[data-tip]'));
  await wait('a tip in a window lies over the window', () => $('dlg').contains(tip()) && inside(tip()), text);
  check('and closes nothing', $('dlg').open);
  await T.shot('tip-dialog');
  $('dlg').close(); await away();

  // A control drawn anew takes its tip along
  await T.move($('themeBtn'));
  await until(() => tip());
  $('themeBtn').hidden = true;
  await wait('a tip goes away with its control', () => !tip());
  $('themeBtn').hidden = false; await away();

  await T.view('players'); await sleep(800);
  await T.move($('connectBtn'));
  await until(() => tip());
  const old = $('connectBtn'), copy = old.cloneNode(true);
  copy.removeAttribute('aria-describedby');
  old.replaceWith(copy);
  await sleep(500);
  check('and comes back with the same control drawn anew', text().includes(App.t('tipConnect')) && copy.getAttribute('aria-describedby') === 'tip', text());
  await away();
  // A copy: the real one gets its own text back at each look at the server.
  const chip = $('srvChip').cloneNode(true); chip.removeAttribute('id'); $('srvChip').after(chip); chip.title = 'One';
  await T.move(chip); await until(() => text().includes('One'));
  chip.title = 'Two';
  await wait('a text that changes meanwhile is taken over', () => text().includes('Two') && !chip.hasAttribute('title'), text);
  await away();
  check('and stays with the control', chip.title === 'Two', chip.title);
  chip.remove();

  // The hint of a page
  const hint = () => $('pageTip');
  Tips.again();
  await T.view('mods');
  await wait('the first visit shows a hint', () => hint()?.textContent.includes(App.t('tipPageMods')), () => 'none');
  const row = document.querySelector('.hint-on');
  check('it points at its control', row?.matches('.modrow') && inside(hint()) && apart(hint(), row), row?.className);
  await T.shot('hint-mods');
  await T.click(hint().querySelector('.tip-x'));
  check('the cross closes the hint', !hint() && !document.querySelector('.hint-on'));
  await T.view('players'); await until(hint, 4);
  await T.shot('hint-players');
  await T.key('Escape');
  check('Esc closes the hint', !hint());
  for (const v of ['settings', 'map', 'server']) { await T.view(v); check(v + ' has a hint', await until(hint, 4) && inside(hint())); await T.shot('hint-' + v); }
  await T.view('mods'); await sleep(900);
  check('a hint shows once', !hint());

  document.querySelector('#modsSide .modlist').scrollTop = 900;
  Tips.again(); Tips.visit('mods'); await until(hint, 4);
  check('in a scrolled list it takes a line in sight', hint() && inside(hint()) && apart(hint(), document.querySelector('.hint-on')) && document.querySelector('.hint-on').getBoundingClientRect().top > 0);
  await T.click(document.querySelector('.hint-on input'));
  check('and closes when that is used', !hint());

  // English, light, narrow
  localStorage.setItem('theme', 'light');
  $('lang').value = 'en'; $('lang').dispatchEvent(new Event('change', { bubbles: true }));
  await until(() => App.S.lang === 'en');
  await T.size(900, 640); await T.view('server'); await away();
  await T.move($('srvRun'));
  await wait('English works too', () => /server/i.test(text()) && inside(tip()), text);
  await T.shot('tip-en-light');
});
