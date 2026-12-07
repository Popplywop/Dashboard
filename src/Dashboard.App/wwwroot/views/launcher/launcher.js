// The launcher page: search box + results. Typing queries /api/launcher/query; Enter launches the selected row
// (Ctrl+Enter opens its folder), Tab completes a command name in ">" mode, Esc hides. The window follows this
// page's height, so the page reports it whenever it changes.

import { api, on, send } from '../../shared/api.js';
import { el } from '../../shared/dom.js';

/** @typedef {{ index: number, name: string, subtitle: string, kind: string, icon: string | null }} Item */

const input = /** @type {HTMLInputElement} */ (document.getElementById('query'));
const list = /** @type {HTMLUListElement} */ (document.getElementById('results'));
const card = /** @type {HTMLElement} */ (document.getElementById('launcher'));

const GLYPH = { command: '\uE756', run: '\uE768', file: '\uE8A5', folder: '\uE8B7', app: '\uE737' };

/** @type {Item[]} */
let items = [];
let selected = 0;
let seq = 0;

async function query() {
  const mine = ++seq;
  try {
    /** @type {Item[]} */
    const result = await api(`launcher/query?q=${encodeURIComponent(input.value)}`);
    if (mine !== seq) return; // a newer query already answered
    items = result;
    selected = 0;
    renderList();
  } catch (err) {
    console.error(err);
  }
}

function renderList() {
  list.replaceChildren(...items.map((item, i) => {
    const row = el('li', 'result');
    row.setAttribute('role', 'option');
    if (i === selected) {
      row.classList.add('result--selected');
      row.setAttribute('aria-selected', 'true');
    }
    if (item.icon) {
      const img = el('img', 'result__icon');
      img.src = item.icon;
      img.alt = '';
      img.loading = 'lazy';
      img.addEventListener('error', () => img.replaceWith(glyph(item.kind)));
      row.append(img);
    } else {
      row.append(glyph(item.kind));
    }
    const text = el('div', 'result__text');
    text.append(el('div', 'result__name', item.name), el('div', 'result__subtitle', item.subtitle));
    row.append(text);
    row.addEventListener('mousemove', () => select(i));
    row.addEventListener('click', (e) => launch(i, e.ctrlKey));
    return row;
  }));
}

/** @param {string} kind */
function glyph(kind) {
  return el('span', 'result__glyph', GLYPH[/** @type {keyof typeof GLYPH} */ (kind)] ?? GLYPH.file);
}

/** @param {number} i */
function select(i) {
  if (i === selected || items.length === 0) return;
  selected = (i + items.length) % items.length;
  list.querySelectorAll('.result').forEach((row, index) => {
    row.classList.toggle('result--selected', index === selected);
    row.toggleAttribute('aria-selected', index === selected);
  });
  list.children[selected]?.scrollIntoView({ block: 'nearest' });
}

/**
 * @param {number} i
 * @param {boolean} openFolder
 */
async function launch(i, openFolder) {
  const item = items[i];
  if (!item) return;
  try {
    await api('launcher/launch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ index: item.index, text: input.value, openFolder }),
    });
  } catch (err) {
    console.error(err);
    query(); // results were stale; refresh them
  }
}

input.addEventListener('input', query);

input.addEventListener('keydown', (e) => {
  switch (e.key) {
    case 'Escape':
      e.preventDefault();
      send('hide');
      break;
    case 'ArrowDown':
      e.preventDefault();
      select(selected + 1);
      break;
    case 'ArrowUp':
      e.preventDefault();
      select(selected - 1);
      break;
    case 'Tab': {
      e.preventDefault();
      const item = items[selected];
      if (input.value.startsWith('>') && item?.kind === 'command' && !e.shiftKey) {
        input.value = `> ${item.name} `;
        query();
      } else {
        select(selected + (e.shiftKey ? -1 : 1));
      }
      break;
    }
    case 'Enter':
      e.preventDefault();
      launch(selected, e.ctrlKey);
      break;
  }
});

// Shown by the host: start fresh with the recent items.
on('launcher.show', () => {
  input.value = '';
  query();
});
on('launcher.focus', () => {
  input.focus();
  input.select();
});

// config.json was saved: re-read the generated variables.
on('theme.changed', () => {
  const link = /** @type {HTMLLinkElement} */ (document.getElementById('shell-theme'));
  link.href = `/api/theme.css?v=${Date.now()}`;
});

// The window follows the card's height.
new ResizeObserver(() => send('resize', { height: Math.ceil(card.getBoundingClientRect().height) })).observe(card);

query();
