// src/Studio.Web.Core/components/topbar.js
// 48px Minimalist Topbar: product identity, doc selector, sync status, import/export, replay, lang, settings, panel toggle

import { el, clear } from '../core/dom.js';
import { t } from '../core/i18n.js';

export class TopbarController {
  /**
   * @param {object} options
   * @param {object} options.adapter
   * @param {(docId: string) => void} options.onSelectDocument
   * @param {(file: File) => void} options.onImportFile
   * @param {() => void} options.onExport
   * @param {() => void} options.onReplay
   * @param {() => void} options.onToggleLocale
   * @param {() => void} options.onOpenSettings
   * @param {() => void} options.onTogglePanel
   */
  constructor(options) {
    this.adapter = options.adapter;
    this.options = options;
    this._syncState = 'connecting';
    this._documents = [];
    this._currentDocId = '';
    this._panelOpen = true;

    this.root = this._build();
  }

  _build() {
    this._iconEl = el('span', {
      className: `oas-product-icon ${this.adapter.tone || ''}`.trim(),
      'aria-hidden': 'true',
      text: this.adapter.icon
    });
    this._nameEl = el('span', {
      className: 'oas-product-name',
      text: this.adapter.getProductName()
    });
    const identity = el('div', { className: 'oas-product-identity' }, this._iconEl, this._nameEl);

    this._docSelect = el('select', {
      className: 'oas-doc-select',
      'data-i18n-title': 'topbar.doc.title',
      'data-i18n-aria': 'topbar.doc.title',
      title: t('topbar.doc.title'),
      'aria-label': t('topbar.doc.title'),
      on: {
        change: () => {
          const val = this._docSelect.value;
          if (val && val !== this._currentDocId) {
            this._currentDocId = val;
            this.options.onSelectDocument?.(val);
          }
        }
      }
    });

    this._syncDot = el('span', { className: 'oas-sync-dot', 'aria-hidden': 'true' });
    this._syncText = el('span', { text: t('topbar.sync.connecting') });
    const syncPill = el('span', {
      className: 'oas-sync-pill',
      'data-i18n-title': 'topbar.sync.title',
      title: t('topbar.sync.title')
    }, this._syncDot, this._syncText);

    this._leftExtraSlot = el('div', { className: 'oas-topbar-slot', hidden: true });
    this._centerSlot = el('div', { className: 'oas-topbar-center', hidden: true });
    this._rightExtraSlot = el('div', { className: 'oas-topbar-slot', hidden: true });

    const left = el('div', { className: 'oas-topbar-left' },
      this._leftExtraSlot,
      identity,
      el('span', { className: 'oas-top-sep', 'aria-hidden': 'true' }),
      this._docSelect,
      syncPill
    );

    this._fileInput = el('input', {
      type: 'file',
      accept: this.adapter.accept || '*',
      hidden: true,
      on: {
        change: () => {
          const file = this._fileInput.files?.[0];
          if (file) {
            this.options.onImportFile?.(file);
            this._fileInput.value = '';
          }
        }
      }
    });

    this._btnImport = el('button', {
      type: 'button',
      className: 'oas-btn',
      'data-i18n': 'topbar.import',
      'data-i18n-title': 'topbar.import.title',
      title: t('topbar.import.title'),
      text: t('topbar.import'),
      on: { click: () => this._fileInput.click() }
    });

    this._btnExport = el('button', {
      type: 'button',
      className: 'oas-btn',
      'data-i18n-title': 'topbar.export.title',
      title: t('topbar.export.title'),
      text: this.adapter.getExportLabel(),
      on: { click: () => this.options.onExport?.() }
    });

    this._btnReplay = el('button', {
      type: 'button',
      className: 'oas-btn',
      'data-i18n-title': 'topbar.replay.title',
      title: t('topbar.replay.title'),
      on: { click: () => this.options.onReplay?.() }
    }, el('span', { 'aria-hidden': 'true', text: '▶' }), el('span', { 'data-i18n': 'topbar.replay', text: t('topbar.replay') }));

    this._btnLang = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft',
      'data-action': 'toggle-locale',
      'data-i18n': 'lang.toggle',
      'data-i18n-title': 'lang.toggle.title',
      title: t('lang.toggle.title'),
      text: t('lang.toggle'),
      on: { click: () => this.options.onToggleLocale?.() }
    });

    this._btnSettings = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-icon',
      'data-action': 'open-settings',
      'data-i18n-title': 'topbar.settings.title',
      'data-i18n-aria': 'topbar.settings.title',
      title: t('topbar.settings.title'),
      'aria-label': t('topbar.settings.title'),
      text: '⚙',
      on: { click: () => this.options.onOpenSettings?.() }
    });

    this._btnPanelToggle = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-accent-soft is-active',
      'data-action': 'toggle-panel',
      'aria-expanded': 'true',
      'data-i18n-title': 'topbar.panelToggle.title',
      title: t('topbar.panelToggle.title'),
      on: { click: () => this.options.onTogglePanel?.() }
    }, el('span', { 'aria-hidden': 'true', text: '✦' }), el('span', { 'data-i18n': 'topbar.panelToggle', text: t('topbar.panelToggle') }));

    const right = el('div', { className: 'oas-topbar-right' },
      this._fileInput,
      this._rightExtraSlot,
      this._btnReplay,
      this._btnImport,
      this._btnExport,
      this._btnLang,
      this._btnSettings,
      this._btnPanelToggle
    );

    return el('header', { className: 'oas-topbar' }, left, this._centerSlot, right);
  }

  setExtras({ left = null, center = null, right = null } = {}) {
    const mountSlot = (slot, content) => {
      clear(slot);
      if (!content) {
        slot.hidden = true;
        return;
      }
      const items = Array.isArray(content) ? content : [content];
      for (const item of items) {
        if (item) slot.appendChild(item);
      }
      slot.hidden = slot.childElementCount === 0;
    };
    mountSlot(this._leftExtraSlot, left);
    mountSlot(this._centerSlot, center);
    mountSlot(this._rightExtraSlot, right);
  }

  setDocuments(documents, activeDocId) {
    this._documents = Array.isArray(documents) ? documents : [];
    this._currentDocId = activeDocId || '';
    clear(this._docSelect);
    for (const doc of this._documents) {
      const lockSuffix = doc.readOnlyLocked ? ` · ${t('topbar.readonly')}` : '';
      const opt = el('option', {
        value: doc.documentId,
        text: `${doc.displayName || doc.documentId}${lockSuffix}`
      });
      if (doc.documentId === this._currentDocId) {
        opt.selected = true;
      }
      this._docSelect.appendChild(opt);
    }
  }

  getActiveDocumentLabel() {
    const selected = this._docSelect.options[this._docSelect.selectedIndex];
    return selected ? selected.textContent : this._currentDocId;
  }

  setSyncState(state) {
    this._syncState = state || 'connecting';
    this._syncDot.classList.toggle('is-online', this._syncState === 'online');
    const keyMap = {
      online: 'topbar.sync.online',
      connecting: 'topbar.sync.connecting',
      reconnecting: 'topbar.sync.reconnecting',
      offline: 'topbar.sync.offline'
    };
    this._syncText.textContent = t(keyMap[this._syncState] || 'topbar.sync.connecting');
  }

  setImportBusy(busy) {
    this._btnImport.disabled = Boolean(busy);
  }

  setPanelOpen(open) {
    this._panelOpen = Boolean(open);
    this._btnPanelToggle.classList.toggle('is-active', this._panelOpen);
    this._btnPanelToggle.setAttribute('aria-expanded', String(this._panelOpen));
  }

  refreshLocale() {
    this._nameEl.textContent = this.adapter.getProductName();
    this._btnExport.textContent = this.adapter.getExportLabel();
    this.setSyncState(this._syncState);
    if (this._documents.length > 0) {
      this.setDocuments(this._documents, this._currentDocId);
    }
  }
}
