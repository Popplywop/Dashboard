// The status bar page. One instance runs per monitor. It loads the bar state once, then follows pushes:
//   bar.stats (every second when something changed), bar.workspaces, bar.title, bar.tray, theme.changed.
// Layout comes from config.json (bar.left / bar.center / bar.right); widgets come from ./widgets.js or,
// for ids it does not know, from /user/widgets/<id>.js in the user folder.

import { api, on, send } from '../../shared/api.js';
import { widgets } from './widgets.js';

/** @typedef {import('./widgets.js').BarState} BarState */
/** @typedef {import('./widgets.js').Widget} Widget */
/** @typedef {import('./widgets.js').WidgetFactory} WidgetFactory */

/** @type {import('./widgets.js').Bar} */
const bar = {
  command(line) {
    api('commands', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ command: line }),
    }).catch((err) => console.error(err));
  },
  send,
};

/** @type {BarState | undefined} */
let state;
/** @type {Widget[]} */
const mounted = [];
let frame = 0;

/** Batches updates into one render per animation frame. */
function render() {
  if (frame) return;
  frame = requestAnimationFrame(() => {
    frame = 0;
    for (const w of mounted) {
      try {
        if (state) w.update?.(state);
      } catch (err) {
        console.error('widget update failed', err);
      }
    }
  });
}

/** @param {string} id */
async function createWidget(id) {
  /** @type {WidgetFactory | undefined} */
  let factory = Object.hasOwn(widgets, id) ? widgets[id] : undefined;
  if (!factory && /^[a-z0-9-]+$/.test(id)) {
    try {
      factory = (await import(`/user/widgets/${id}.js`)).default;
    } catch (err) {
      console.warn(`unknown widget "${id}" (no built-in and no /user/widgets/${id}.js)`, err);
    }
  }
  return factory ? factory(bar) : undefined;
}

async function build() {
  /** @type {BarState} */
  const loaded = await api('bar/state');
  document.documentElement.dataset.position = loaded.config.position;
  const zones = /** @type {const} */ (['left', 'center', 'right']);
  for (const zone of zones) {
    const host = /** @type {HTMLElement} */ (document.querySelector(`[data-zone="${zone}"]`));
    for (const id of loaded.config[zone] ?? []) {
      const widget = await createWidget(id);
      if (!widget) continue;
      widget.el.dataset.widget = id;
      host.append(widget.el);
      mounted.push(widget);
    }
  }
  state = loaded;
  render();
}

/**
 * Applies a pushed update. Pushes that arrive before the initial state has loaded are dropped; the state includes them.
 * @param {(s: BarState) => void} apply
 */
function patch(apply) {
  if (!state) return;
  apply(state);
  render();
}

on('bar.stats', (/** @type {BarState['stats']} */ stats) => patch((s) => { s.stats = stats; }));
on('bar.workspaces', (/** @type {BarState['workspaces']} */ list) => patch((s) => { s.workspaces = list; }));
on('bar.title', (/** @type {BarState['title']} */ title) => patch((s) => { s.title = title; }));
on('bar.tray', (/** @type {BarState['tray']} */ tray) => patch((s) => { s.tray = tray; }));

// config.json was saved: re-read the generated variables. (Layout changes rebuild the bar window itself.)
on('theme.changed', () => {
  const link = /** @type {HTMLLinkElement} */ (document.getElementById('shell-theme'));
  link.href = `/api/theme.css?v=${Date.now()}`;
});

// Right click anywhere except a tray icon opens the native bar menu (it can extend past the bar).
document.addEventListener('contextmenu', (e) => {
  e.preventDefault();
  if (e.target instanceof Element && e.target.closest('[data-tray]')) return;
  send('menu');
});

build().catch((err) => console.error('bar failed to load', err));
