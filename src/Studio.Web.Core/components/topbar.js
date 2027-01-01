// src/Studio.Web.Core/components/topbar.js
// 48px Minimal Topbar component (product-agnostic, strict CSP, live bilingual i18n).

import { createElement, clearElement } from '../dom.js';
import { t, applyI18nToDom, onLocaleChange } from '../i18n.js';

const SYNC_STATUS_KEYS = {
  connecting: 'topbar.sync.connecting',
  online: 'topbar.sync.online',
  reconnecting: 'topbar.sync.reconnecting',
  offline: 'topbar.sync.offline'
};

export class TopbarController {
  /**
   * @param {object} [options]
   * @param {{ id?: string, name?: string, nameKey?: string, icon?: string, tone?: string, accept?: string }} [options.product]
   * @param {Array<{ id: string, title: string }>} [options.documents]
   * @param {string} [options.activeDocumentId]
   * @param {'connecting'|'online'|'reconnecting'|'offline'} [options.syncStatus]
   * @param {boolean} [options.panelOpen]
   * @param {(docId: string) => void} [options.onDocumentChange]
   * @param {(file: File) => void} [options.onImportFile]
   * @param {() => void} [options.onImportClick]
   * @param {() => void} [options.onExportClick]
   * @param {() => void} [options.onOpenSettings]
   * @param {() => void} [options.onTogglePanel]
   */
  constructor(options = {}) {
    this.product = {
      id: options.product?.id || 'studio',
      name: options.product?.name || '',
      nameKey: options.product?.nameKey || '',
      icon: options.product?.icon || '✦',
      tone: options.product?.tone || '',
      accept: options.product?.accept || ''
    };
    this.documents = Array.isArray(options.documents) ? [...options.documents] : [];
    this.activeDocumentId = options.activeDocumentId || this.documents[0]?.id || '';
    this.syncStatus = options.syncStatus || 'connecting';
    this.customSyncLabel = null;
    this.panelOpen = options.panelOpen !== false;

    this.callbacks = {
      onDocumentChange: options.onDocumentChange || null,
      onImportFile: options.onImportFile || null,
      onImportClick: options.onImportClick || null,
      onExportClick: options.onExportClick || null,
      onOpenSettings: options.onOpenSettings || null,
      onTogglePanel: options.onTogglePanel || null
    };

    this._els = {};
    this.element = this._buildDom();
    this._unsubLocale = onLocaleChange(() => this._refreshLocale());

    this._renderProduct();
    this._renderDocuments();
    this._renderSyncStatus();
    this._renderPanelToggle();
    applyI18nToDom(this.element);
  }

  _buildDom() {
    const iconEl = createElement('span', { className: 'studio-product-icon', attrs: { 'aria-hidden': 'true' } });
    const nameEl = createElement('span', { className: 'studio-product-name' });
    const badgeEl = createElement('div', {
      className: 'studio-product-badge',
      dataset: { productId: this.product.id }
    }, [iconEl, nameEl]);

    const sepEl = createElement('span', { className: 'studio-topbar-sep', attrs: { 'aria-hidden': 'true' } });

    const docSelect = createElement('select', {
      className: 'studio-doc-select',
      attrs: { 'data-i18n-title': 'topbar.doc.title', 'data-i18n-aria': 'topbar.doc.title' },
      listeners: {
        change: () => {
          this.activeDocumentId = docSelect.value;
          this.callbacks.onDocumentChange?.(this.activeDocumentId);
        }
      }
    });

    const syncDot = createElement('span', { className: 'studio-sync-dot', attrs: { 'aria-hidden': 'true' } });
    const syncText = createElement('span', { className: 'studio-sync-text' });
    const syncPill = createElement('span', {
      className: 'studio-sync-pill',
      attrs: {
        role: 'status',
        'aria-live': 'polite',
        'data-i18n-title': 'topbar.sync.title'
      }
    }, [syncDot, syncText]);

    const leftEl = createElement('div', { className: 'studio-topbar-left' }, [
      badgeEl,
      sepEl,
      docSelect,
      syncPill
    ]);

    const fileInput = createElement('input', {
      type: 'file',
      hidden: true,
      accept: this.product.accept || '',
      listeners: {
        change: () => {
          const file = fileInput.files?.[0];
          if (file) {
            this.callbacks.onImportFile?.(file);
          }
          fileInput.value = '';
        }
      }
    });

    const importBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn',
      dataset: { topbarAction: 'import' },
      attrs: { 'data-i18n': 'topbar.import', 'data-i18n-title': 'topbar.import.title' },
      listeners: {
        click: () => {
          if (typeof this.callbacks.onImportClick === 'function') {
            this.callbacks.onImportClick();
          } else {
            fileInput.click();
          }
        }
      }
    });

    const exportBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn',
      dataset: { topbarAction: 'export' },
      attrs: { 'data-i18n': 'topbar.export', 'data-i18n-title': 'topbar.export.title' },
      listeners: {
        click: () => this.callbacks.onExportClick?.()
      }
    });

    const settingsBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-icon',
      dataset: { topbarAction: 'settings' },
      attrs: {
        'data-i18n-title': 'topbar.settings.title',
        'data-i18n-aria': 'topbar.settings.title'
      },
      textContent: '⚙',
      listeners: {
        click: () => this.callbacks.onOpenSettings?.()
      }
    });

    const panelToggleGlyph = createElement('span', {
      className: 'studio-btn-glyph',
      attrs: { 'aria-hidden': 'true' },
      textContent: '✦'
    });
    const panelToggleLabel = createElement('span', {
      attrs: { 'data-i18n': 'topbar.panel' }
    });
    const panelToggleBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-panel-toggle',
      dataset: { topbarAction: 'toggle-panel' },
      attrs: {
        'data-i18n-title': 'topbar.panel.title',
        'aria-expanded': String(this.panelOpen)
      },
      listeners: {
        click: () => this.callbacks.onTogglePanel?.()
      }
    }, [panelToggleGlyph, panelToggleLabel]);

    const rightEl = createElement('div', { className: 'studio-topbar-right' }, [
      fileInput,
      importBtn,
      exportBtn,
      settingsBtn,
      panelToggleBtn
    ]);

    const header = createElement('header', { className: 'studio-topbar' }, [leftEl, rightEl]);

    this._els = {
      header,
      badgeEl,
      iconEl,
      nameEl,
      docSelect,
      syncPill,
      syncText,
      fileInput,
      importBtn,
      exportBtn,
      settingsBtn,
      panelToggleBtn
    };

    return header;
  }

  _renderProduct() {
    const { iconEl, nameEl, badgeEl, fileInput } = this._els;
    badgeEl.dataset.productId = this.product.id;
    iconEl.textContent = this.product.icon || '✦';
    iconEl.className = this.product.tone
      ? `studio-product-icon tone-${this.product.tone}`
      : 'studio-product-icon';
    nameEl.textContent = this.product.nameKey
      ? t(this.product.nameKey)
      : (this.product.name || t('topbar.defaultProduct'));
    fileInput.accept = this.product.accept || '';
  }

  _renderDocuments() {
    const { docSelect } = this._els;
    clearElement(docSelect);

    if (this.documents.length === 0) {
      docSelect.appendChild(createElement('option', {
        value: '',
        textContent: t('topbar.doc.empty')
      }));
      docSelect.disabled = true;
      return;
    }

    docSelect.disabled = false;
    for (const doc of this.documents) {
      const opt = createElement('option', {
        value: doc.id,
        textContent: doc.title || doc.id
      });
      if (doc.id === this.activeDocumentId) {
        opt.selected = true;
      }
      docSelect.appendChild(opt);
    }
    if (this.activeDocumentId) {
      docSelect.value = this.activeDocumentId;
    }
  }

  _renderSyncStatus() {
    const { syncPill, syncText } = this._els;
    syncPill.dataset.status = this.syncStatus;
    const key = SYNC_STATUS_KEYS[this.syncStatus] || 'topbar.sync.connecting';
    syncText.textContent = this.customSyncLabel || t(key);
  }

  _renderPanelToggle() {
    const { panelToggleBtn } = this._els;
    panelToggleBtn.classList.toggle('is-active', this.panelOpen);
    panelToggleBtn.setAttribute('aria-expanded', String(this.panelOpen));
  }

  _refreshLocale() {
    applyI18nToDom(this.element);
    this._renderProduct();
    if (this.documents.length === 0) {
      this._renderDocuments();
    }
    this._renderSyncStatus();
  }

  setProduct(product = {}) {
    this.product = { ...this.product, ...product };
    this._renderProduct();
  }

  setDocuments(documents = [], activeDocumentId = null) {
    this.documents = Array.isArray(documents) ? [...documents] : [];
    if (activeDocumentId !== null && activeDocumentId !== undefined) {
      this.activeDocumentId = activeDocumentId;
    } else if (!this.documents.some((d) => d.id === this.activeDocumentId)) {
      this.activeDocumentId = this.documents[0]?.id || '';
    }
    this._renderDocuments();
  }

  setSyncStatus(status, customLabel = null) {
    this.syncStatus = status || 'connecting';
    this.customSyncLabel = customLabel;
    this._renderSyncStatus();
  }

  setPanelOpen(isOpen) {
    this.panelOpen = Boolean(isOpen);
    this._renderPanelToggle();
  }

  dispose() {
    this._unsubLocale?.();
  }
}

export function createTopbar(options = {}) {
  return new TopbarController(options);
}
