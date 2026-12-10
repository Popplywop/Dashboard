import { api, on } from '../../shared/api.js';
import { el } from '../../shared/dom.js';
import '../../shared/components/view-header.js';

/** @typedef {import('../../shared/types.js').AppItem} AppItem */

const grid = /** @type {HTMLUListElement} */ (document.getElementById('grid'));
const filter = /** @type {HTMLInputElement} */ (document.getElementById('filter'));
const status = /** @type {HTMLElement} */ (document.getElementById('status'));
const refresh = /** @type {HTMLButtonElement} */ (document.getElementById('refresh'));

/** @type {AppItem[]} */
let apps = [];

/** Apps whose name contains the filter text; the host already sorted them by use. */
function visible() {
  const q = filter.value.trim().toLowerCase();
  return q ? apps.filter((a) => a.name.toLowerCase().includes(q)) : apps;
}

function render() {
  const shown = visible();
  if (shown.length === 0) {
    grid.replaceChildren(el('li', 'apps__empty', apps.length === 0
      ? 'No apps yet. Add apps.items or apps.folders to config.json (open-config).'
      : 'No match'));
    return;
  }
  grid.replaceChildren(...shown.map((app, i) => {
    const button = el('button', 'app');
    button.type = 'button';
    button.title = [app.path, app.args, app.admin ? 'Runs as administrator' : ''].filter(Boolean).join('\n');
    // Enter in the filter box starts this one, so mark it while filtering.
    if (i === 0 && filter.value.trim()) button.classList.add('app--first');

    const icon = el('img', 'app__icon');
    icon.src = app.icon;
    icon.alt = '';
    icon.addEventListener('error', () => { icon.style.visibility = 'hidden'; }, { once: true });
    button.append(icon, el('span', 'app__name', app.name));
    if (app.admin) button.append(el('span', 'app__admin', ''));
    button.addEventListener('click', () => launch(app));

    const item = el('li');
    item.append(button);
    return item;
  }));
}

/** @param {unknown} err */
function fail(err) {
  status.classList.add('status--error');
  status.textContent = err instanceof Error ? err.message : String(err);
}

async function load() {
  refresh.disabled = true;
  try {
    apps = await api('apps');
    status.classList.remove('status--error');
    status.textContent = `${apps.length} app${apps.length === 1 ? '' : 's'}`;
    render();
  } catch (err) {
    fail(err);
  } finally {
    refresh.disabled = false;
  }
}

/** @param {AppItem} app */
async function launch(app) {
  try {
    /** @type {{ outcome: string }} */
    const res = await api('apps/launch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ id: app.id }),
    });
    filter.value = '';
    // Launch counts changed, so the order may have too. Reload first: it rewrites the status line.
    await load();
    status.classList.remove('status--error');
    status.textContent = res.outcome === 'cancelled' ? `${app.name}: cancelled` : `Started ${app.name}`;
  } catch (err) {
    fail(err);
  }
}

filter.addEventListener('input', render);
filter.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') {
    const first = visible()[0];
    if (first) launch(first);
  } else if (e.key === 'Escape' && filter.value) {
    filter.value = '';
    render();
  }
});
refresh.addEventListener('click', load);
on('apps.changed', load);

await load();
