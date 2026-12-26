// Put before every window test by run.ps1. __DIR__ is the test's own temporary folder.
const T = (() => {
  const out = { checks: [], errors: [] };
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const $ = id => document.getElementById(id);
  window.addEventListener('error', e => out.errors.push(String(e.message)));
  window.addEventListener('unhandledrejection', e => out.errors.push(String(e.reason?.message || e.reason)));
  window.__fake = {};
  // The one-time hints would lie over the pictures; the test of the tips asks for them itself.
  localStorage.setItem('tipPages', '["settings","map","world","mods","players","livemap","server"]');
  Tips.end();
  window.confirm = text => { T.asked.push(text); return true; };

  async function until(f, seconds = 10) {
    for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(100)) { try { if (await f()) return true; } catch { /* not yet */ } }
    return false;
  }
  function check(name, ok, seen) { out.checks.push({ name, ok: !!ok, seen: ok ? undefined : seen }); }
  // Waits for something to become true; a check that fails says what was seen instead.
  const wait = async (name, f, seen, seconds) => check(name, await until(f, seconds), seen ? String(seen()).slice(0, 300) : undefined);
  async function step(title) { document.title = title; await until(() => document.title === 'done:' + title); }

  return {
    asked: [], sleep, $, until, check, wait, dir: __DIR__,
    // A picture; a text that shows a missing value or a missing translation fails the test.
    shot: async name => {
      const odd = document.body.innerText.match(/(^|\n)(null|undefined|NaN|\[object Object\])(\n|$)|\{\d\}/);
      check(name + ': texts are whole', !odd, odd?.[0]);
      await sleep(250); await step('shot:' + name);
    },
    size: async (w, h) => { await step(`size:${w}x${h}`); await until(() => Math.abs(innerWidth - w) < 40, 3); await sleep(200); },
    // Real input, as from a mouse and a keyboard: a point or the middle of an element.
    move: async (n, y) => { const r = n.getBoundingClientRect?.(); await step('move:' + (r ? [r.left + r.width / 2, r.top + r.height / 2] : [n, y]).map(Math.round)); },
    click: async n => { const r = n.getBoundingClientRect(); await step('click:' + [r.left + r.width / 2, r.top + r.height / 2].map(Math.round)); },
    key: k => step('key:' + k),
    view: async v => { App.showView(v); await sleep(700); },
    button: (root, text) => [...root.querySelectorAll('button')].find(b => b.textContent.includes(text)),
    // Labels cut off or sticking out of the header.
    cut: () => [...document.querySelectorAll('.top, .top > *, .btn, .badge, .seg button, .rail-btn span')]
      .filter(x => x.offsetParent && x.clientWidth && x.scrollWidth > x.clientWidth + 1 && x.tagName !== 'SELECT').map(x => x.textContent.trim().slice(0, 40)),
    run: async f => {
      try {
        if (!await until(() => App.S.server && App.S.data, 30)) throw new Error('the app did not load the server');
        await f();
      } catch (e) { out.errors.push(String(e?.stack || e)); }
      window.__testResult = out;
    },
  };
})();
