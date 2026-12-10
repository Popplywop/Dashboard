import { api, on } from '../../shared/api.js';
import '../../shared/components/view-header.js';
import '../../shared/components/pr-list.js';

/** @typedef {import('../../shared/types.js').PullRequestFeed} PullRequestFeed */
/** @typedef {import('../../shared/components/pr-list.js').PrList} PrList */

const review = /** @type {PrList} */ (document.getElementById('review'));
const mine = /** @type {PrList} */ (document.getElementById('mine'));
const reviewCount = /** @type {HTMLElement} */ (document.getElementById('review-count'));
const mineCount = /** @type {HTMLElement} */ (document.getElementById('mine-count'));
const status = /** @type {HTMLElement} */ (document.getElementById('status'));
const refresh = /** @type {HTMLButtonElement} */ (document.getElementById('refresh'));

/** @param {PullRequestFeed} feed */
function show(feed) {
  review.items = feed.reviewRequested;
  mine.items = feed.mine;
  reviewCount.textContent = String(feed.reviewRequested.length);
  mineCount.textContent = String(feed.mine.length);
  const updated = `updated ${new Date().toLocaleTimeString()}`;
  // Partial results (one org needs SSO, say) still show; the status says what is missing.
  status.classList.toggle('status--error', feed.errors.length > 0);
  status.textContent = feed.errors.length > 0 ? `${updated} · ${feed.errors.join('; ')}` : updated;
  status.title = status.textContent;
}

/** @param {unknown} err */
function fail(err) {
  status.classList.add('status--error');
  status.textContent = err instanceof Error ? err.message : String(err);
  status.title = status.textContent;
}

on('prs.updated', show);
// Background refreshes fail quietly otherwise; the last good lists stay on screen.
on('prs.failed', fail);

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
