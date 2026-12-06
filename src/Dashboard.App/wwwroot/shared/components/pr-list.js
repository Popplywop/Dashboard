import { el, relativeTime } from '../dom.js';

/** @typedef {import('../types.js').PullRequest} PullRequest */

/**
 * Renders pull requests as links. Clicking a link navigates away from app.local, which the host
 * cancels and opens in the default browser instead.
 *
 *   const list = document.querySelector('pr-list');
 *   list.items = prs;
 */
export class PrList extends HTMLElement {
  /** @type {PullRequest[] | undefined} */
  #items;
  /** @type {Map<number, string>} number -> updatedAt from the previous render */
  #seen = new Map();
  /** @type {Set<number>} */
  #fresh = new Set();
  /** @type {number | undefined} */
  #timer;

  /** @param {PullRequest[]} value */
  set items(value) {
    const firstLoad = this.#items === undefined;
    this.#fresh = new Set(
      firstLoad ? [] : value.filter((pr) => this.#seen.get(pr.number) !== pr.updatedAt).map((pr) => pr.number));
    this.#seen = new Map(value.map((pr) => [pr.number, pr.updatedAt]));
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
      this.replaceChildren(el('p', 'pr-list__empty', 'No open pull requests'));
      return;
    }

    const now = Date.now();
    const list = el('ul', 'pr-list');
    for (const pr of this.#items) {
      const link = el('a', 'pr');
      link.href = pr.url;
      link.title = `#${pr.number} ${pr.title}\n${pr.author} · ${new Date(pr.updatedAt).toLocaleString()}`;
      if (this.#fresh.has(pr.number)) link.classList.add('pr--fresh');

      link.append(
        el('span', 'pr__number', `#${pr.number}`),
        el('span', 'pr__title', pr.title),
        el('span', 'pr__time', relativeTime(pr.updatedAt, now)),
        el('span', 'pr__author', pr.author),
      );

      const item = el('li');
      item.append(link);
      list.append(item);
    }
    this.replaceChildren(list);
  }
}

customElements.define('pr-list', PrList);
