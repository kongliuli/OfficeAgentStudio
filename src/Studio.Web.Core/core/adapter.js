// src/Studio.Web.Core/core/adapter.js
// Modality Adapter Contract for independent product hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent)

import { t } from './i18n.js';

export const VALID_MODALITY_KINDS = ['excel', 'word', 'pdf', 'ppt'];

/**
 * Validates a modality adapter object supplied by an independent product host.
 * Throws a descriptive error if required fields or mount hooks are missing.
 *
 * @param {object} adapter
 */
export function validateModalityAdapter(adapter) {
  if (!adapter || typeof adapter !== 'object') {
    throw new Error('ModalityAdapter must be a non-null object.');
  }
  if (!adapter.kind || typeof adapter.kind !== 'string') {
    throw new Error('ModalityAdapter.kind is required (e.g. "excel" | "word" | "pdf" | "ppt").');
  }
  if (typeof adapter.mount !== 'function') {
    throw new Error(`ModalityAdapter("${adapter.kind}") must implement mount(container, context).`);
  }
  return true;
}

/**
 * Creates a normalized ModalityAdapter with safe defaults for optional hooks.
 *
 * @param {object} config
 * @param {string} config.kind - Modality identifier ('excel' | 'word' | 'pdf' | 'ppt' | custom)
 * @param {string} [config.icon] - Emoji or glyph icon for topbar identity badge
 * @param {string} [config.tone] - CSS tone class ('tone-excel' | 'tone-word' | 'tone-pdf' | 'tone-ppt')
 * @param {string} [config.accept] - File extensions accepted for import (e.g. '.xlsx,.xlsm')
 * @param {string} [config.defaultDocId] - Initial document ID
 * @param {() => string} [config.getProductName] - Localized product display name
 * @param {() => string} [config.getExportLabel] - Localized export button label
 * @param {() => string[]} [config.getQuickPrompts] - Localized chat quick prompts
 * @param {(container: HTMLElement, context: object) => (void | Promise<void>)} config.mount
 * @param {() => void} [config.unmount]
 * @param {(documentId: string, branchId: string) => (void | Promise<void>)} [config.loadDocument]
 * @param {(snapshotJson: string, options?: object) => (void | Promise<void>)} [config.applySnapshot]
 * @param {() => (string | null)} [config.getSnapshot]
 * @param {() => (string | null)} [config.getActiveSheetName]
 * @param {(anchor: string, meta?: object) => void} [config.jumpToAnchor]
 * @param {(frame: object, stageRect: DOMRect) => (object | null)} [config.resolveAnchorRect]
 * @param {(documentId: string) => (void | Promise<void>)} [config.exportDocument]
 * @param {(locale: string) => void} [config.onLocaleChange]
 * @param {(message: object) => (void | Promise<any>)} [config.onRealtimeMessage]
 * @param {() => Array<object>} [config.getDemoReplayFrames]
 */
export function createModalityAdapter(config) {
  validateModalityAdapter(config);
  const kind = config.kind.toLowerCase();
  const defaultsByKind = {
    excel: { icon: '📊', tone: 'tone-excel', accept: '.xlsx,.xlsm', defaultDocId: 'fin-model-01' },
    word: { icon: '📝', tone: 'tone-word', accept: '.docx', defaultDocId: 'report-q4-01' },
    pdf: { icon: '📑', tone: 'tone-pdf', accept: '.pdf', defaultDocId: 'filing-q4-01' },
    ppt: { icon: '📽', tone: 'tone-ppt', accept: '.pptx', defaultDocId: 'deck-q4-01' }
  }[kind] || { icon: '✦', tone: '', accept: '*', defaultDocId: 'doc-01' };

  return {
    kind,
    icon: config.icon || defaultsByKind.icon,
    tone: config.tone || defaultsByKind.tone,
    accept: config.accept || defaultsByKind.accept,
    defaultDocId: config.defaultDocId || defaultsByKind.defaultDocId,
    getProductName: config.getProductName || (() => {
      const key = `product.${kind}.name`;
      const translated = t(key);
      return translated !== key ? translated : kind.toUpperCase();
    }),
    getDefaultDocLabel: config.getDefaultDocLabel || (() => {
      const key = `product.${kind}.defaultDoc`;
      const translated = t(key);
      return translated !== key ? translated : (config.defaultDocId || defaultsByKind.defaultDocId);
    }),
    getExportLabel: config.getExportLabel || (() => {
      const key = `product.${kind}.export`;
      const translated = t(key);
      return translated !== key ? translated : t('topbar.export');
    }),
    getQuickPrompts: config.getQuickPrompts || (() => {
      const keys = [`product.${kind}.prompt1`, `product.${kind}.prompt2`, `product.${kind}.prompt3`];
      return keys.map((k) => t(k)).filter((v, idx) => v !== keys[idx]);
    }),
    mount: config.mount,
    unmount: config.unmount || (() => {}),
    loadDocument: config.loadDocument || (async () => {}),
    applySnapshot: config.applySnapshot || (async () => {}),
    getSnapshot: config.getSnapshot || (() => null),
    getActiveSheetName: config.getActiveSheetName || (() => null),
    jumpToAnchor: config.jumpToAnchor || (() => {}),
    resolveAnchorRect: config.resolveAnchorRect || (() => null),
    exportDocument: config.exportDocument || null,
    onLocaleChange: config.onLocaleChange || (() => {}),
    onRealtimeMessage: config.onRealtimeMessage || (async () => null),
    onAfterChatTurn: config.onAfterChatTurn || (async () => {}),
    getDemoReplayFrames: config.getDemoReplayFrames || null,
    extraTabs: Array.isArray(config.extraTabs) ? config.extraTabs : [],
    renderTopbarExtras: typeof config.renderTopbarExtras === 'function' ? config.renderTopbarExtras : null
  };
}
