// Built-in bar widgets. A widget is a factory (bar) => { el, update(state) }:
//   el      the element placed in its zone
//   update  called with the whole bar state whenever any part of it changes; keep it cheap and idempotent
// Custom widgets: put %USERPROFILE%\.dashboard\www\user\widgets\<id>.js exporting a default factory, then list <id>
// in bar.left / bar.center / bar.right in config.json. They get the same `bar` helper and state as these.

import { el } from '../../shared/dom.js';

/**
 * @typedef {{ number: number, name: string, active: boolean, windows: number, attention: boolean }} Workspace
 * @typedef {{ key: string, tooltip: string, process: string, revision: number }} TrayIcon
 * @typedef {{
 *   clock: string, date: string, dateLong: string, cpu: number | null,
 *   memory: { percent: number, usedGb: number, totalGb: number } | null,
 *   battery: { percent: number, charging: boolean, pluggedIn: boolean } | null,
 *   network: { connected: boolean, wireless: boolean, name: string, ip: string },
 *   volume: { percent: number, muted: boolean } | null
 * }} Stats
 * @typedef {{ left: string[], center: string[], right: string[], position: string, hideEmptyWorkspaces: boolean, shellRunning: boolean }} BarConfig
 * @typedef {{ config: BarConfig, stats: Stats | null, workspaces: Workspace[], title: { title: string, process: string } | null, tray: TrayIcon[] }} BarState
 * @typedef {{ command: (line: string) => void, send: (type: string, payload?: Record<string, unknown>) => void }} Bar
 * @typedef {{ el: HTMLElement, update?: (state: BarState) => void }} Widget
 * @typedef {(bar: Bar) => Widget} WidgetFactory
 */

// Segoe Fluent Icons / MDL2 code points.
const GLYPH = {
  search: '\uE721',
  cpu: '\uE950',
  memory: '\uE964',
  wifi: '\uE701',
  wired: '\uE839',
  offline: '\uEB5E',
  mute: '\uE74F',
  volume: ['\uE992', '\uE993', '\uE994', '\uE995'],
  views: '\uE80A', // Tiles
};

/** Sets text/attributes only when they change, so frequent updates do not churn the DOM. */
function setText(/** @type {HTMLElement} */ node, /** @type {string} */ text) {
  if (node.textContent !== text) node.textContent = text;
}
function setTitle(/** @type {HTMLElement} */ node, /** @type {string} */ text) {
  if (node.title !== text) node.title = text;
}

/** Icon + value chip used by cpu / memory / battery / volume. */
function statChip(/** @type {string} */ glyph, button = false) {
  const root = el('div', button ? 'chip chip--button' : 'chip');
  const icon = el('span', 'icon', glyph);
  const value = el('span', 'value');
  root.append(icon, value);
  return { root, icon, value };
}

/** @type {Record<string, WidgetFactory>} */
export const widgets = {
  launcher: (bar) => {
    const root = el('div', 'chip chip--button');
    root.append(el('span', 'icon', GLYPH.search));
    root.title = 'Launcher';
    root.addEventListener('click', () => bar.command('launcher'));
    return { el: root };
  },

  views: (bar) => {
    const root = el('div', 'chip chip--button');
    root.append(el('span', 'icon', GLYPH.views));
    root.title = 'Dashboard views';
    // The host opens a native menu (one check per view, show all, hide all) on the chip's edge facing the screen.
    root.addEventListener('click', () => {
      const r = root.getBoundingClientRect();
      const bottom = document.documentElement.dataset.position === 'bottom';
      bar.send('views-menu', { x: r.left, y: bottom ? r.top : r.bottom });
    });
    return { el: root };
  },

  workspaces: (bar) => {
    const root = el('div', 'workspaces');
    let last = '';
    root.addEventListener('wheel', (e) => {
      if (e.deltaY === 0) return;
      bar.command(e.deltaY < 0 ? 'workspace-prev' : 'workspace-next');
    }, { passive: true });
    return {
      el: root,
      update(state) {
        const shown = state.workspaces.filter((w) => w.active || w.attention || w.windows > 0 || !state.config.hideEmptyWorkspaces);
        const key = JSON.stringify(shown);
        if (key === last) return;
        last = key;
        root.replaceChildren(...shown.map((w) => {
          const pill = el('div', 'workspace', w.name);
          if (w.active) pill.classList.add('workspace--active');
          if (w.windows > 0) pill.classList.add('workspace--occupied');
          if (w.attention) pill.classList.add('workspace--attention');
          pill.title = `Workspace ${w.name} (${w.windows} window${w.windows === 1 ? '' : 's'})${w.attention ? ', needs attention' : ''}`;
          pill.addEventListener('click', () => bar.command(`workspace ${w.number}`));
          return pill;
        }));
      },
    };
  },

  'window-title': () => {
    const root = el('div', 'title');
    const text = el('span', 'title__text');
    root.append(text);
    return {
      el: root,
      update(state) {
        const title = state.title?.title ?? '';
        setText(text, title);
        setTitle(root, title);
      },
    };
  },

  clock: () => {
    const root = el('div', 'chip');
    return {
      el: root,
      update(state) {
        if (!state.stats) return;
        setText(root, state.stats.clock);
        setTitle(root, state.stats.dateLong);
      },
    };
  },

  date: () => {
    const root = el('div', 'chip');
    return {
      el: root,
      update(state) {
        if (!state.stats) return;
        setText(root, state.stats.date);
        setTitle(root, state.stats.dateLong);
      },
    };
  },

  cpu: () => {
    const c = statChip(GLYPH.cpu);
    c.root.title = 'CPU usage';
    return {
      el: c.root,
      update(state) {
        const cpu = state.stats?.cpu;
        if (cpu == null) return;
        setText(c.value, `${cpu}%`);
        c.root.classList.toggle('is-warning', cpu > 85);
      },
    };
  },

  memory: () => {
    const c = statChip(GLYPH.memory);
    return {
      el: c.root,
      update(state) {
        const m = state.stats?.memory;
        if (!m) return;
        setText(c.value, `${m.percent}%`);
        setTitle(c.root, `Memory: ${m.usedGb.toFixed(1)} / ${m.totalGb.toFixed(1)} GB used`);
        c.root.classList.toggle('is-warning', m.percent > 90);
      },
    };
  },

  battery: () => {
    const c = statChip('');
    c.root.hidden = true;
    return {
      el: c.root,
      update(state) {
        const b = state.stats?.battery;
        c.root.hidden = !b;
        if (!b) return;
        // Battery0-9 = E850-E859, Battery10 = E83F; BatteryCharging0-9 = E85A-E862, Charging10 = E83E.
        const level = Math.min(10, Math.floor(b.percent / 10));
        const powered = b.charging || b.pluggedIn;
        const code = powered ? (level >= 10 ? 0xE83E : 0xE85A + level) : (level >= 10 ? 0xE83F : 0xE850 + level);
        setText(c.icon, String.fromCodePoint(code));
        setText(c.value, `${b.percent}%`);
        setTitle(c.root, `Battery ${b.percent}%${b.charging ? ' (charging)' : b.pluggedIn ? ' (plugged in)' : ''}`);
        c.root.classList.toggle('is-warning', b.percent < 20 && !powered);
      },
    };
  },

  network: () => {
    const root = el('div', 'chip');
    const icon = el('span', 'icon', GLYPH.offline);
    root.append(icon);
    return {
      el: root,
      update(state) {
        const n = state.stats?.network;
        if (!n) return;
        setText(icon, !n.connected ? GLYPH.offline : n.wireless ? GLYPH.wifi : GLYPH.wired);
        root.classList.toggle('is-muted', !n.connected);
        setTitle(root, n.connected ? `${n.name}\n${n.ip}` : 'Network: disconnected');
      },
    };
  },

  volume: (bar) => {
    const c = statChip(GLYPH.volume[3], true);
    c.root.hidden = true;
    c.root.addEventListener('click', () => bar.command('volume mute'));
    c.root.addEventListener('wheel', (e) => {
      if (e.deltaY !== 0) bar.command(e.deltaY < 0 ? 'volume up' : 'volume down');
    }, { passive: true });
    return {
      el: c.root,
      update(state) {
        const v = state.stats?.volume;
        c.root.hidden = !v;
        if (!v) return;
        const glyph = v.muted ? GLYPH.mute : GLYPH.volume[v.percent === 0 ? 0 : v.percent < 34 ? 1 : v.percent < 67 ? 2 : 3];
        setText(c.icon, glyph);
        setText(c.value, v.muted ? 'Mute' : `${v.percent}%`);
        c.root.classList.toggle('is-muted', v.muted);
        setTitle(c.root, `Volume ${v.percent}%${v.muted ? ' (muted)' : ''}`);
      },
    };
  },

  tray: (bar) => {
    const root = el('div', 'tray');
    let last = '';
    return {
      el: root,
      update(state) {
        const key = JSON.stringify(state.tray);
        if (key === last) return;
        last = key;
        root.hidden = state.tray.length === 0;
        root.replaceChildren(...state.tray.map((icon) => trayIcon(bar, icon)));
      },
    };
  },
};

/** One notification-area icon. Clicks go to the owning app (with the icon's centre so menus open in the right place). */
function trayIcon(/** @type {Bar} */ bar, /** @type {TrayIcon} */ icon) {
  const chip = el('div', 'chip chip--button tray__icon');
  chip.dataset.tray = icon.key;
  if (icon.tooltip) chip.title = icon.tooltip;
  const img = el('img');
  img.alt = icon.process;
  img.src = `/api/tray/icon?key=${encodeURIComponent(icon.key)}&v=${icon.revision}`;
  chip.append(img);

  const send = (/** @type {string} */ button, /** @type {boolean} */ double) => {
    const r = chip.getBoundingClientRect();
    bar.send('tray-click', { key: icon.key, button, double, x: r.left + r.width / 2, y: r.top + r.height / 2 });
  };
  let suppressUp = false; // a double click's second "up" must not also count as a single click
  chip.addEventListener('pointerdown', (e) => {
    if (e.button === 0 && e.detail === 2) {
      suppressUp = true;
      send('left', true);
    }
  });
  chip.addEventListener('pointerup', (e) => {
    if (e.button === 0 && suppressUp) {
      suppressUp = false;
      return;
    }
    send(e.button === 2 ? 'right' : e.button === 1 ? 'middle' : 'left', false);
  });
  return chip;
}
