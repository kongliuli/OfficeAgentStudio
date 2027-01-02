// src/Studio.Web.Core/index.js
// Unified Zero-Build Native ES Module Entry Point for OfficeAgentStudio 4-Product Split
// Shared by ExcelAgent, WordAgent, PdfAgent, and PptAgent

export { StudioShell, mountStudioShell } from './core/shell.js';
export { createModalityAdapter, validateModalityAdapter, VALID_MODALITY_KINDS } from './core/adapter.js';
export { el, clear, escapeHtml, renderSafeMarkdown, setCssVar, formatFileSize } from './core/dom.js';
export { EventBus } from './core/events.js';
export {
  t,
  getLocale,
  setLocale,
  toggleLocale,
  onLocaleChange,
  registerMessages,
  applyI18nToDom,
  getMessageCatalog,
  SUPPORTED_LOCALES
} from './core/i18n.js';
export { StudioApiClient } from './core/api-client.js';
export { StudioRealtimeClient } from './core/realtime.js';

export { TopbarController } from './components/topbar.js';
export { RightPanelController, PANEL_TABS } from './components/right-panel.js';
export { ChatPanelController } from './components/chat-panel.js';
export { VersionGraphPanelController, assignVersionLanes, describeSemanticDiffOp } from './components/version-graph.js';
export { SkillsTabController } from './components/skills-panel.js';
export { CursorsTabController } from './components/cursors-panel.js';
export { ReplayCapsuleEngine } from './components/replay-capsule.js';
export { SettingsModalController, MODEL_PRESETS, loadModelConfig, saveModelConfig } from './components/settings-modal.js';
export { StageOverlaysController } from './components/approval-banner.js';
