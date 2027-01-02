// src/Studio.Web.Core/components/right-panel.js
// Unified Right-Side Docked 4-Tab Contextual Panel (WAI-ARIA tablist, mutual exclusion, zero canvas occlusion)

import { el, setCssVar } from '../core/dom.js';
import { t } from '../core/i18n.js';

export const PANEL_TABS = [
  { id: 'assistant', icon: '✦', labelKey: 'panel.tab.assistant' },
  { id: 'versions', icon: '⎇', labelKey: 'panel.tab.versions' },
  { id: 'skills', icon: '⚡', labelKey: 'panel.tab.skills' },
  { id: 'cursors', icon: '◎', labelKey: 'panel.tab.cursors', hasCount: true }
];

export class RightPanelController {
  /**
   * @param {object} [options]
   * @param {string} [options.initialTab]
   * @param {(tabId: string) => void} [options.onTabChange]
   * @param {(open: boolean) => void} [options.onOpenChange]
   */
  constructor(options = {}) {
    this.activeTab = options.initialTab || 'assistant';
    this.isOpen = true;
    this.onTabChange = options.onTabChange || (() => {});
    this.onOpenChange = options.onOpenChange || (() => {});
    const extraTabs = Array.isArray(options.extraTabs) ? options.extraTabs : [];
    this.tabs = [...PANEL_TABS];
    for (const extra of extraTabs) {
      if (!extra?.id || this.tabs.some((tItem) => tItem.id === extra.id)) continue;
      const insertAt = typeof extra.insertAt === 'number'
        ? Math.max(0, Math.min(this.tabs.length, extra.insertAt))
        : 1;
      this.tabs.splice(insertAt, 0, extra);
    }

    /** @type {Map<string, HTMLButtonElement>} */
    this._tabButtons = new Map();
    /** @type {Map<string, HTMLElement>} */
    this._tabPanels = new Map();
    /** @type {Map<string, HTMLElement>} */
    this._tabCounts = new Map();
    this._cursorCountEl = null;

    this.resizerEl = this._buildResizer();
    this.root = this._buildPanel();
    this.selectTab(this.activeTab, { focus: false, silent: true });
  }

  _buildResizer() {
    const resizer = el('div', {
      className: 'oas-resizer',
      role: 'separator',
      'aria-orientation': 'vertical',
      'aria-label': 'Resize panel'
    });

    resizer.addEventListener('mousedown', (e) => {
      e.preventDefault();
      resizer.classList.add('is-dragging');
      const onMove = (ev) => {
        const width = window.innerWidth - ev.clientX;
        const clamped = Math.max(300, Math.min(560, Math.round(width)));
        setCssVar(document.documentElement, '--oas-panel-width', `${clamped}px`);
      };
      const onUp = () => {
        resizer.classList.remove('is-dragging');
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
        window.removeEventListener('blur', onUp);
        window.dispatchEvent(new Event('resize'));
      };
      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
      window.addEventListener('blur', onUp);
    });

    return resizer;
  }

  _buildPanel() {
    const tabList = el('div', {
      className: 'oas-tab-strip',
      role: 'tablist',
      'data-i18n-aria': 'panel.ariaLabel',
      'aria-label': t('panel.ariaLabel')
    });

    const body = el('div', { className: 'oas-tab-body' });

    for (const tab of this.tabs) {
      const tabId = `oas-tab-${tab.id}`;
      const panelId = `oas-tabpanel-${tab.id}`;

      const children = [
        el('span', { 'aria-hidden': 'true', text: tab.icon }),
        el('span', { className: 'oas-tab-label', 'data-i18n': tab.labelKey, text: t(tab.labelKey) })
      ];

      if (tab.hasCount) {
        const countEl = el('span', { className: 'oas-tab-count oas-tabular-nums', text: '0' });
        this._tabCounts.set(tab.id, countEl);
        if (tab.id === 'cursors') this._cursorCountEl = countEl;
        children.push(countEl);
      }

      const btn = el('button', {
        type: 'button',
        id: tabId,
        className: 'oas-tab-btn',
        role: 'tab',
        'aria-selected': 'false',
        'aria-controls': panelId,
        tabindex: '-1',
        dataset: { tabId: tab.id },
        on: {
          click: () => this.selectTab(tab.id),
          keydown: (ev) => this._handleTabKeyDown(ev, tab.id)
        }
      }, ...children);

      const panel = el('section', {
        id: panelId,
        className: 'oas-tab-panel',
        role: 'tabpanel',
        'aria-labelledby': tabId,
        dataset: { tabPanel: tab.id },
        hidden: true
      });

      this._tabButtons.set(tab.id, btn);
      this._tabPanels.set(tab.id, panel);
      tabList.appendChild(btn);
      body.appendChild(panel);
    }

    return el('aside', {
      className: 'oas-right-panel',
      'data-i18n-aria': 'panel.ariaLabel',
      'aria-label': t('panel.ariaLabel')
    }, tabList, body);
  }

  _handleTabKeyDown(ev, currentId) {
    const ids = this.tabs.map((item) => item.id);
    const idx = ids.indexOf(currentId);
    if (idx < 0) return;

    let nextIdx = -1;
    if (ev.key === 'ArrowRight') nextIdx = (idx + 1) % ids.length;
    else if (ev.key === 'ArrowLeft') nextIdx = (idx - 1 + ids.length) % ids.length;
    else if (ev.key === 'Home') nextIdx = 0;
    else if (ev.key === 'End') nextIdx = ids.length - 1;

    if (nextIdx >= 0) {
      ev.preventDefault();
      this.selectTab(ids[nextIdx], { focus: true });
    }
  }

  /**
   * Returns the mount container element for one of the 4 tabs.
   * @param {'assistant'|'versions'|'skills'|'cursors'} tabId
   * @returns {HTMLElement | null}
   */
  getPanelContainer(tabId) {
    return this._tabPanels.get(tabId) || null;
  }

  /**
   * Activates a tab with strict mutual exclusion (only one tabpanel visible at a time).
   * @param {'assistant'|'versions'|'skills'|'cursors'} tabId
   * @param {{ focus?: boolean, silent?: boolean }} [opts]
   */
  selectTab(tabId, { focus = false, silent = false } = {}) {
    if (!this._tabButtons.has(tabId)) return;
    this.activeTab = tabId;

    for (const [id, btn] of this._tabButtons.entries()) {
      const selected = id === tabId;
      btn.setAttribute('aria-selected', selected ? 'true' : 'false');
      btn.setAttribute('tabindex', selected ? '0' : '-1');
      if (selected && focus) btn.focus();
    }

    for (const [id, panel] of this._tabPanels.entries()) {
      panel.hidden = id !== tabId;
    }

    if (!this.isOpen) {
      this.setOpen(true);
    }

    if (!silent) {
      this.onTabChange(tabId);
    }
  }

  setOpen(open) {
    this.isOpen = Boolean(open);
    this.onOpenChange(this.isOpen);
  }

  toggleOpen() {
    this.setOpen(!this.isOpen);
  }

  setCursorCount(count) {
    this.setTabCount('cursors', count);
  }

  setTabCount(tabId, count) {
    const elCount = this._tabCounts.get(tabId);
    if (!elCount) return;
    const n = Math.max(0, Number(count) || 0);
    elCount.textContent = String(n);
    elCount.classList.toggle('has-active', n > 0);
  }
}
