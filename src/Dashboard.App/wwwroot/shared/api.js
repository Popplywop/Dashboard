// Fetch wrapper for the in-process API and the push channel from the host.

/** @type {any} */
const webview = /** @type {any} */ (window).chrome?.webview;

/**
 * Calls https://app.local/api/{path}. Throws on non-2xx; resolves undefined on 204.
 * @template T
 * @param {string} path  e.g. "prs" or "prs/refresh"
 * @param {RequestInit} [init]
 * @returns {Promise<T>}
 */
export async function api(path, init) {
  const res = await fetch(`/api/${path}`, init);
  if (!res.ok) {
    let detail = res.statusText;
    try {
      const body = await res.json();
      if (body && typeof body.error === 'string') detail = body.error;
    } catch { /* not JSON */ }
    throw new Error(`${init?.method ?? 'GET'} /api/${path} failed: ${res.status} ${detail}`);
  }
  if (res.status === 204) return /** @type {T} */ (undefined);
  return /** @type {Promise<T>} */ (res.json());
}

/** @type {Map<string, Set<(data: any) => void>>} */
const handlers = new Map();

webview?.addEventListener('message', (/** @type {MessageEvent} */ e) => {
  /** @type {import('./types.js').PushMessage} */
  const msg = e.data;
  if (!msg || typeof msg.topic !== 'string') return;
  for (const fn of handlers.get(msg.topic) ?? []) {
    try {
      fn(msg.data);
    } catch (err) {
      console.error(`handler for "${msg.topic}" threw`, err);
    }
  }
});

/**
 * Subscribes to a pushed topic. The host only sends topics a view has subscribed to.
 * @template T
 * @param {string} topic  e.g. "prs.updated"
 * @param {(data: T) => void} fn
 * @returns {() => void} unsubscribe
 */
export function on(topic, fn) {
  let set = handlers.get(topic);
  if (!set) {
    set = new Set();
    handlers.set(topic, set);
    send('subscribe', { topic });
  }
  set.add(fn);
  return () => {
    const current = handlers.get(topic);
    if (!current) return;
    current.delete(fn);
    if (current.size === 0) {
      handlers.delete(topic);
      send('unsubscribe', { topic });
    }
  };
}

/**
 * Posts a command to the host window (drag, close, subscribe, unsubscribe).
 * @param {string} type
 * @param {Record<string, unknown>} [payload]
 */
export function send(type, payload = {}) {
  webview?.postMessage({ ...payload, type });
}
