import { el, relativeTime } from '../dom.js';

/** @typedef {import('../types.js').PullRequest} PullRequest */

/** @type {Record<string, string>} */
const CHECKS = { success: 'Checks passed', failure: 'Checks failed', pending: 'Checks running' };

/** @type {Record<string, string>} */
const REVIEW = { approved: 'Approved', changes_requested: 'Changes requested', review_required: 'Review required' };

/**
 * Renders pull requests as links. Clicking a link navigates away from app.local, which the host
 * cancels and opens in the default browser instead.
 *
 *   <pr-list empty="No open pull requests"></pr-list>
 *   list.items = prs;
 */
export class PrList extends HTMLElement {
  /** @type {PullRequest[] | undefined} */
  #items;
  /** @type {Map<string, string>} url -> updatedAt from the previous render */
  #seen = new Map();
  /** @type {Set<string>} */
  #fresh = new Set();
  /** @type {number | undefined} */
  #timer;

  /** @param {PullRequest[]} value */
  set items(value) {
    const firstLoad = this.#items === undefined;
    // Keyed by URL: numbers repeat across repositories.
    this.#fresh = new Set(
      firstLoad ? [] : value.filter((pr) => this.#seen.get(pr.url) !== pr.updatedAt).map((pr) => pr.url));
    this.#seen = new Map(value.map((pr) => [pr.url, pr.updatedAt]));
    this.#items = value;
    this.render();
  }

  get items() {
    return this.#items ?? [];
  }

  connectedCallback() {
    this.render();
    // Keep "5m ago" labels honest between pushes.
    this.#timer = window.setInterval(() => this.render(), 30_000);
  }

  disconnectedCallback() {
    window.clearInterval(this.#timer);
  }

  render() {
    if (this.#items === undefined) {
      this.replaceChildren(el('p', 'pr-list__empty', 'Loading…'));
      return;
    }
    if (this.#items.length === 0) {
      this.replaceChildren(el('p', 'pr-list__empty', this.getAttribute('empty') ?? 'No open pull requests'));
      return;
    }

    const now = Date.now();
    const list = el('ul', 'pr-list');
    for (const pr of this.#items) {
      const link = el('a', 'pr');
      link.href = pr.url;
      link.title = [
        `${pr.repo}#${pr.number} ${pr.title}`,
        `${pr.author} · ${new Date(pr.updatedAt).toLocaleString()}`,
        pr.checks ? CHECKS[pr.checks] : '',
        pr.review ? REVIEW[pr.review] : '',
      ].filter(Boolean).join('\n');
      if (this.#fresh.has(pr.url)) link.classList.add('pr--fresh');

      const checks = el('span', `pr__checks pr__checks--${pr.checks ?? 'none'}`);
      checks.setAttribute('aria-label', pr.checks ? CHECKS[pr.checks] : 'No checks');

      const meta = el('span', 'pr__meta');
      meta.append(el('span', 'pr__author', pr.author));
      if (pr.isDraft) meta.append(el('span', 'pr__badge pr__badge--draft', 'Draft'));
      if (pr.review && !pr.isDraft) meta.append(el('span', `pr__badge pr__badge--${pr.review}`, REVIEW[pr.review]));

      link.append(
        checks,
        el('span', 'pr__repo', `${pr.repo}#${pr.number}`),
        el('span', 'pr__time', relativeTime(pr.updatedAt, now)),
        el('span', 'pr__title', pr.title),
        meta,
      );

      const item = el('li');
      item.append(link);
      list.append(item);
    }
    this.replaceChildren(list);
  }
}

customElements.define('pr-list', PrList);
