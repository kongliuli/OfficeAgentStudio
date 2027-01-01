// src/Studio.Web.Core/shell.js
// Product-agnostic Minimal Contextual Shell orchestrator for OfficeAgentStudio.
// Standalone per-product shell; strict CSP; live bilingual i18n.

import { createElement, clearElement } from './dom.js';
import { applyI18nToDom, onLocaleChange, getLocale, setLocale, toggleLocale } from './i18n.js';
import { TopbarController } from './components/topbar.js';
import { ContextualPanelController } from './components/contextual-panel.js';
import { ReplayCapsuleController } from './components/replay-capsule.js';
import { SettingsModalController } from './components/settings-modal.js';

export class StudioShell {
  /**
   * @param {object} options
   * @param {HTMLElement} options.mountEl
   * @param {{ id?: string, name?: string, nameKey?: string, icon?: string, tone?: string, accept?: string }} [options.product]
   * @param {Array<{ id: string, title: string }>} [options.documents]
   * @param {string} [options.activeDocumentId]
   * @param {'connecting'|'online'|'reconnecting'|'offline'} [options.syncStatus]
   * @param {boolean} [options.panelOpen]
   * @param {'assistant'|'versions'|'skills'|'cursors'} [options.initialTab]
   * @param {{ baseUrl?: string, apiKey?: string, model?: string }} [options.modelConfig]
   * @param {object} [options.hooks]
   */
  constructor(options = {}) {
    if (!options.mountEl) {
      throw new Error('StudioShell requires options.mountEl');
    }

    this.mountEl = options.mountEl;
    this.product = options.product || {};
    this.panelOpen = options.panelOpen !== false;
    this._toastTimer = null;

    const hooks = options.hooks || {};

    this.topbar = new TopbarController({
      product: this.product,
      documents: options.documents || [],
      activeDocumentId: options.activeDocumentId,
      syncStatus: options.syncStatus || 'connecting',
      panelOpen: this.panelOpen,
      onDocumentChange: (docId) => {
        const doc = this.topbar.documents.find((d) => d.id === docId);
        this.panel.setContextDoc(doc?.title || docId);
        hooks.onDocumentChange?.(docId, doc || null);
      },
      onImportFile: (file) => hooks.onImportFile?.(file),
      onImportClick: hooks.onImportClick || null,
      onExportClick: () => hooks.onExportClick?.(),
      onOpenSettings: () => this.settings.open(),
      onTogglePanel: () => this.togglePanel()
    });

    this.panel = new ContextualPanelController({
      product: this.product,
      initialTab: options.initialTab || 'assistant',
      open: this.panelOpen,
      onTabChange: (tabId) => hooks.onTabChange?.(tabId),
      onOpenChange: (isOpen) => {
        this._applyPanelOpenState(isOpen);
        hooks.onPanelOpenChange?.(isOpen);
      },
      assistant: {
        ...hooks.assistant,
        onOpenSettings: () => this.settings.open()
      },
      versions: hooks.versions,
      skills: hooks.skills,
      cursors: hooks.cursors
    });

    this.replayCapsule = new ReplayCapsuleController({
      ...(options.replay || {}),
      onPlay: (state) => hooks.replay?.onPlay?.(state),
      onPause: (state) => hooks.replay?.onPause?.(state),
      onStepChange: (idx, frame) => hooks.replay?.onStepChange?.(idx, frame),
      onSpeedChange: (speed) => hooks.replay?.onSpeedChange?.(speed),
      onCollapseChange: (collapsed) => hooks.replay?.onCollapseChange?.(collapsed),
      onDismiss: () => hooks.replay?.onDismiss?.()
    });

    this.settings = new SettingsModalController({
      modelConfig: options.modelConfig || {},
      onSaveModelConfig: (cfg) => {
        this.panel.setModelStatus({ model: cfg.model, ready: Boolean(cfg.baseUrl && cfg.model) });
        hooks.onSaveModelConfig?.(cfg);
      },
      onLocaleChange: (locale) => hooks.onLocaleChange?.(locale)
    });

    this._toastEl = createElement('div', {
      className: 'studio-toast',
      attrs: { role: 'status', 'aria-live': 'polite' }
    });

    this._canvasSlotEl = createElement('div', {
      className: 'studio-canvas-slot',
      dataset: { slot: 'canvas' }
    });

    this._canvasStageEl = createElement('main', { className: 'studio-canvas-stage' }, [
      this._toastEl,
      this._canvasSlotEl,
      this.replayCapsule.element
    ]);

    this._resizerEl = createElement('div', {
      className: 'studio-resizer',
      attrs: { role: 'separator', 'aria-orientation': 'vertical' }
    });

    this._workspaceEl = createElement('div', { className: 'studio-workspace' }, [
      this._canvasStageEl,
      this._resizerEl,
      this.panel.element
    ]);

    this.rootEl = createElement('div', { className: 'studio-shell' }, [
      this.topbar.element,
      this._workspaceEl,
      this.settings.element
    ]);

    this._bindResizer();
    this._applyPanelOpenState(this.panelOpen);

    if (options.documents?.length) {
      const initialDoc = options.documents.find((d) => d.id === this.topbar.activeDocumentId) || options.documents[0];
      if (initialDoc) {
        this.panel.setContextDoc(initialDoc.title || initialDoc.id);
      }
    }

    if (options.modelConfig?.model) {
      this.panel.setModelStatus({
        model: options.modelConfig.model,
        ready: Boolean(options.modelConfig.baseUrl && options.modelConfig.model)
      });
    }

    clearElement(this.mountEl);
    this.mountEl.appendChild(this.rootEl);
    applyI18nToDom(this.rootEl);

    this._unsubLocale = onLocaleChange(() => {
      applyI18nToDom(this.rootEl);
    });
  }

  _bindResizer() {
    let dragging = false;

    const onMouseMove = (ev) => {
      if (!dragging) return;
      const shellRect = this.rootEl.getBoundingClientRect();
      const rawWidth = shellRect.right - ev.clientX - 12;
      const clamped = Math.max(300, Math.min(560, Math.round(rawWidth)));
      this.rootEl.style.setProperty('--studio-panel-width', `${clamped}px`);
    };

    const onMouseUp = () => {
      if (!dragging) return;
      dragging = false;
      this._resizerEl.classList.remove('is-dragging');
    };

    this._resizerEl.addEventListener('mousedown', (ev) => {
      ev.preventDefault();
      dragging = true;
      this._resizerEl.classList.add('is-dragging');
    });

    if (typeof window !== 'undefined') {
      window.addEventListener('mousemove', onMouseMove);
      window.addEventListener('mouseup', onMouseUp);
    }

    this._unbindResizer = () => {
      if (typeof window !== 'undefined') {
        window.removeEventListener('mousemove', onMouseMove);
        window.removeEventListener('mouseup', onMouseUp);
      }
    };
  }

  _applyPanelOpenState(isOpen) {
    this.panelOpen = Boolean(isOpen);
    this.rootEl.classList.toggle('is-panel-collapsed', !this.panelOpen);
    this.topbar.setPanelOpen(this.panelOpen);
  }

  getCanvasElement() {
    return this._canvasSlotEl;
  }

  getLocale() {
    return getLocale();
  }

  setLocale(locale) {
    return setLocale(locale);
  }

  toggleLocale() {
    return toggleLocale();
  }

  openPanel(tabId = null) {
    this.panel.open(tabId);
  }

  closePanel() {
    this.panel.close();
  }

  togglePanel() {
    return this.panel.toggle();
  }

  setActiveTab(tabId) {
    if (!this.panelOpen) this.openPanel(tabId);
    return this.panel.setActiveTab(tabId);
  }

  showToast(message, tone = 'success', durationMs = 2800) {
    if (this._toastTimer) clearTimeout(this._toastTimer);
    this._toastEl.textContent = String(message ?? '');
    this._toastEl.className = `studio-toast is-visible tone-${tone}`;
    this._toastTimer = setTimeout(() => {
      this._toastEl.classList.remove('is-visible');
    }, durationMs);
  }

  dispose() {
    if (this._toastTimer) clearTimeout(this._toastTimer);
    this._unbindResizer?.();
    this._unsubLocale?.();
    this.topbar.dispose();
    this.panel.dispose();
    this.replayCapsule.dispose();
    this.settings.dispose();
    this.rootEl.remove();
  }
}

export function createStudioShell(options = {}) {
  return new StudioShell(options);
}
