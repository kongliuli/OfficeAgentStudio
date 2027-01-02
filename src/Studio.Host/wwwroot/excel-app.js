// src/Studio.Host/wwwroot/excel-app.js
// Standalone ExcelAgent Workbench (zero Word/PDF/PPT dependencies)

import {
  createUniver,
  LocaleType,
  mergeLocales,
  UniverSheetsCorePreset,
  UniverPresetSheetsCoreZhCN
} from './vendor/univer-sheets-bundle.mjs';
import { UniverCanvasBridge } from './univer-bridge.js?v=2.1.1';
import { AgentMotionReplayEngine } from './replay-engine.js?v=2.1.1';
import { ExcelVisualEffectsController } from './excel-visual-effects.js?v=2.1.1';
import { t, toggleLocale, applyI18nToDom } from './i18n.js?v=2.1.1';
import {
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

const APP_KIND = 'excel';
const DEFAULT_DOC_ID = 'fin-model-01';
const ACCEPT_EXT = '.xlsx,.xlsm';

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'studio-excel';
let currentDocId = params.get('doc') || DEFAULT_DOC_ID;
let branchId = params.get('branch') || 'main';

function getAppMeta() {
  const name = t('app.excel.name');
  return {
    icon: '📊',
    name,
    accept: ACCEPT_EXT,
    defaultDocId: DEFAULT_DOC_ID,
    defaultDisplayName: t('app.excel.defaultDoc'),
    exportLabel: t('app.excel.export'),
    dropHint: t('drop.sub.app', { accept: ACCEPT_EXT, app: name }),
    quickPrompts: [t('app.excel.prompt1'), t('app.excel.prompt2'), t('app.excel.prompt3')]
  };
}

applyI18nToDom(document);
document.title = t('site.title.app', { appName: t('app.excel.name') });

const shellEl = document.getElementById('excel-shell');
const canvasStageEl = document.getElementById('canvas-stage');
const wsDot = document.getElementById('ws-dot');
const wsStatus = document.getElementById('ws-status');
const docSelect = document.getElementById('doc-select');
const dropOverlay = document.getElementById('drop-overlay');
const dropSubHint = document.getElementById('drop-sub-hint');
const fileUploadInput = document.getElementById('file-upload-input');
const btnUpload = document.getElementById('btn-upload');
const btnExportDoc = document.getElementById('btn-export-doc');
const btnReplayLast = document.getElementById('btn-replay-last');
const btnFormulaTrace = document.getElementById('btn-formula-trace');
const btnToggleRight = document.getElementById('btn-toggle-right');
const assistantContextPill = document.getElementById('assistant-context-pill');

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
  appIcon: '📊'
});

dropSubHint.textContent = getAppMeta().dropHint;

// 1. Boot Univer Sheets in full-width host
const created = createUniver({
  locale: LocaleType.ZH_CN,
  locales: { [LocaleType.ZH_CN]: mergeLocales(UniverPresetSheetsCoreZhCN) },
  presets: [UniverSheetsCorePreset({ container: 'univer-app' })]
});
const univerAPI = created.univerAPI;
univerAPI.createWorkbook({
  id: currentDocId,
  name: t('excel.defaultWorkbookName'),
  sheetOrder: ['sheet-1'],
  sheets: {
    'sheet-1': {
      id: 'sheet-1',
      name: t('excel.defaultSheetName'),
      cellData: {
        0: { 0: { v: 'Region' }, 1: { v: 'Q3 Sales' }, 2: { v: 'Q4 Sales' }, 3: { v: 'QoQ Growth' } },
        1: { 0: { v: 'North' }, 1: { v: 1200 }, 2: { v: 1560 }, 3: { f: '=(C2-B2)/B2' } },
        2: { 0: { v: 'South' }, 1: { v: 980 }, 2: { v: 1120 }, 3: { f: '=(C3-B3)/B3' } }
      }
    }
  }
});

// 2. Replay & Multi-Cursor Engine + Excel Visual Effects (Region Highlights & Formula Trace)
let cursorCtrl = null;
let visualEffects = null;
const replayEngine = new AgentMotionReplayEngine({
  stageEl: canvasStageEl,
  pointerEl: document.getElementById('agent-ghost-pointer'),
  rippleEl: document.getElementById('agent-ripple'),
  replayBarEl: document.getElementById('replay-bar'),
  cursorsLayerEl: document.getElementById('agent-cursors-layer'),
  getWorkbookSnapshot: () => univerAPI.getActiveWorkbook()?.save() ?? null,
  getActiveSheetName: () => univerAPI.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
  onCursorsUpdated: (cursors, visible) => cursorCtrl?.render(cursors, visible),
  onVisualFrame: (frame) => {
    if (!visualEffects) return;
    if (!frame) visualEffects.clearAll();
    else visualEffects.applyReplayVisualFrame(frame);
  },
  appKind: APP_KIND
});

function switchSheetAndFocus(sheetName, anchor = 'A1') {
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  if (sheetName) {
    const targetSheet = wb.getSheetByName(sheetName);
    if (targetSheet && wb.getActiveSheet()?.getSheetId() !== targetSheet.getSheetId()) {
      wb.setActiveSheet(targetSheet);
    }
  }
  const activeSheet = wb.getActiveSheet();
  if (activeSheet && anchor) {
    try { activeSheet.getRange(anchor).activate(); } catch { /* ignore */ }
  }
  replayEngine.refreshCursorPositions();
  visualEffects?.refreshLayout();
}

visualEffects = new ExcelVisualEffectsController({
  stageEl: canvasStageEl,
  layerEl: document.getElementById('excel-visual-layer'),
  traceBarEl: document.getElementById('excel-trace-bar'),
  resolveRect: (frame) => replayEngine.resolveStageRect(frame),
  getActiveSheetName: () => univerAPI.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
  onSwitchSheet: (sheetName, a1) => switchSheetAndFocus(sheetName, a1)
});

function jumpToCursor(cursor) {
  if (!cursor) return;
  switchSheetAndFocus(cursor.sheetName, cursor.anchor);
}

// 3. WebSocket Bridge
const bridge = new UniverCanvasBridge({
  workspaceId,
  univerAPI,
  onStatusChange: (online, text) => {
    wsDot.classList.toggle('online', online);
    wsStatus.textContent = online
      ? t('topbar.sync.online')
      : text === 'Connecting...' ? t('topbar.sync.connecting') : t('topbar.sync.reconnecting');
  },
  onTrace: appendTrace,
  onCursorChange: (cursorEvt) => replayEngine.animateLivePointer(cursorEvt),
  onCursorsSync: (payload) => replayEngine.syncCursors(payload?.cursors ?? []),
  onSnapshotCommitted: async () => { await historyCtrl.refreshTimeline(); },
  onApprovalRequested: async () => { await chatCtrl.refreshApprovals(); },
  onVisualEffect: (evt) => {
    if (!evt || !visualEffects) return;
    if (evt.type === 'highlight' && Array.isArray(evt.regions)) {
      visualEffects.showHighlights(evt.regions);
    } else if (evt.type === 'formula_trace' && evt.trace) {
      visualEffects.showFormulaTrace(evt.trace);
    }
  }
});

// 4. Snapshot / Branch Loader
async function fetchSnapshotByCommitId(commitId) {
  if (!commitId) return null;
  const qs = new URLSearchParams({ workspaceId, commitId });
  const res = await fetch(`/api/git/snapshot?${qs}`);
  if (!res.ok) return null;
  const data = await res.json();
  return data.snapshotJson || null;
}

async function loadExcelWorkbookForBranch(docId = currentDocId, targetBranch = branchId) {
  try {
    const qs = new URLSearchParams({
      documentId: docId,
      workspaceId,
      branchId: targetBranch
    });
    const res = await fetch(`/api/excel/snapshot?${qs}`);
    if (!res.ok) return false;
    const data = await res.json();
    if (data?.snapshotJson) {
      await bridge.applySnapshotFlickerFree(data.snapshotJson);
      return true;
    }
  } catch (err) {
    appendTrace('excel.loadBranch.err', { error: err instanceof Error ? err.message : String(err) });
  }
  return false;
}

async function playRealSessionReplay({ title, beforeCommitId, steps }) {
  if (!Array.isArray(steps) || steps.length === 0) return;
  const wb = univerAPI.getActiveWorkbook();
  const finalSnapshot = wb ? JSON.stringify(wb.save()) : null;

  await replayEngine.play(steps, {
    title,
    onStart: async () => {
      if (beforeCommitId) {
        const beforeJson = await fetchSnapshotByCommitId(beforeCommitId);
        if (beforeJson) await bridge.applySnapshotFlickerFree(beforeJson);
      }
    },
    onStep: async (step) => {
      if (step.snapshotJson) {
        await bridge.applySnapshotFlickerFree(step.snapshotJson, { focusSheetName: step.sheetName || null });
        return;
      }
      if (step.commitId) {
        const snapJson = await fetchSnapshotByCommitId(step.commitId);
        if (snapJson) {
          await bridge.applySnapshotFlickerFree(snapJson, { focusSheetName: step.sheetName || null });
          return;
        }
      }
      if (step.sheetName) {
        const activeWb = univerAPI.getActiveWorkbook();
        const targetSheet = activeWb?.getSheetByName(step.sheetName);
        if (targetSheet) activeWb.setActiveSheet(targetSheet);
      }
    },
    onEnd: async () => {
      if (finalSnapshot) await bridge.applySnapshotFlickerFree(finalSnapshot);
    }
  });
}

// 5. Model Settings, Docked Tabs, History, Cursors, Skills, Chat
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
  setBranchId: (b) => { branchId = b; },
  timelineListEl: document.getElementById('timeline-list'),
  branchSelectEl: document.getElementById('branch-select'),
  btnNewBranchEl: document.getElementById('btn-new-branch'),
  btnSnapshotEl: document.getElementById('btn-snapshot'),
  btnDiffEl: document.getElementById('btn-diff'),
  diffPanelEl: document.getElementById('diff-panel'),
  getCurrentSnapshotJson: async () => {
    const wb = univerAPI.getActiveWorkbook();
    return wb ? JSON.stringify(wb.save()) : null;
  },
  onBranchSwitched: async (nextBranch) => {
    await loadExcelWorkbookForBranch(currentDocId, nextBranch);
  },
  onRestored: async () => {
    await loadExcelWorkbookForBranch(currentDocId, branchId);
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
  getActiveSheetName: () => univerAPI.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
  replayEngine,
  countBadgeEl: document.getElementById('cursor-count-badge'),
  listEl: document.getElementById('cursor-presence-list'),
  btnVisibilityEl: document.getElementById('btn-cursor-visibility'),
  btnDemoEl: document.getElementById('btn-cursor-demo'),
  btnClearEl: document.getElementById('btn-cursor-clear'),
  onJumpToCursor: jumpToCursor
});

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
  onAfterTurn: async () => { await historyCtrl.refreshTimeline(); },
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

// 6. Document Catalog, Import, Export (Fixed DTO: snapshotJson)
function updateAssistantContext() {
  const selectedOpt = docSelect.options[docSelect.selectedIndex];
  const docLabel = selectedOpt ? selectedOpt.textContent : currentDocId;
  assistantContextPill.textContent = t('chat.focus', { doc: docLabel });
  chatCtrl.renderQuickPrompts();
}

async function refreshDocumentCatalog() {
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

    for (const d of combined) {
      const opt = document.createElement('option');
      opt.value = d.documentId;
      const lockBadge = d.readOnlyLocked ? ` · ${t('topbar.readonly')}` : '';
      opt.textContent = `${d.displayName || d.documentId}${lockBadge}`;
      if (d.documentId === currentDocId) opt.selected = true;
      docSelect.appendChild(opt);
    }
    updateAssistantContext();
  } catch { /* ignore */ }
}

async function handleFileUpload(file) {
  const ext = '.' + (file.name.split('.').pop() || '').toLowerCase();
  const allowed = ACCEPT_EXT.split(',');
  if (!allowed.includes(ext)) {
    showToast(t('import.toast.badType', { app: t('app.excel.name'), accept: ACCEPT_EXT }), 'warn');
    return;
  }

  const startedAt = performance.now();
  btnUpload.disabled = true;
  setImportLoading({
    visible: true,
    fileName: file.name,
    fileSize: file.size,
    stage: t('import.stage.upload'),
    percent: 12
  });

  try {
    const form = new FormData();
    form.append('file', file);
    form.append('workspaceId', workspaceId);
    form.append('branchId', branchId);

    const { ok, payload } = await uploadFormWithProgress(
      '/api/workspace/documents/upload',
      form,
      (ratio) => {
        setImportLoading({
          visible: true,
          fileName: file.name,
          fileSize: file.size,
          stage: ratio < 0.99 ? t('import.stage.upload') : t('import.stage.saving'),
          percent: Math.min(68, Math.round(12 + ratio * 56))
        });
      }
    );

    if (!ok) {
      setImportLoading({ visible: false });
      showToast(payload.error || t('import.toast.failed'), 'error');
      return;
    }

    setImportLoading({
      visible: true,
      fileName: file.name,
      fileSize: file.size,
      stage: t('import.stage.render'),
      percent: 82
    });

    currentDocId = payload.document.documentId;
    if (payload.univerSnapshotJson) {
      await bridge.applySnapshotFlickerFree(payload.univerSnapshotJson);
    }
    await refreshDocumentCatalog();
    await historyCtrl.refreshTimeline();

    const elapsedSec = ((performance.now() - startedAt) / 1000).toFixed(2);
    setImportLoading({
      visible: true,
      fileName: file.name,
      fileSize: file.size,
      stage: t('import.stage.done', { sec: elapsedSec }),
      percent: 100,
      done: true
    });
    await new Promise((r) => setTimeout(r, 300));
    setImportLoading({ visible: false });
    showToast(t('import.toast.done', { name: file.name, sec: elapsedSec }), 'success');
  } catch (err) {
    setImportLoading({ visible: false });
    showToast(err instanceof Error ? err.message : t('import.toast.failed'), 'error');
  } finally {
    btnUpload.disabled = false;
  }
}

async function exportCurrentWorkbook() {
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  const res = await fetch('/api/excel/export', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      documentId: currentDocId,
      snapshotJson: JSON.stringify(wb.save()),
      message: t('excel.exportMessage', { docId: currentDocId })
    })
  });
  const payload = await res.json().catch(() => ({}));
  if (!res.ok) {
    showToast(payload.error || t('excel.exportFailed'), 'error');
    return;
  }
  showToast(t('excel.exportSuccess', { name: currentDocId }), 'success');
  if (payload.downloadUrl) {
    window.open(payload.downloadUrl, '_blank', 'noopener');
  }
}

// 7. Topbar & Global Event Listeners
document.getElementById('btn-lang-topbar')?.addEventListener('click', () => toggleLocale());

window.addEventListener('oas:locale-change', () => {
  const meta = getAppMeta();
  document.title = t('site.title.app', { appName: meta.name });
  dropSubHint.textContent = meta.dropHint;
  wsStatus.textContent = wsDot.classList.contains('online') ? t('topbar.sync.online') : t('topbar.sync.connecting');
  settingsCtrl.updateModelBadge();
  updateAssistantContext();
  chatCtrl.renderMessages();
  void historyCtrl.refreshTimeline();
  cursorCtrl.render(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  skillsCtrl.render();
});

btnToggleRight?.addEventListener('click', () => {
  const collapsed = shellEl.classList.toggle('right-collapsed');
  btnToggleRight.classList.toggle('active', !collapsed);
  setTimeout(() => window.dispatchEvent(new Event('resize')), 60);
});

btnFormulaTrace?.addEventListener('click', () => {
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  const activeSheetName = wb.getActiveSheet()?.getSheetName() || null;
  const debugRes = bridge.debugFormula({ sheet_name: activeSheetName });
  if (debugRes.visual_trace) {
    showToast(t('excel.trace.startedToast', { cell: `${debugRes.visual_trace.target_sheet}!${debugRes.visual_trace.target_a1}` }), 'warn');
    return;
  }
  // Fallback: trace first formula cell on active sheet
  const snap = wb.save();
  const sheetSnap = Object.values(snap.sheets ?? {}).find((s) => s.name === activeSheetName) ?? Object.values(snap.sheets ?? {})[0];
  let firstFormulaA1 = null;
  if (sheetSnap?.cellData) {
    outer: for (const [rk, rowObj] of Object.entries(sheetSnap.cellData)) {
      for (const [ck, cell] of Object.entries(rowObj ?? {})) {
        if (typeof cell?.f === 'string' && cell.f.trim().startsWith('=')) {
          let n = Number(ck) + 1;
          let letters = '';
          while (n > 0) {
            const rem = (n - 1) % 26;
            letters = String.fromCharCode(65 + rem) + letters;
            n = Math.floor((n - 1) / 26);
          }
          firstFormulaA1 = `${letters}${Number(rk) + 1}`;
          break outer;
        }
      }
    }
  }
  if (!firstFormulaA1) {
    showToast(t('excel.trace.noFormulaToast'), 'warn');
    return;
  }
  const traceRes = bridge.analyzeCrossSheetRefs({ sheet_name: sheetSnap.name, cell_a1: firstFormulaA1 });
  if (traceRes.focus_trace) {
    showToast(t('excel.trace.startedToast', { cell: `${sheetSnap.name}!${firstFormulaA1}` }), 'success');
  }
});

btnReplayLast?.addEventListener('click', () => {
  const session = chatCtrl.getLastReplaySession();
  if (session && session.steps.length > 0) {
    void playRealSessionReplay(session);
  } else {
    void replayEngine.play(replayEngine.buildDemoFrames(), { title: t('replay.demoTitle', { app: t('app.excel.name') }) });
  }
});

btnExportDoc?.addEventListener('click', () => void exportCurrentWorkbook());
btnUpload?.addEventListener('click', () => fileUploadInput.click());
fileUploadInput?.addEventListener('change', async () => {
  const file = fileUploadInput.files?.[0];
  if (file) {
    await handleFileUpload(file);
    fileUploadInput.value = '';
  }
});

docSelect?.addEventListener('change', async () => {
  const nextDocId = docSelect.value;
  if (!nextDocId || nextDocId === currentDocId) return;
  currentDocId = nextDocId;
  await loadExcelWorkbookForBranch(currentDocId, branchId);
  updateAssistantContext();
  await historyCtrl.refreshTimeline();
});

let dragDepth = 0;
canvasStageEl.addEventListener('dragenter', (e) => {
  if (e.dataTransfer?.types?.includes('Files')) {
    e.preventDefault();
    dragDepth++;
    dropOverlay.classList.add('visible');
  }
});
canvasStageEl.addEventListener('dragover', (e) => {
  if (e.dataTransfer?.types?.includes('Files')) e.preventDefault();
});
canvasStageEl.addEventListener('dragleave', () => {
  dragDepth = Math.max(0, dragDepth - 1);
  if (dragDepth === 0) dropOverlay.classList.remove('visible');
});
canvasStageEl.addEventListener('drop', async (e) => {
  e.preventDefault();
  dragDepth = 0;
  dropOverlay.classList.remove('visible');
  const file = e.dataTransfer?.files?.[0];
  if (file) await handleFileUpload(file);
});

window.addEventListener('resize', () => {
  replayEngine.refreshCursorPositions();
  visualEffects?.refreshLayout();
});

// Expose lightweight non-intrusive inspection handle for automated E2E verification
window.__excelWorkbench = {
  bridge,
  replayEngine,
  visualEffects,
  switchSheetAndFocus
};

// 8. Initial Boot Sequence
bridge.connect();
void chatCtrl.refreshApprovals();
void fetch('/api/workspace/active-kinds', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ workspaceId, documentKinds: [APP_KIND] })
}).catch(() => {});
void cursorCtrl.loadInitial();
cursorCtrl.render([], true);

(async () => {
  await refreshDocumentCatalog();
  const loaded = await loadExcelWorkbookForBranch(currentDocId, branchId);
  const graph = await historyCtrl.refreshTimeline();
  if (!loaded && (!graph || graph.commits.length === 0)) {
    await historyCtrl.saveManualCheckpoint('Initial workbook', true);
  }
})();
