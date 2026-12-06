import { send } from '../api.js';
import { el } from '../dom.js';

/**
 * Drag strip + title + actions + close. Any child elements (e.g. buttons) become actions.
 *
 *   <view-header heading="Pull requests">
 *     <button type="button">…</button>
 *   </view-header>
 */
export class ViewHeader extends HTMLElement {
  connectedCallback() {
    if (this.dataset.ready) return;
    this.dataset.ready = 'true';

    const actions = el('div', 'view-header__actions');
    actions.append(...Array.from(this.children));

    const close = el('button', 'icon-button view-header__close', '');
    close.type = 'button';
    close.title = 'Hide view';
    close.setAttribute('aria-label', 'Hide view');
    close.addEventListener('click', () => send('close'));
    actions.append(close);

    const title = el('h1', 'view-header__title', this.getAttribute('heading') ?? document.title);
    this.replaceChildren(title, actions);

    // Pressing anywhere on the strip except a control starts a native window drag.
    this.addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      if (e.target instanceof Element && e.target.closest('button, a, input, select, textarea')) return;
      e.preventDefault();
      send('drag');
    });
  }
}

customElements.define('view-header', ViewHeader);
