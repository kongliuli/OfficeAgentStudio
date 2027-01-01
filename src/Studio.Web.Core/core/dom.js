// src/Studio.Web.Core/core/dom.js
// Strict-CSP DOM helpers (zero inline event handlers, zero inline style="..." attributes)

/**
 * Escapes HTML special characters for safe text interpolation.
 * @param {unknown} value
 * @returns {string}
 */
export function escapeHtml(value) {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

/**
 * Creates a DOM element using strict-CSP-safe properties and addEventListener bindings.
 * Inline `style` and `on*` attributes are explicitly rejected.
 *
 * @param {string} tag
 * @param {object} [props]
 * @param  {...(Node|string|null|undefined|false)} children
 * @returns {HTMLElement}
 */
export function el(tag, props = null, ...children) {
  const node = document.createElement(tag);
  if (props && typeof props === 'object') {
    for (const [key, val] of Object.entries(props)) {
      if (val === undefined || val === null || val === false) continue;
      if (key === 'className' || key === 'class') {
        node.className = String(val);
      } else if (key === 'text' || key === 'textContent') {
        node.textContent = String(val);
      } else if (key === 'dataset' && typeof val === 'object') {
        for (const [dk, dv] of Object.entries(val)) {
          if (dv !== undefined && dv !== null) {
            node.dataset[dk] = String(dv);
          }
        }
      } else if (key === 'attrs' && typeof val === 'object') {
        for (const [ak, av] of Object.entries(val)) {
          if (av === undefined || av === null || av === false) continue;
          const lower = ak.toLowerCase();
          if (lower === 'style' || lower.startsWith('on')) {
            throw new Error(`Strict CSP violation: attribute "${ak}" is forbidden in el().`);
          }
          node.setAttribute(ak, av === true ? '' : String(av));
        }
      } else if (key === 'on' && typeof val === 'object') {
        for (const [eventName, handler] of Object.entries(val)) {
          if (typeof handler === 'function') {
            node.addEventListener(eventName, handler);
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
      } else if (key === 'type' || key === 'id' || key === 'name' || key === 'placeholder' || key === 'title' || key === 'role' || key === 'rows' || key === 'max' || key === 'min' || key === 'step' || key === 'accept' || key === 'autocomplete' || key === 'maxLength') {
        node[key] = val;
      } else if (key.startsWith('aria-') || key.startsWith('data-')) {
        node.setAttribute(key, String(val));
      } else if (key.toLowerCase() === 'style' || key.toLowerCase().startsWith('on')) {
        throw new Error(`Strict CSP violation: property "${key}" is forbidden in el().`);
      } else {
        node.setAttribute(key, val === true ? '' : String(val));
      }
    }
  }

  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    if (typeof child === 'string' || typeof child === 'number') {
      node.appendChild(document.createTextNode(String(child)));
    } else {
      node.appendChild(child);
    }
  }
  return node;
}

/**
 * Removes all children from an element.
 * @param {Element | null | undefined} node
 */
export function clear(node) {
  if (!node) return;
  while (node.firstChild) {
    node.removeChild(node.firstChild);
  }
}

/**
 * Sets a CSS custom property via CSSOM (no inline style="..." attribute serialization).
 * @param {HTMLElement | null | undefined} node
 * @param {string} name Must start with `--`
 * @param {string} value
 */
export function setCssVar(node, name, value) {
  if (!node || !name.startsWith('--')) return;
  node.style.setProperty(name, String(value));
}

/**
 * Formats byte counts for human-readable file size display.
 * @param {number} bytes
 * @returns {string}
 */
export function formatFileSize(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/**
 * Renders safe, CSP-compliant Markdown HTML (tables, lists, headings, inline code, bold)
 * without emitting any inline `style=` or `on*=` attributes.
 * @param {string} rawText
 * @returns {string}
 */
export function renderSafeMarkdown(rawText) {
  const text = String(rawText ?? '').replace(/\r\n/g, '\n');
  const lines = text.split('\n');
  const htmlParts = [];
  let i = 0;

  const formatInline = (str) => escapeHtml(str)
    .replace(/`([^`]+)`/g, '<code class="oas-md-code">$1</code>')
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');

  while (i < lines.length) {
    const line = lines[i];

    // Markdown table
    if (line.trim().startsWith('|') && i + 1 < lines.length && /^\s*\|?[\s:-]+\|/.test(lines[i + 1])) {
      const parseRow = (rowStr) => rowStr.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map((c) => c.trim());
      const headers = parseRow(line);
      i += 2;
      const bodyRows = [];
      while (i < lines.length && lines[i].trim().startsWith('|')) {
        bodyRows.push(parseRow(lines[i]));
        i++;
      }
      const thead = `<thead><tr>${headers.map((h) => `<th>${formatInline(h)}</th>`).join('')}</tr></thead>`;
      const tbody = `<tbody>${bodyRows.map((r) => `<tr>${r.map((c) => `<td>${formatInline(c)}</td>`).join('')}</tr>`).join('')}</tbody>`;
      htmlParts.push(`<div class="oas-md-table-wrap"><table class="oas-md-table">${thead}${tbody}</table></div>`);
      continue;
    }

    // Unordered list
    if (/^\s*[-*•]\s+/.test(line)) {
      const items = [];
      while (i < lines.length && /^\s*[-*•]\s+/.test(lines[i])) {
        items.push(`<li>${formatInline(lines[i].replace(/^\s*[-*•]\s+/, ''))}</li>`);
        i++;
      }
      htmlParts.push(`<ul class="oas-md-list">${items.join('')}</ul>`);
      continue;
    }

    // Heading
    const headingMatch = line.match(/^(#{1,3})\s+(.+)$/);
    if (headingMatch) {
      htmlParts.push(`<div class="oas-md-heading">${formatInline(headingMatch[2])}</div>`);
      i++;
      continue;
    }

    if (line.trim() === '') {
      htmlParts.push('<div class="oas-md-gap"></div>');
    } else {
      htmlParts.push(`<p class="oas-md-p">${formatInline(line)}</p>`);
    }
    i++;
  }

  return htmlParts.join('');
}
