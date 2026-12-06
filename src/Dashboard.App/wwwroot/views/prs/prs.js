import { api, on } from '../../shared/api.js';
import '../../shared/components/view-header.js';
import '../../shared/components/pr-list.js';

/** @typedef {import('../../shared/types.js').PullRequest} PullRequest */
/** @typedef {import('../../shared/components/pr-list.js').PrList} PrList */

const list = /** @type {PrList} */ (document.querySelector('pr-list'));
const status = /** @type {HTMLElement} */ (document.getElementById('status'));
const refresh = /** @type {HTMLButtonElement} */ (document.getElementById('refresh'));

/** @param {PullRequest[]} prs */
function show(prs) {
  list.items = prs;
  status.classList.remove('status--error');
  status.textContent = `${prs.length} open · updated ${new Date().toLocaleTimeString()}`;
}

/** @param {unknown} err */
function fail(err) {
  status.classList.add('status--error');
  status.textContent = err instanceof Error ? err.message : String(err);
}

on('prs.updated', show);

refresh.addEventListener('click', async () => {
  refresh.disabled = true;
  try {
    // The host also pushes prs.updated after a refresh; showing the response directly is just faster.
    show(await api('prs/refresh', { method: 'POST' }));
  } catch (err) {
    fail(err);
  } finally {
    refresh.disabled = false;
  }
});

try {
  show(await api('prs'));
} catch (err) {
  fail(err);
}
