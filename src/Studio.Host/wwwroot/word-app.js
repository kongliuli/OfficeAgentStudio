// src/Studio.Host/wwwroot/word-app.js
// Standalone WordAgent 3-Column Workbench (zero Univer/PDF/PPT dependencies)
import { WordRevisionViewer } from './adapters/word-viewer.js?v=2.1.1';
import { AgentMotionReplayEngine } from './replay-engine.js?v=2.1.1';
import { t, toggleLocale, applyI18nToDom } from './i18n.js?v=2.1.1';
import {
  CanvasWsClient,
  createTraceAppender,
  createToastController,
  createImportLoadingController,
  uploadFormWithProgress,
  initModelSettingsModal,
  createContextTabs,
  initRightPanelResizer,
  createHistoryController,
  createCursorPresenceController,
  createDockedSkillsController,
  createChatController
} from './workbench-shared.js?v=2.1.1';

const APP_KIND = 'word';
const DEFAULT_DOC_ID = 'report-q4-01';
const ACCEPT_EXT = '.docx';

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'studio-word';
let currentDocId = params.get('doc') || DEFAULT_DOC_ID;
let branchId = params.get('branch') || 'main';
let pendingProposeBlockId = '';
let pendingMediaAnchorBlockId = null;

function getAppMeta() {
  const name = t('app.word.name');
  return {
    icon: '📝',
    name,
    accept: ACCEPT_EXT,
    defaultDocId: DEFAULT_DOC_ID,
    defaultDisplayName: t('app.word.defaultDoc'),
    exportLabel: t('app.word.export'),
    dropHint: t('drop.sub.app', { accept: ACCEPT_EXT, app: name }),
    quickPrompts: [t('app.word.prompt1'), t('app.word.prompt2'), t('app.word.prompt3')]
  };
}

applyI18nToDom(document);
document.title = t('site.title.app', { appName: t('app.word.name') });

const shellEl = document.getElementById('word-shell');
const canvasStageEl = document.getElementById('canvas-stage');
const btnToggleOutline = document.getElementById('btn-toggle-outline');
const outlineToggleLabel = document.getElementById('outline-toggle-label');
const docSelect = document.getElementById('doc-select');
const wsDot = document.getElementById('ws-dot');
const wsStatus = document.getElementById('ws-status');
const viewModeButtons = document.querySelectorAll('[data-word-mode]');
const btnReplayLast = document.getElementById('btn-replay-last');
const btnWordMarkdown = document.getElementById('btn-word-markdown');
const btnUpload = document.getElementById('btn-upload');
const btnExportDoc = document.getElementById('btn-export-doc');
const btnLangTopbar = document.getElementById('btn-lang-topbar');
const btnToggleRight = document.getElementById('btn-toggle-right');
const fileUploadInput = document.getElementById('file-upload-input');
const wordMediaInput = document.getElementById('word-media-input');
const reviewCountBadge = document.getElementById('review-count-badge');
const assistantContextPill = document.getElementById('assistant-context-pill');
const dropOverlay = document.getElementById('drop-overlay');
const dropSubHint = document.getElementById('drop-sub-hint');

const outlineHost = document.getElementById('word-outline-host');
const outlineStats = document.getElementById('word-outline-stats');
const paperHost = document.getElementById('word-paper-host');
const reviewHost = document.getElementById('word-review-host');

// Propose Edit modal
const proposeModal = document.getElementById('propose-edit-modal');
const proposeBlockLabel = document.getElementById('propose-block-label');
const proposeFindInput = document.getElementById('propose-find-input');
const proposeReplaceInput = document.getElementById('propose-replace-input');
const btnClosePropose = document.getElementById('btn-close-propose');
const btnCancelPropose = document.getElementById('btn-cancel-propose');
const btnSubmitPropose = document.getElementById('btn-submit-propose');

// Page Setup modal
const pageSetupModal = document.getElementById('page-setup-modal');
const psHeaderInput = document.getElementById('ps-header-input');
const psFooterInput = document.getElementById('ps-footer-input');
const psSizeSelect = document.getElementById('ps-size-select');
const psOrientSelect = document.getElementById('ps-orient-select');
const psPageNumCheck = document.getElementById('ps-pagenum-check');
const btnClosePageSetup = document.getElementById('btn-close-pagesetup');
const btnCancelPageSetup = document.getElementById('btn-cancel-pagesetup');
const btnSubmitPageSetup = document.getElementById('btn-submit-pagesetup');

function updateOutlineToggleUi() {
  const collapsed = shellEl.classList.contains('outline-collapsed');
  if (outlineToggleLabel) {
    outlineToggleLabel.textContent = collapsed ? t('word.outline.expand') : t('word.outline.collapse');
  }
  btnToggleOutline?.classList.toggle('active', !collapsed);
}

const appendTrace = createTraceAppender(document.getElementById('trace-list'));
const showToast = createToastController(document.getElementById('studio-toast'));
const setImportLoading = createImportLoadingController({
  overlayEl: document.getElementById('import-loading-overlay'),
  topBarEl: document.getElementById('import-top-bar'),
  topFillEl: document.getElementById('import-top-fill'),
  iconEl: document.getElementById('import-loading-icon'),
  titleEl: document.getElementById('import-loading-title'),
  metaEl: document.getElementById('import-loading-meta'),
  progressFillEl: document.getElementById('import-progress-fill'),
  stageTextEl: document.getElementById('import-stage-text'),
  percentTextEl: document.getElementById('import-percent-text'),
  appIcon: '📝'
});

dropSubHint.textContent = getAppMeta().dropHint;

// 1. Replay & Multi-Cursor Engine
let cursorCtrl = null;
const replayEngine = new AgentMotionReplayEngine({
  stageEl: canvasStageEl,
  pointerEl: document.getElementById('agent-ghost-pointer'),
  rippleEl: document.getElementById('agent-ripple'),
  replayBarEl: document.getElementById('replay-bar'),
  cursorsLayerEl: document.getElementById('agent-cursors-layer'),
  onCursorsUpdated: (cursors, visible) => cursorCtrl?.render(cursors, visible),
  appKind: APP_KIND
});

// 2. Propose Edit & Page Setup Modals
function openProposeEditModal(block) {
  pendingProposeBlockId = block.blockId;
  if (proposeBlockLabel) proposeBlockLabel.textContent = block.blockId;
  if (proposeFindInput) proposeFindInput.value = block.plainText || '';
  if (proposeReplaceInput) proposeReplaceInput.value = block.plainText || '';
  proposeModal?.classList.add('open');
  proposeReplaceInput?.focus();
}
function closeProposeEditModal() {
  proposeModal?.classList.remove('open');
  pendingProposeBlockId = '';
}
btnClosePropose?.addEventListener('click', closeProposeEditModal);
btnCancelPropose?.addEventListener('click', closeProposeEditModal);
proposeModal?.addEventListener('click', (ev) => {
  if (ev.target === proposeModal) closeProposeEditModal();
});
btnSubmitPropose?.addEventListener('click', async () => {
  if (!pendingProposeBlockId) return;
  const ok = await wordViewer.proposeEdit({
    blockId: pendingProposeBlockId,
    findText: proposeFindInput.value,
    replaceText: proposeReplaceInput.value
  });
  if (ok) closeProposeEditModal();
});

function openPageSetupModal(projection) {
  const hf = projection?.headerFooter ?? {};
  const ps = projection?.pageSetup ?? {};
  if (psHeaderInput) psHeaderInput.value = hf.headerText || '';
  if (psFooterInput) psFooterInput.value = hf.footerText || '';
  if (psSizeSelect) psSizeSelect.value = ps.pageSize || 'A4';
  if (psOrientSelect) psOrientSelect.value = ps.orientation || 'portrait';
  if (psPageNumCheck) psPageNumCheck.checked = Boolean(hf.hasPageNumber);
  pageSetupModal?.classList.add('open');
}
function closePageSetupModal() {
  pageSetupModal?.classList.remove('open');
}
btnClosePageSetup?.addEventListener('click', closePageSetupModal);
btnCancelPageSetup?.addEventListener('click', closePageSetupModal);
pageSetupModal?.addEventListener('click', (ev) => {
  if (ev.target === pageSetupModal) closePageSetupModal();
});
btnSubmitPageSetup?.addEventListener('click', async () => {
  const ok1 = await wordViewer.manageSections({
    action: 'set_header_footer',
    headerText: psHeaderInput.value.trim(),
    footerText: psFooterInput.value.trim(),
    includePageNumber: Boolean(psPageNumCheck.checked)
  });
  const ok2 = await wordViewer.manageSections({
    action: 'set_page_setup',
    pageSize: psSizeSelect.value,
    orientation: psOrientSelect.value
  });
  if (ok1 || ok2) {
    showToast(t('word.pageSetup.done'), 'success');
    closePageSetupModal();
  }
});

wordMediaInput?.addEventListener('change', async () => {
  const file = wordMediaInput.files?.[0];
  wordMediaInput.value = '';
  if (!file) return;
  const reader = new FileReader();
  reader.onload = async () => {
    const dataUrl = String(reader.result || '');
    const commaIdx = dataUrl.indexOf(',');
    const base64Data = commaIdx >= 0 ? dataUrl.slice(commaIdx + 1) : dataUrl;
    await wordViewer.insertMedia({
      base64Data,
      contentType: file.type || 'image/png',
      anchorBlockId: pendingMediaAnchorBlockId,
      position: 'after',
      widthIn: 4.5,
      altText: file.name
    });
  };
  reader.readAsDataURL(file);
});

// 3. WordRevisionViewer (3-column split mount)
const wordViewer = new WordRevisionViewer({
  outlineContainer: outlineHost,
  paperContainer: paperHost,
  reviewContainer: reviewHost,
  statsContainer: outlineStats,
  workspaceId,
  branchId,
  documentId: currentDocId,
  onTrace: appendTrace,
  onMutated: async () => {
    await historyCtrl.refreshTimeline();
  },
  onStateChange: ({ viewMode, revisionsCount, commentsCount }) => {
    viewModeButtons.forEach((btn) => {
      btn.classList.toggle('active', btn.getAttribute('data-word-mode') === viewMode);
    });
    if (reviewCountBadge) {
      reviewCountBadge.textContent = String((revisionsCount || 0) + (commentsCount || 0));
    }
  },
  onRequestProposeEdit: (block) => openProposeEditModal(block),
  onRequestPageSetup: (proj) => openPageSetupModal(proj),
  onRequestInsertMedia: (blockId) => {
    pendingMediaAnchorBlockId = blockId;
    wordMediaInput?.click();
  },
  onToast: (msg, isErr) => showToast(msg, isErr ? 'error' : 'success')
});

viewModeButtons.forEach((btn) => {
  btn.addEventListener('click', () => {
    const mode = btn.getAttribute('data-word-mode');
    if (mode) wordViewer.setViewMode(mode);
  });
});

btnWordMarkdown?.addEventListener('click', () => wordViewer.openMarkdownPreview());

// 4. Shared Docked Panel Controllers
const settingsCtrl = initModelSettingsModal({
  modalEl: document.getElementById('settings-modal'),
  btnOpen: document.getElementById('btn-open-settings'),
  btnModelBadge: document.getElementById('btn-model-badge'),
  btnClose: document.getElementById('btn-close-settings'),
  btnCancel: document.getElementById('btn-cancel-settings'),
  btnSave: document.getElementById('btn-save-settings'),
  cfgBaseUrl: document.getElementById('cfg-base-url'),
  cfgApiKey: document.getElementById('cfg-api-key'),
  cfgModel: document.getElementById('cfg-model'),
  cfgStatusMsg: document.getElementById('cfg-status-msg')
});

const historyCtrl = createHistoryController({
  workspaceId,
  getDocumentId: () => currentDocId,
  getBranchId: () => branchId,
  setBranchId: (b) => {
    branchId = b;
    wordViewer.setBranch(b);
  },
  timelineListEl: document.getElementById('timeline-list'),
  branchSelectEl: document.getElementById('branch-select'),
  btnNewBranchEl: document.getElementById('btn-new-branch'),
  btnSnapshotEl: document.getElementById('btn-snapshot'),
  btnDiffEl: document.getElementById('btn-diff'),
  diffPanelEl: document.getElementById('diff-panel'),
  getCurrentSnapshotJson: async () => (wordViewer.projection ? JSON.stringify(wordViewer.projection) : null),
  onBranchSwitched: async (nextBranch) => {
    wordViewer.setBranch(nextBranch);
    await wordViewer.load();
  },
  onRestored: async () => {
    await wordViewer.load();
  },
  onReplayCommit: async (frames, titleLabel) => {
    const toPlay = frames.length > 0 ? frames : replayEngine.buildDemoFrames();
    await replayEngine.play(toPlay, { title: t('replay.commitTitle', { title: titleLabel }) });
  },
  onTrace: appendTrace,
  showToast
});

cursorCtrl = createCursorPresenceController({
  workspaceId,
  appKind: APP_KIND,
  getDocumentId: () => currentDocId,
  getActiveSheetName: () => null,
  replayEngine,
  countBadgeEl: document.getElementById('cursor-count-badge'),
  listEl: document.getElementById('cursor-presence-list'),
  btnVisibilityEl: document.getElementById('btn-cursor-visibility'),
  btnDemoEl: document.getElementById('btn-cursor-demo'),
  btnClearEl: document.getElementById('btn-cursor-clear'),
  onJumpToCursor: (cursor) => {
    if (cursor?.anchor) wordViewer.jumpToBlock(cursor.anchor);
  }
});

async function playRealSessionReplay({ title, steps }) {
  if (!Array.isArray(steps) || steps.length === 0) return;
  await replayEngine.play(steps, {
    title,
    onStep: async (step) => {
      if (step?.blockId) wordViewer.jumpToBlock(step.blockId);
    }
  });
}

const chatCtrl = createChatController({
  workspaceId,
  appKind: APP_KIND,
  getAppMeta,
  getDocumentId: () => currentDocId,
  getBranchId: () => branchId,
  loadModelConfig: settingsCtrl.loadModelConfig,
  openSettingsModal: settingsCtrl.openModal,
  chatMessagesEl: document.getElementById('chat-messages'),
  quickPromptsEl: document.getElementById('chat-quick-prompts'),
  chatInputEl: document.getElementById('chat-input'),
  btnSendEl: document.getElementById('btn-send-chat'),
  btnClearEl: document.getElementById('btn-clear-chat'),
  approvalSectionEl: document.getElementById('approval-section'),
  approvalListEl: document.getElementById('approval-list'),
  approvalBannerEl: document.getElementById('approval-banner'),
  replayEngine,
  playRealSessionReplay,
  onAfterTurn: async () => {
    await wordViewer.load();
    await historyCtrl.refreshTimeline();
  },
  onTrace: appendTrace
});

const skillsCtrl = createDockedSkillsController({
  appKind: APP_KIND,
  listEl: document.getElementById('skills-list'),
  previewEl: document.getElementById('skills-preview'),
  btnRefreshEl: document.getElementById('btn-skills-refresh'),
  chatInputEl: document.getElementById('chat-input'),
  onUseSkill: (name, opts) => {
    chatCtrl.setActiveSkill(name, { insertInInput: !opts?.focusOnly });
    if (!opts?.focusOnly) contextTabs.setTab('chat');
  }
});

const contextTabs = createContextTabs({
  tabsRoot: document.getElementById('context-tabs'),
  panelsRoot: document.getElementById('context-panels'),
  defaultTab: 'chat',
  onTabChange: (tabId) => {
    if (tabId === 'history') void historyCtrl.refreshTimeline();
    else if (tabId === 'skills') void skillsCtrl.load();
    else if (tabId === 'cursors') cursorCtrl.render(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  }
});

initRightPanelResizer(document.getElementById('resizer-right'));

// Toggle Outline & Right Panel
btnToggleOutline?.addEventListener('click', () => {
  shellEl.classList.toggle('outline-collapsed');
  updateOutlineToggleUi();
});

btnToggleRight?.addEventListener('click', () => {
  const collapsed = shellEl.classList.toggle('right-collapsed');
  btnToggleRight.classList.toggle('active', !collapsed);
});

// 5. Document Catalog & Switching
async function refreshDocumentList() {
  try {
    const res = await fetch('/api/workspace/documents');
    if (!res.ok) return;
    const data = await res.json();
    const docs = (data.documents ?? []).filter((d) => d.kind === APP_KIND);
    docSelect.innerHTML = '';
    const seen = new Set();
    const meta = getAppMeta();
    const combined = [
      ...docs,
      {
        documentId: currentDocId,
        kind: APP_KIND,
        displayName: currentDocId === DEFAULT_DOC_ID ? meta.defaultDisplayName : currentDocId
      }
    ].filter((d) => {
      if (seen.has(d.documentId)) return false;
      seen.add(d.documentId);
      return true;
    });
    combined.forEach((doc) => {
      const opt = document.createElement('option');
      opt.value = doc.documentId;
      opt.textContent = doc.displayName || doc.documentId;
      if (doc.documentId === currentDocId) opt.selected = true;
      docSelect.appendChild(opt);
    });
    const activeDoc = combined.find((d) => d.documentId === currentDocId);
    if (assistantContextPill) assistantContextPill.textContent = t('chat.focus', { doc: activeDoc?.displayName || currentDocId });
  } catch {
    // Ignore transient errors
  }
}

docSelect?.addEventListener('change', async () => {
  const nextDocId = docSelect.value;
  if (!nextDocId || nextDocId === currentDocId) return;
  currentDocId = nextDocId;
  wordViewer.setDocument(currentDocId);
  await wordViewer.load();
  await historyCtrl.refreshTimeline();
});

// 6. Import & Export
async function importFile(file) {
  if (!file) return;
  const lower = (file.name || '').toLowerCase();
  if (!lower.endsWith('.docx')) {
    showToast(t('import.toast.badType', { app: t('app.word.name'), accept: ACCEPT_EXT }), 'error');
    return;
  }
  const startedAt = performance.now();
  if (btnUpload) btnUpload.disabled = true;
  setImportLoading({ visible: true, fileName: file.name, fileSize: file.size, stage: t('import.stage.upload'), percent: 8 });
  try {
    const form = new FormData();
    form.append('file', file);
    form.append('workspaceId', workspaceId);
    form.append('branchId', branchId);
    const { ok, payload } = await uploadFormWithProgress('/api/workspace/documents/upload', form, (ratio) => {
      const pct = Math.round(ratio * 70);
      setImportLoading({
        visible: true,
        fileName: file.name,
        fileSize: file.size,
        stage: pct < 70 ? t('import.stage.upload') : t('import.stage.saving'),
        percent: pct
      });
    });
    if (!ok) throw new Error(payload?.error || t('import.toast.failed'));
    setImportLoading({ visible: true, fileName: file.name, fileSize: file.size, stage: t('import.stage.render'), percent: 88 });
    const importedDocId = payload?.document?.documentId || payload?.documentId;
    if (importedDocId) {
      currentDocId = importedDocId;
      wordViewer.setDocument(currentDocId);
      await refreshDocumentList();
      await wordViewer.load();
      await historyCtrl.refreshTimeline();
    }
    const sec = ((performance.now() - startedAt) / 1000).toFixed(1);
    setImportLoading({ visible: true, fileName: file.name, fileSize: file.size, stage: t('import.stage.done', { sec }), percent: 100, done: true });
    setTimeout(() => setImportLoading({ visible: false }), 650);
    showToast(t('import.toast.done', { name: file.name, sec }), 'success');
  } catch (err) {
    setImportLoading({ visible: false });
    showToast(err instanceof Error ? err.message : t('import.toast.failed'), 'error');
  } finally {
    if (btnUpload) btnUpload.disabled = false;
  }
}

btnUpload?.addEventListener('click', () => fileUploadInput?.click());
fileUploadInput?.addEventListener('change', async () => {
  const file = fileUploadInput.files?.[0];
  fileUploadInput.value = '';
  await importFile(file);
});

canvasStageEl?.addEventListener('dragover', (ev) => {
  ev.preventDefault();
  dropOverlay?.classList.add('visible');
});
canvasStageEl?.addEventListener('dragleave', (ev) => {
  if (ev.target === dropOverlay) dropOverlay?.classList.remove('visible');
});
canvasStageEl?.addEventListener('drop', async (ev) => {
  ev.preventDefault();
  dropOverlay?.classList.remove('visible');
  const file = ev.dataTransfer?.files?.[0];
  if (file) await importFile(file);
});

btnExportDoc?.addEventListener('click', () => {
  window.open(`/api/word/export?documentId=${encodeURIComponent(currentDocId)}`, '_blank', 'noopener');
});

btnReplayLast?.addEventListener('click', async () => {
  const last = chatCtrl.getLastReplaySession?.();
  if (last && last.steps?.length > 0) {
    await playRealSessionReplay(last);
  } else {
    await replayEngine.play(replayEngine.buildDemoFrames(), {
      title: t('replay.demoTitle', { app: t('app.word.name') })
    });
  }
});

// 7. Live Bilingual Switching
btnLangTopbar?.addEventListener('click', () => {
  toggleLocale();
  document.title = t('site.title.app', { appName: t('app.word.name') });
  dropSubHint.textContent = getAppMeta().dropHint;
  updateOutlineToggleUi();
  if (wordViewer.projection) wordViewer.render(wordViewer.projection);
  settingsCtrl.updateModelBadge();
  chatCtrl.renderMessages();
  chatCtrl.renderQuickPrompts();
  historyCtrl.refreshTimeline();
  cursorCtrl.render(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  skillsCtrl.load();
});

// 8. WebSocket Real-Time Sync (zero Univer dependency)
const wsClient = new CanvasWsClient({
  workspaceId,
  onStatusChange: (online, text) => {
    wsDot.classList.toggle('online', online);
    wsStatus.textContent = online
      ? t('topbar.sync.online')
      : text === 'Connecting...' ? t('topbar.sync.connecting') : t('topbar.sync.reconnecting');
  },
  onTrace: appendTrace,
  onWordProjection: async (data) => {
    if (!data?.documentId || data.documentId === currentDocId) {
      if (data?.projection) wordViewer.render(data.projection);
      else await wordViewer.load();
      replayEngine.animateLivePointer({ label: t('word.updatedPointer') });
      await historyCtrl.refreshTimeline();
    }
  },
  onCursorsSync: (data) => {
    replayEngine.syncCursors(data?.cursors ?? []);
  },
  onApprovalRequested: async () => {
    await chatCtrl.refreshApprovals();
  }
});

// 9. Boot Sequence
wsClient.connect();
void chatCtrl.refreshApprovals();
void fetch('/api/workspace/active-kinds', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ workspaceId, documentKinds: [APP_KIND] })
}).catch(() => {});
void cursorCtrl.loadInitial();
cursorCtrl.render([], true);

(async function boot() {
  await refreshDocumentList();
  await wordViewer.load();
  const graph = await historyCtrl.refreshTimeline();
  if ((!graph || graph.commits.length === 0) && wordViewer.projection) {
    await historyCtrl.saveManualCheckpoint('Initial document checkpoint', true);
  }
})();
