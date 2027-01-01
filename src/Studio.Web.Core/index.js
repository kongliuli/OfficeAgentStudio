// src/Studio.Web.Core/index.js
// Public ES Module entry point for Studio.Web.Core (zero-build, strict CSP).

export {
  getLocale,
  setLocale,
  toggleLocale,
  onLocaleChange,
  t,
  applyI18nToDom,
  registerMessages,
  getSupportedLocales,
  getMessages
} from './i18n.js';

export { createElement, clearElement, escapeHtml } from './dom.js';
export { TopbarController, createTopbar } from './components/topbar.js';
export { ContextualPanelController, createContextualPanel, CONTEXTUAL_TABS } from './components/contextual-panel.js';
export { ReplayCapsuleController, createReplayCapsule } from './components/replay-capsule.js';
export { SettingsModalController, createSettingsModal } from './components/settings-modal.js';
export { renderLayerFsGraph } from './components/version-graph.js';
export { StudioShell, createStudioShell } from './shell.js';
