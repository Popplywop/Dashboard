import { api, on } from '../../shared/api.js';
import { el } from '../../shared/dom.js';
import '../../shared/components/view-header.js';

/** @typedef {import('../../shared/types.js').RulesDocument} RulesDocument */
/** @typedef {import('../../shared/types.js').WindowRule} WindowRule */
/** @typedef {import('../../shared/types.js').ManagedWindow} ManagedWindow */

const SNAPS = ['left', 'right', 'top', 'bottom', 'top-left', 'top-right', 'bottom-left', 'bottom-right'];

const list = /** @type {HTMLElement} */ (document.getElementById('rules-list'));
const errors = /** @type {HTMLElement} */ (document.getElementById('errors'));
const status = /** @type {HTMLElement} */ (document.getElementById('status'));
const windowsBody = /** @type {HTMLElement} */ (document.getElementById('windows-body'));

/**
 * Editing model: every field is a string or boolean exactly as typed; empty strings become null on save.
 * @typedef {{ name: string, process: string, cls: string, title: string, workspace: string, monitor: string,
 *   snap: string, sticky: boolean, ignore: boolean, maximize: boolean }} RuleRow
 */
/** @type {RuleRow[]} */
let rows = [];
/** True once the user changed something that is not saved yet; a push from the host must not discard it. */
let dirty = false;

/** @param {WindowRule} r @returns {RuleRow} */
function toRow(r) {
  return {
    name: r.name ?? '',
    process: r.match?.process ?? '',
    cls: r.match?.class ?? '',
    title: r.match?.title ?? '',
    workspace: r.workspace == null ? '' : String(r.workspace),
    monitor: r.monitor == null ? '' : String(r.monitor),
    snap: r.snap ?? '',
    sticky: !!r.sticky,
    ignore: !!r.ignore,
    maximize: !!r.maximize,
  };
}

/** @param {string} s */
const orNull = (s) => (s.trim() === '' ? null : s.trim());

/** @param {RuleRow} r @returns {WindowRule} */
function fromRow(r) {
  const monitor = orNull(r.monitor);
  const workspace = orNull(r.workspace);
  return {
    name: orNull(r.name),
    match: { process: orNull(r.process), class: orNull(r.cls), title: orNull(r.title) },
    workspace: workspace == null ? null : Number(workspace),
    // Numbers stay numbers; anything else (e.g. "primary", or a typo) goes to the server, which validates it.
    monitor: monitor == null ? null : /^\d+$/.test(monitor) ? Number(monitor) : monitor,
    sticky: r.sticky,
    ignore: r.ignore,
    snap: orNull(r.snap),
    maximize: r.maximize,
  };
}

/** @param {string} text @param {boolean} [isError] */
function say(text, isError = false) {
  status.classList.toggle('status--error', isError);
  status.textContent = text;
}

/** @param {string[]} lines */
function showErrors(lines) {
  errors.replaceChildren(...lines.map((l) => el('li', undefined, l)));
  errors.hidden = lines.length === 0;
}

/**
 * @param {string} label
 * @param {RuleRow} row
 * @param {'name' | 'process' | 'cls' | 'title' | 'workspace' | 'monitor'} key
 * @param {string} [placeholder]
 */
function textField(label, row, key, placeholder = '') {
  const wrap = el('label', 'field', label);
  const input = el('input', 'input');
  input.type = 'text';
  input.value = row[key];
  input.placeholder = placeholder;
  input.addEventListener('input', () => { row[key] = input.value; });
  wrap.append(input);
  return wrap;
}

/** @param {string} label @param {RuleRow} row @param {'sticky' | 'ignore' | 'maximize'} key */
function checkField(label, row, key) {
  const wrap = el('label', 'field field--check');
  const input = el('input');
  input.type = 'checkbox';
  input.checked = row[key];
  input.addEventListener('change', () => { row[key] = input.checked; });
  wrap.append(input, document.createTextNode(label));
  return wrap;
}

/** @param {string} glyph @param {string} title @param {() => void} onClick */
function iconButton(glyph, title, onClick) {
  const b = el('button', 'icon-button', glyph);
  b.type = 'button';
  b.title = title;
  b.setAttribute('aria-label', title);
  b.addEventListener('click', onClick);
  return b;
}

function render() {
  list.replaceChildren(...rows.map((row, i) => {
    const card = el('div', 'rule');

    const name = el('input', 'input');
    name.type = 'text';
    name.placeholder = `Rule ${i + 1} name`;
    name.value = row.name;
    name.addEventListener('input', () => { row.name = name.value; });
    const head = el('div', 'rule__head');
    head.append(
      name,
      iconButton('', 'Move up', () => move(i, -1)),
      iconButton('', 'Move down', () => move(i, 1)),
      iconButton('', 'Delete rule', () => { rows.splice(i, 1); render(); }),
    );

    const snap = el('select', 'input');
    for (const v of ['', ...SNAPS]) {
      const o = el('option', undefined, v === '' ? '(no snap)' : v);
      o.value = v;
      snap.append(o);
    }
    snap.value = row.snap;
    snap.addEventListener('change', () => { row.snap = snap.value; });
    const snapField = el('label', 'field', 'Snap');
    snapField.append(snap);

    const fields = el('div', 'rule__fields');
    fields.append(
      textField('Process', row, 'process', 'slack'),
      textField('Class', row, 'cls'),
      textField('Title (regex)', row, 'title'),
      textField('Workspace', row, 'workspace', '1-20'),
      textField('Monitor', row, 'monitor', '1, 2, ... or primary'),
      snapField,
      checkField('Sticky', row, 'sticky'),
      checkField('Ignore', row, 'ignore'),
      checkField('Maximize', row, 'maximize'),
    );
    card.append(head, fields);
    return card;
  }));
}

/** @param {number} i @param {number} delta */
function move(i, delta) {
  const j = i + delta;
  if (j < 0 || j >= rows.length) return;
  [rows[i], rows[j]] = [rows[j], rows[i]];
  render();
}

/** @param {RulesDocument} doc */
function load(doc) {
  rows = (doc.rules ?? []).map(toRow);
  dirty = false;
  render();
  showErrors([]);
}

async function loadRules() {
  try {
    load(await api('rules'));
    say(`${rows.length} rule${rows.length === 1 ? '' : 's'} loaded`);
  } catch (err) {
    say(err instanceof Error ? err.message : String(err), true);
  }
}

async function save() {
  // fetch directly: api() only surfaces a single error string, and a 400 here carries the list of problems.
  const res = await fetch('/api/rules', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ rules: rows.map(fromRow) }),
  });
  const body = await res.json().catch(() => null);
  if (res.ok) {
    load(body);
    say(`Saved ${rows.length} rule${rows.length === 1 ? '' : 's'}`);
    return;
  }
  showErrors(Array.isArray(body) ? body : [body?.error ?? res.statusText]);
  say('Not saved', true);
}

async function loadWindows() {
  try {
    /** @type {ManagedWindow[]} */
    const windows = await api('windows');
    windowsBody.replaceChildren(...windows.map((w) => {
      const tr = el('tr');
      for (const text of [w.process, w.class, w.title, w.workspace ?? '', w.monitor ?? '', w.sticky ? 'yes' : '']) {
        const td = el('td', undefined, String(text));
        td.title = String(text);
        tr.append(td);
      }
      const remember = el('button', 'button', 'Remember');
      remember.type = 'button';
      remember.addEventListener('click', async () => {
        try {
          await api('commands', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ command: `remember-window ${w.hwnd}` }),
          });
          await loadRules();
        } catch (err) {
          say(err instanceof Error ? err.message : String(err), true);
        }
      });
      const td = el('td');
      td.append(remember);
      tr.append(td);
      return tr;
    }));
  } catch (err) {
    say(err instanceof Error ? err.message : String(err), true);
  }
}

document.getElementById('reload')?.addEventListener('click', loadRules);
document.getElementById('refresh-windows')?.addEventListener('click', loadWindows);
document.getElementById('add')?.addEventListener('click', () => {
  rows.push(toRow({ match: {} }));
  dirty = true;
  render();
});
// Every edit (typing, checkboxes, snap, reorder and delete buttons) happens inside the list.
list.addEventListener('input', () => { dirty = true; });
list.addEventListener('change', () => { dirty = true; });
list.addEventListener('click', (e) => { if (e.target instanceof Element && e.target.closest('button')) dirty = true; });
// rules.json changed (remember-window, a hand edit, our own save): reload unless that would throw away edits.
on('rules.changed', () => {
  if (dirty) say('rules.json changed outside this page. Refresh loads it and discards your unsaved edits.', true);
  else loadRules();
  loadWindows();
});
document.getElementById('save')?.addEventListener('click', () => save().catch((err) => say(String(err), true)));

await loadRules();
await loadWindows();
