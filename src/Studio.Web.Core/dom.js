// src/Studio.Web.Core/dom.js
// Strict-CSP DOM helpers: never emit inline event handlers (on*) or inline scripts.

const INLINE_EVENT_ATTR_RE = /^on/i;

export function escapeHtml(value) {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

export function clearElement(node) {
  if (!node) return;
  while (node.firstChild) {
    node.removeChild(node.firstChild);
  }
}

/**
 * Create a DOM element safely under strict CSP.
 * Rejects any `on*` attribute names; use `listeners` map or `addEventListener`.
 *
 * @param {string} tag
 * @param {Record<string, any>} [options]
 * @param {Array<Node | string | null | undefined>} [children]
 * @returns {HTMLElement}
 */
export function createElement(tag, options = {}, children = []) {
  const node = document.createElement(tag);
  if (options && typeof options === 'object') {
    for (const [key, val] of Object.entries(options)) {
      if (val === undefined || val === null) continue;
      if (key === 'className') {
        node.className = String(val);
      } else if (key === 'textContent') {
        node.textContent = String(val);
      } else if (key === 'dataset' && typeof val === 'object') {
        for (const [dk, dv] of Object.entries(val)) {
          if (dv !== undefined && dv !== null) {
            node.dataset[dk] = String(dv);
          }
        }
      } else if (key === 'attrs' && typeof val === 'object') {
        for (const [ak, av] of Object.entries(val)) {
          if (av === undefined || av === null) continue;
          if (INLINE_EVENT_ATTR_RE.test(ak)) {
            throw new Error(`Strict CSP violation: inline event attribute "${ak}" is forbidden.`);
          }
          if (ak === 'style') {
            throw new Error('Strict CSP violation: inline "style" attribute is forbidden.');
          }
          node.setAttribute(ak, String(av));
        }
      } else if (key === 'listeners' && typeof val === 'object') {
        for (const [evt, handler] of Object.entries(val)) {
          if (typeof handler === 'function') {
            node.addEventListener(evt, handler);
          }
        }
      } else if (key === 'hidden') {
        node.hidden = Boolean(val);
      } else if (key === 'disabled') {
        node.disabled = Boolean(val);
      } else if (key === 'checked') {
        node.checked = Boolean(val);
      } else if (key === 'value') {
        node.value = String(val);
      } else if (key === 'type' || key === 'id' || key === 'name' || key === 'placeholder' || key === 'title' || key === 'accept' || key === 'rows' || key === 'min' || key === 'max' || key === 'step' || key === 'htmlFor') {
        node[key] = val;
      } else if (INLINE_EVENT_ATTR_RE.test(key)) {
        throw new Error(`Strict CSP violation: inline event attribute "${key}" is forbidden.`);
      } else if (key === 'style') {
        throw new Error('Strict CSP violation: inline "style" attribute is forbidden.');
      } else {
        node.setAttribute(key, String(val));
      }
    }
  }

  for (const child of children) {
    if (child === null || child === undefined) continue;
    if (typeof child === 'string' || typeof child === 'number') {
      node.appendChild(document.createTextNode(String(child)));
    } else {
      node.appendChild(child);
    }
  }
  return node;
}
