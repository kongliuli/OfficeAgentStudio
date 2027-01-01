// src/Studio.Host/wwwroot/apps/excel/excel-app.js
// Standalone ExcelAgent (智办表格) zero-build native ES Module workbench
import {
  createUniver,
  LocaleType,
  mergeLocales,
  UniverSheetsCorePreset,
  UniverPresetSheetsCoreZhCN
} from '../../vendor/univer-sheets-bundle.mjs';
import { UniverCanvasBridge } from '../../univer-bridge.js?v=2.0.0';
import { AgentMotionReplayEngine } from '../../replay-engine.js?v=2.0.0';
import { renderLayerFsGitGraph } from '../../git-layer-graph.js?v=2.0.0';
import { SkillsPanelController } from '../../skills-panel.js?v=2.0.0';
import { t, getLocale, toggleLocale, applyI18nToDom } from '../../i18n.js?v=2.0.0';
import {
  escapeHtml,
  describeSemanticDiffOp,
  renderSafeMarkdown,
  loadModelConfig,
  createToastController,
  createImportOverlayController,
  uploadFormWithProgress,
  appendTraceEntry,
  bindSettingsModal,
  bindRightResizer,
  createInlineSkillsRail
} from '../workbench-shared.js?v=2.0.0';

const APP_KIND = 'excel';
const ACCEPTED_EXTS = ['.xlsx', '.xlsm'];
const DEFAULT_DOC_ID = 'fin-model-01';

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'studio-excel';
let currentDocId = params.get('doc') || DEFAULT_DOC_ID;
let branchId = params.get('branch') || 'main';

const selectedDiffCommits = [];
let chatHistory = [];
let lastReplaySession = null;
let isChatBusy = false;
let timelineSeq = 0;
let activeSkillName = null;
let followingCursorId = null;
let activeRailTab = 'ai';

// DOM Elements
const layoutEl = document.getElementById('studio-layout');
const wsLabel = document.getElementById('ws-label');
const wsDot = document.getElementById('ws-dot');
const wsStatus = document.getElementById('ws-status');
const docSelect = document.getElementById('doc-select');
const fileUploadInput = document.getElementById('file-upload-input');
const btnUpload = document.getElementById('btn-upload');
const btnExportDoc = document.getElementById('btn-export-doc');
const btnLangTopbar = document.getElementById('btn-lang-topbar');
const btnOpenSettings = document.getElementById('btn-open-settings');
const btnToggleRight = document.getElementById('btn-toggle-right');
const canvasStageEl = document.getElementById('canvas-stage');
const approvalBanner = document.getElementById('approval-banner');
const dropOverlay = document.getElementById('drop-overlay');
const dropSubHint = document.getElementById('drop-sub-hint');

// Right Context Rail Elements
const railTabs = [...document.querySelectorAll('[data-rail-tab]')];
const railPanels = [...document.querySelectorAll('[data-rail-panel]')];
const cursorCountBadge = document.getElementById('cursor-count-badge');
const cursorPanelCount = document.getElementById('cursor-panel-count');
const cursorPresenceList = document.getElementById('cursor-presence-list');
const btnCursorVisibility = document.getElementById('btn-cursor-visibility');
const btnCursorDemo = document.getElementById('btn-cursor-demo');
const btnCursorClear = document.getElementById('btn-cursor-clear');
const btnReplayLast = document.getElementById('btn-replay-last');

// Chat Elements
const assistantContextPill = document.getElementById('assistant-context-pill');
const btnModelBadge = document.getElementById('btn-model-badge');
const btnClearChat = document.getElementById('btn-clear-chat');
const approvalSection = document.getElementById('approval-section');
const approvalList = document.getElementById('approval-list');
const chatMessagesEl = document.getElementById('chat-messages');
const quickPromptsEl = document.getElementById('chat-quick-prompts');
const chatInputEl = document.getElementById('chat-input');
const btnSendChat = document.getElementById('btn-send-chat');

// Versions Elements
const branchSelect = document.getElementById('branch-select');
const btnNewBranch = document.getElementById('btn-new-branch');
const btnSnapshot = document.getElementById('btn-snapshot');
const btnDiff = document.getElementById('btn-diff');
const diffPanel = document.getElementById('diff-panel');
const timelineList = document.getElementById('timeline-list');

// Skills Elements
const btnOpenSkillsDrawer = document.getElementById('btn-open-skills-drawer');
const railSkillsList = document.getElementById('rail-skills-list');
const traceList = document.getElementById('trace-list');

// Controllers
applyI18nToDom(document);
document.title = t('excel.workspaceTitle');
wsLabel.textContent = workspaceId;
dropSubHint.textContent = t('drop.sub.app', { accept: ACCEPTED_EXTS.join(','), app: t('app.excel.name') });

const showToast = createToastController(document.getElementById('studio-toast'));
const setImportLoading = createImportOverlayController({
  iconChar: '📊',
  importTopBar: document.getElementById('import-top-bar'),
  importTopFill: document.getElementById('import-top-fill'),
  importLoadingOverlay: document.getElementById('import-loading-overlay'),
  importLoadingIcon: document.getElementById('import-loading-icon'),
  importLoadingTitle: document.getElementById('import-loading-title'),
  importLoadingMeta: document.getElementById('import-loading-meta'),
  importProgressFill: document.getElementById('import-progress-fill'),
  importStageText: document.getElementById('import-stage-text'),
  importPercentText: document.getElementById('import-percent-text')
});

const settingsModalCtrl = bindSettingsModal({
  modalEl: document.getElementById('settings-modal'),
  btnOpen: btnOpenSettings,
  btnModelBadge,
  btnClose: document.getElementById('btn-close-settings'),
  btnCancel: document.getElementById('btn-cancel-settings'),
  btnSave: document.getElementById('btn-save-settings'),
  cfgBaseUrl: document.getElementById('cfg-base-url'),
  cfgApiKey: document.getElementById('cfg-api-key'),
  cfgModel: document.getElementById('cfg-model'),
  cfgStatusMsg: document.getElementById('cfg-status-msg')
});

bindRightResizer(document.getElementById('resizer-right'));

function appendTrace(tag, detail) {
  appendTraceEntry(traceList, tag, detail);
}

// Rail Tab Switcher
function switchRailTab(tabId) {
  activeRailTab = tabId;
  for (const btn of railTabs) {
    const isActive = btn.dataset.railTab === tabId;
    btn.classList.toggle('active', isActive);
    btn.setAttribute('aria-selected', isActive ? 'true' : 'false');
  }
  for (const panel of railPanels) {
    const isActive = panel.dataset.railPanel === tabId;
    panel.classList.toggle('active', isActive);
    panel.hidden = !isActive;
  }
  if (tabId === 'versions') {
    refreshTimeline();
  } else if (tabId === 'cursors') {
    renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  } else if (tabId === 'skills') {
    inlineSkillsRail.refresh();
  }
}

for (const btn of railTabs) {
  btn.addEventListener('click', () => {
    if (layoutEl.classList.contains('right-collapsed')) {
      layoutEl.classList.remove('right-collapsed');
      btnToggleRight.classList.add('active');
    }
    switchRailTab(btn.dataset.railTab);
  });
}

// Boot Univer Spreadsheet Engine
const createdUniver = createUniver({
  locale: LocaleType.ZH_CN,
  locales: { [LocaleType.ZH_CN]: mergeLocales(UniverPresetSheetsCoreZhCN) },
  presets: [UniverSheetsCorePreset({ container: 'univer-app' })]
});
const univerAPI = createdUniver.univerAPI;
univerAPI.createWorkbook({
  id: currentDocId,
  name: t('excel.sampleWorkbook'),
  sheetOrder: ['sheet-1'],
  sheets: {
    'sheet-1': {
      id: 'sheet-1',
      name: t('excel.sampleSheet'),
      cellData: {
        0: { 0: { v: '区域' }, 1: { v: 'Q3 销售额' }, 2: { v: 'Q4 销售额' }, 3: { v: '环比增长' } },
        1: { 0: { v: '华北区' }, 1: { v: 1200 }, 2: { v: 1560 }, 3: { f: '=(C2-B2)/B2' } },
        2: { 0: { v: '华南区' }, 1: { v: 980 }, 2: { v: 1120 }, 3: { f: '=(C3-B3)/B3' } }
      }
    }
  }
});

// Skills Drawer & Inline Rail
function useSkillInChat(name) {
  activeSkillName = name || null;
  switchRailTab('ai');
  if (name && chatInputEl && !chatInputEl.value.trim().startsWith(`/${name}`)) {
    chatInputEl.value = `/${name} ${chatInputEl.value}`.trimStart();
    chatInputEl.focus();
    showToast(t('workbench.skills.activeHint', { name }), 'success');
  }
}

const skillsPanel = new SkillsPanelController({
  mountTarget: document.body,
  appKind: APP_KIND,
  getLocale,
  t,
  onSelectSkill: (name) => useSkillInChat(name)
});

if (chatInputEl && typeof skillsPanel.attachSlashAutocomplete === 'function') {
  skillsPanel.attachSlashAutocomplete(chatInputEl, {
    onSelectSkill: (name) => { activeSkillName = name || null; }
  });
}

const inlineSkillsRail = createInlineSkillsRail({
  listEl: railSkillsList,
  appKind: APP_KIND,
  skillsPanel,
  onUseSkill: (name) => useSkillInChat(name)
});

btnOpenSkillsDrawer?.addEventListener('click', () => skillsPanel.open());

// Multi-Cursor & Action Replay Engine
const replayEngine = new AgentMotionReplayEngine({
  stageEl: canvasStageEl,
  pointerEl: document.getElementById('agent-ghost-pointer'),
  rippleEl: document.getElementById('agent-ripple'),
  replayBarEl: document.getElementById('replay-bar'),
  cursorsLayerEl: document.getElementById('agent-cursors-layer'),
  getWorkbookSnapshot: () => univerAPI.getActiveWorkbook()?.save() ?? null,
  getActiveSheetName: () => univerAPI.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
  onCursorsUpdated: (cursors, overlayVisible) => renderCursorPresencePanel(cursors, overlayVisible),
  appKind: APP_KIND
});

function jumpToCursor(cursor) {
  if (!cursor) return;
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  if (cursor.sheetName) {
    const targetSheet = wb.getSheetByName(cursor.sheetName);
    if (targetSheet && wb.getActiveSheet()?.getSheetId() !== targetSheet.getSheetId()) {
      wb.setActiveSheet(targetSheet);
    }
  }
  const activeSheet = wb.getActiveSheet();
  if (activeSheet && cursor.anchor) {
    try { activeSheet.getRange(cursor.anchor).activate(); } catch { /* ignore */ }
  }
  replayEngine.refreshCursorPositions();
}

function renderCursorPresencePanel(cursors, overlayVisible = true) {
  const list = Array.isArray(cursors) ? cursors : [];
  if (cursorCountBadge) {
    cursorCountBadge.textContent = String(list.length);
    cursorCountBadge.classList.toggle('has-active', list.length > 0);
  }
  if (cursorPanelCount) cursorPanelCount.textContent = String(list.length);
  if (btnCursorVisibility) {
    btnCursorVisibility.textContent = overlayVisible ? t('cursors.hide') : t('cursors.show');
  }
  if (!cursorPresenceList) return;

  cursorPresenceList.innerHTML = '';
  if (list.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'cursor-empty';
    empty.textContent = t('cursors.empty');
    cursorPresenceList.appendChild(empty);
    return;
  }

  const activeSheet = univerAPI.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null;
  for (const c of list) {
    const isFollowing = followingCursorId === c.cursorId;
    const isOtherSheet = Boolean(c.sheetName && activeSheet && c.sheetName !== activeSheet);

    const card = document.createElement('div');
    card.className = `cursor-card${isFollowing ? ' is-following' : ''}`;
    card.style.setProperty('--cursor-color', c.color || '#4F46E5');
    card.addEventListener('click', () => jumpToCursor(c));

    const top = document.createElement('div');
    top.className = 'cursor-card-top';
    const nameWrap = document.createElement('div');
    nameWrap.className = 'cursor-card-name-wrap';
    const dot = document.createElement('span');
    dot.className = 'cursor-card-dot';
    const nameEl = document.createElement('span');
    nameEl.className = 'cursor-card-name';
    nameEl.textContent = c.agentName || c.cursorId;
    nameWrap.append(dot, nameEl);

    const phasePill = document.createElement('span');
    phasePill.className = 'cursor-phase-pill';
    phasePill.dataset.phase = c.phase || 'reading';
    phasePill.textContent = t(`cursors.phase.${c.phase || 'reading'}`);
    top.append(nameWrap, phasePill);

    const status = document.createElement('div');
    status.className = 'cursor-card-status';
    status.textContent = c.statusLabel || '';

    const foot = document.createElement('div');
    foot.className = 'cursor-card-foot';
    const anchor = document.createElement('span');
    anchor.className = `cursor-card-anchor${isOtherSheet ? ' is-other-sheet' : ''}`;
    const locText = c.sheetName ? `${c.sheetName}!${c.anchor}` : (c.anchor || 'A1');
    anchor.textContent = isOtherSheet ? `${locText} · ${t('cursors.otherSheet')}` : locText;

    const followBtn = document.createElement('button');
    followBtn.type = 'button';
    followBtn.className = `cursor-follow-btn${isFollowing ? ' active' : ''}`;
    followBtn.textContent = isFollowing ? t('cursors.following') : t('cursors.follow');
    followBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      followingCursorId = isFollowing ? null : c.cursorId;
      if (followingCursorId) jumpToCursor(c);
      renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    });

    foot.append(anchor, followBtn);
    card.append(top);
    if (status.textContent) card.append(status);
    card.append(foot);
    cursorPresenceList.appendChild(card);

    if (isFollowing) jumpToCursor(c);
  }
}

// Univer WebSocket Bridge (Excel-only callbacks)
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
  onSnapshotCommitted: async () => { await refreshTimeline(); },
  onApprovalRequested: async () => { await refreshApprovals(); }
});

// Snapshot & Replay Helpers
async function fetchSnapshotByCommitId(commitId) {
  if (!commitId) return null;
  const qs = new URLSearchParams({ workspaceId, commitId });
  const res = await fetch(`/api/git/snapshot?${qs}`);
  if (!res.ok) return null;
  const data = await res.json();
  return data.snapshotJson || null;
}

async function applyVisualPreviewSnapshot(snapshotJson, focusSheetName = null) {
  if (!snapshotJson) return;
  await bridge.applySnapshotFlickerFree(snapshotJson, { focusSheetName });
}

async function playRealSessionReplay({ title, beforeCommitId, steps }) {
  if (!Array.isArray(steps) || steps.length === 0) return;

  const wb = univerAPI.getActiveWorkbook();
  const finalExcelSnapshot = wb ? JSON.stringify(wb.save()) : null;
  const lastStepCommitId = [...steps].reverse().find((s) => s.commitId)?.commitId ?? null;

  await replayEngine.play(steps, {
    title,
    onStart: async () => {
      if (beforeCommitId) {
        const beforeJson = await fetchSnapshotByCommitId(beforeCommitId);
        if (beforeJson) await applyVisualPreviewSnapshot(beforeJson);
      }
    },
    onStep: async (step) => {
      if (step.snapshotJson) {
        await applyVisualPreviewSnapshot(step.snapshotJson, step.sheetName || null);
        return;
      }
      if (step.commitId) {
        const snapJson = await fetchSnapshotByCommitId(step.commitId);
        if (snapJson) {
          await applyVisualPreviewSnapshot(snapJson, step.sheetName || null);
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
      if (finalExcelSnapshot) {
        await applyVisualPreviewSnapshot(finalExcelSnapshot);
      } else if (lastStepCommitId) {
        const endJson = await fetchSnapshotByCommitId(lastStepCommitId);
        if (endJson) await applyVisualPreviewSnapshot(endJson);
      }
    }
  });
}

// Chat & Approvals
function getQuickPrompts() {
  return [t('app.excel.prompt1'), t('app.excel.prompt2'), t('app.excel.prompt3')];
}

function updateAssistantContext() {
  const selectedOpt = docSelect.options[docSelect.selectedIndex];
  const docLabel = selectedOpt ? selectedOpt.textContent : currentDocId;
  assistantContextPill.textContent = t('chat.focus', { doc: docLabel });
  renderQuickPrompts();
}

function renderQuickPrompts() {
  quickPromptsEl.innerHTML = '';
  if (chatHistory.length > 0) return;
  for (const text of getQuickPrompts()) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'quick-chip';
    btn.textContent = text;
    btn.addEventListener('click', () => {
      chatInputEl.value = text;
      sendChatMessage();
    });
    quickPromptsEl.appendChild(btn);
  }
}

function renderChatMessages() {
  chatMessagesEl.innerHTML = '';
  if (chatHistory.length === 0) {
    const welcome = document.createElement('div');
    welcome.className = 'chat-welcome';
    welcome.innerHTML = `
      <div class="chat-welcome-icon">📊</div>
      <div class="chat-welcome-title">${escapeHtml(t('chat.welcomeTitle', { app: t('app.excel.name') }))}</div>
      <div class="chat-welcome-sub">${escapeHtml(t('chat.welcomeSub'))}</div>
    `;
    const demoBtn = document.createElement('button');
    demoBtn.type = 'button';
    demoBtn.className = 'chat-replay-btn';
    demoBtn.textContent = t('replay.demoBtn');
    demoBtn.addEventListener('click', () => {
      replayEngine.play(replayEngine.buildDemoFrames(), {
        title: t('replay.demoTitle', { app: t('app.excel.name') })
      });
    });
    welcome.appendChild(demoBtn);
    chatMessagesEl.appendChild(welcome);
    renderQuickPrompts();
    return;
  }

  quickPromptsEl.innerHTML = '';
  for (const msg of chatHistory) {
    const row = document.createElement('div');
    row.className = `chat-msg ${msg.role}`;

    if (msg.role === 'assistant' && Array.isArray(msg.steps) && msg.steps.length > 0) {
      const stepsWrap = document.createElement('div');
      stepsWrap.className = 'chat-steps';
      for (const s of msg.steps) {
        const chip = document.createElement('span');
        chip.className = `step-chip ${s.status || 'done'}`;
        const icon = s.status === 'error' ? '!' : s.status === 'pending_approval' ? '⏳' : '✓';
        chip.textContent = `${icon} ${s.friendlyLabel || t('chat.stepDone')}`;
        stepsWrap.appendChild(chip);
      }
      row.appendChild(stepsWrap);
    }

    const bubble = document.createElement('div');
    bubble.className = `chat-bubble${msg.isError ? ' is-error' : ''}`;
    if (msg.role === 'assistant' && !msg.isError) {
      bubble.innerHTML = renderSafeMarkdown(msg.content);
    } else {
      bubble.textContent = msg.content;
    }
    row.appendChild(bubble);

    if (msg.role === 'assistant' && Array.isArray(msg.steps) && msg.steps.length > 0) {
      const replayBtn = document.createElement('button');
      replayBtn.type = 'button';
      replayBtn.className = 'chat-replay-btn';
      replayBtn.textContent = t('replay.sessionBtn', { count: msg.steps.length });
      replayBtn.addEventListener('click', () => {
        playRealSessionReplay({
          title: msg.replayTitle || t('replay.sessionTitle'),
          beforeCommitId: msg.beforeCommitId || null,
          steps: msg.steps
        });
      });
      row.appendChild(replayBtn);
    }

    if (msg.pendingApproval && !msg.approvalResolved) {
      const card = document.createElement('div');
      card.className = 'inline-confirm-card';

      const title = document.createElement('div');
      title.className = 'inline-confirm-title';
      title.textContent = t('chat.needConfirm');

      const desc = document.createElement('div');
      desc.textContent = msg.pendingApproval.summary;

      const actions = document.createElement('div');
      actions.className = 'inline-confirm-actions';

      const btnOk = document.createElement('button');
      btnOk.type = 'button';
      btnOk.className = 'btn-rev-accept';
      btnOk.textContent = t('chat.allow');
      btnOk.addEventListener('click', () => handleInlineApproval(msg, true));

      const btnNo = document.createElement('button');
      btnNo.type = 'button';
      btnNo.className = 'btn-rev-reject';
      btnNo.textContent = t('common.cancel');
      btnNo.addEventListener('click', () => handleInlineApproval(msg, false));

      actions.append(btnOk, btnNo);
      card.append(title, desc, actions);
      row.appendChild(card);
    }

    chatMessagesEl.appendChild(row);
  }
  chatMessagesEl.scrollTop = chatMessagesEl.scrollHeight;
}

async function decideApproval(approvalId, approve) {
  await fetch(`/api/approvals/${encodeURIComponent(approvalId)}/decide`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ approve, note: approve ? 'Approved in ExcelAgent' : 'Cancelled in ExcelAgent' })
  });
  await refreshApprovals();
}

async function refreshApprovals() {
  try {
    const qs = new URLSearchParams({ workspaceId, status: 'pending' });
    const res = await fetch(`/api/approvals?${qs}`);
    if (!res.ok) return;
    const data = await res.json();
    const tickets = data.tickets ?? [];

    if (tickets.length === 0) {
      approvalSection.classList.remove('visible');
      approvalList.innerHTML = '';
      approvalBanner.classList.remove('visible');
      approvalBanner.innerHTML = '';
      return;
    }

    const top = tickets[0];
    approvalBanner.classList.add('visible');
    approvalBanner.innerHTML = `
      <div><strong>${escapeHtml(t('chat.needConfirmCount', { count: tickets.length }))}</strong>: ${escapeHtml(top.summary)}</div>
      <div class="approval-banner-actions">
        <button class="btn-rev-accept" data-banner-apr="yes" type="button">${escapeHtml(t('chat.allow'))}</button>
        <button class="btn-rev-reject" data-banner-apr="no" type="button">${escapeHtml(t('common.cancel'))}</button>
      </div>
    `;
    approvalBanner.querySelector('[data-banner-apr="yes"]').addEventListener('click', () => decideApproval(top.approvalId, true));
    approvalBanner.querySelector('[data-banner-apr="no"]').addEventListener('click', () => decideApproval(top.approvalId, false));

    approvalSection.classList.add('visible');
    approvalList.innerHTML = '';
    for (const ticket of tickets) {
      const card = document.createElement('div');
      card.className = 'approval-card';
      card.innerHTML = `
        <div>${escapeHtml(ticket.summary)}</div>
        <div class="approval-actions">
          <button class="btn-rev-accept" data-apr="yes" type="button">${escapeHtml(t('chat.allow'))}</button>
          <button class="btn-rev-reject" data-apr="no" type="button">${escapeHtml(t('common.cancel'))}</button>
        </div>
      `;
      card.querySelector('[data-apr="yes"]').addEventListener('click', () => decideApproval(ticket.approvalId, true));
      card.querySelector('[data-apr="no"]').addEventListener('click', () => decideApproval(ticket.approvalId, false));
      approvalList.appendChild(card);
    }
  } catch (err) {
    appendTrace('approval.err', { error: err instanceof Error ? err.message : String(err) });
  }
}

async function handleInlineApproval(msg, approve) {
  if (!msg.pendingApproval || isChatBusy) return;
  const pending = msg.pendingApproval;
  msg.approvalResolved = true;
  renderChatMessages();

  await decideApproval(pending.approvalId, approve);
  if (!approve) {
    chatHistory.push({ role: 'assistant', content: t('chat.cancelled') });
    renderChatMessages();
    return;
  }

  isChatBusy = true;
  btnSendChat.disabled = true;
  chatHistory.push({ role: 'assistant', content: t('chat.executingApproved') });
  const placeholderIdx = chatHistory.length - 1;
  renderChatMessages();

  try {
    const res = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        branchId,
        documentId: currentDocId,
        activeKinds: [APP_KIND],
        locale: getLocale(),
        messages: [],
        modelConfig: loadModelConfig(),
        resumeApprovalId: pending.approvalId,
        resumeToolName: pending.toolName,
        resumeArgumentsJson: pending.argumentsJson
      })
    });
    const data = await res.json();
    if (!res.ok) {
      chatHistory[placeholderIdx] = { role: 'assistant', content: data.error || t('workbench.chat.failed'), isError: true };
    } else {
      chatHistory[placeholderIdx] = { role: 'assistant', content: data.reply || t('workbench.chat.done'), steps: data.steps ?? [] };
      await refreshTimeline();
      await refreshApprovals();
      if (data.steps?.length) replayEngine.play(data.steps, { title: t('workbench.chat.approvalDoneReplay') });
    }
  } catch (err) {
    chatHistory[placeholderIdx] = {
      role: 'assistant',
      content: t('workbench.chat.execErr', { err: err instanceof Error ? err.message : String(err) }),
      isError: true
    };
  } finally {
    isChatBusy = false;
    btnSendChat.disabled = false;
    renderChatMessages();
  }
}

async function sendChatMessage() {
  if (isChatBusy) return;
  const text = chatInputEl.value.trim();
  if (!text) return;

  const cfg = loadModelConfig();
  if (!cfg.baseUrl || !cfg.model) {
    settingsModalCtrl.open(t('chat.noModelHint'));
    return;
  }

  chatInputEl.value = '';
  chatHistory.push({ role: 'user', content: text });
  chatHistory.push({ role: 'assistant', content: t('chat.thinking') });
  const thinkingIdx = chatHistory.length - 1;
  isChatBusy = true;
  btnSendChat.disabled = true;
  renderChatMessages();

  const wireMessages = chatHistory
    .slice(0, thinkingIdx)
    .filter((m) => !m.isError)
    .map((m) => ({ role: m.role, content: m.content }));

  try {
    const requestedSkill = activeSkillName;
    activeSkillName = null;
    const res = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        branchId,
        documentId: currentDocId,
        activeKinds: [APP_KIND],
        activeSkill: requestedSkill,
        locale: getLocale(),
        messages: wireMessages,
        modelConfig: cfg
      })
    });
    const data = await res.json();
    if (!res.ok) {
      chatHistory[thinkingIdx] = {
        role: 'assistant',
        content: data.error || t('workbench.chat.failed'),
        isError: true
      };
    } else {
      const steps = data.steps ?? [];
      const beforeCommitId = data.beforeCommitId ?? null;
      const snippet = `${text.slice(0, 18)}${text.length > 18 ? '…' : ''}`;
      const replayTitle = t('workbench.chat.replayPrefix', { text: snippet });
      if (steps.length > 0) {
        lastReplaySession = { title: replayTitle, beforeCommitId, steps };
      }
      chatHistory[thinkingIdx] = {
        role: 'assistant',
        content: data.reply || t('workbench.chat.done'),
        steps,
        beforeCommitId,
        replayTitle,
        pendingApproval: data.pendingApproval ?? null
      };
      await refreshTimeline();
      await refreshApprovals();
    }
  } catch (err) {
    chatHistory[thinkingIdx] = {
      role: 'assistant',
      content: t('workbench.chat.netErr', { err: err instanceof Error ? err.message : String(err) }),
      isError: true
    };
  } finally {
    isChatBusy = false;
    btnSendChat.disabled = false;
    renderChatMessages();
  }
}

// LayerFS Version Graph
async function refreshTimeline() {
  const mySeq = ++timelineSeq;
  const qs = new URLSearchParams({ workspaceId, documentId: currentDocId, limit: '60' });
  const res = await fetch(`/api/git/graph?${qs}`);
  if (!res.ok || mySeq !== timelineSeq) return null;
  const graph = await res.json();
  if (mySeq !== timelineSeq) return null;

  const branches = graph.branches ?? [];
  const branchIds = branches.length > 0 ? branches.map((b) => b.branchId) : [branchId];
  if (!branchIds.includes(branchId)) branchIds.unshift(branchId);
  branchSelect.innerHTML = branchIds
    .map((b) => `<option value="${escapeHtml(b)}"${b === branchId ? ' selected' : ''}>${escapeHtml(b === 'main' ? t('history.mainBranch') : b)}</option>`)
    .join('');

  selectedDiffCommits.length = 0;
  btnDiff.disabled = true;

  renderLayerFsGitGraph({
    container: timelineList,
    graph,
    activeBranchId: branchId,
    selectedDiffCommits,
    onSelectionChange: (count) => { btnDiff.disabled = count !== 2; },
    onRestore: async (commit, titleLabel, timeLabel) => {
      if (!window.confirm(t('history.confirmRestore', { title: titleLabel, time: timeLabel }))) return;
      const rbRes = await fetch('/api/git/rollback', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ workspaceId, branchId, targetCommitId: commit.commitId })
      });
      appendTrace('layer.restore', { ok: rbRes.ok });
      await refreshTimeline();
    },
    onForkFromCommit: async (commit) => {
      const name = window.prompt(t('history.promptFork'));
      if (!name || !name.trim()) return;
      const brRes = await fetch('/api/git/branch', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ workspaceId, newBranchId: name.trim(), fromCommitId: commit.commitId })
      });
      if (brRes.ok) {
        branchId = name.trim();
        await refreshTimeline();
      } else {
        const err = await brRes.json();
        showToast(err.error || t('workbench.branch.failed'), 'error');
      }
    },
    onReplayCommit: async (commit, titleLabel) => {
      const frames = [];
      if (commit.parentCommitId) {
        const qsDiff = new URLSearchParams({
          workspaceId,
          baseCommitId: commit.parentCommitId,
          targetCommitId: commit.commitId
        });
        const dRes = await fetch(`/api/git/diff?${qsDiff}`);
        if (dRes.ok) {
          const d = await dRes.json();
          for (const op of (d.ops ?? []).slice(0, 8)) {
            const desc = describeSemanticDiffOp(op);
            const opWord = op.op === 'add' ? t('history.diffAdd') : op.op === 'remove' ? t('history.diffRemove') : t('history.diffReplace');
            frames.push({
              friendlyLabel: `${opWord} ${desc.target}`,
              phase: 'executing',
              targetAnchor: desc.anchor || 'A1'
            });
          }
        }
      }
      const toPlay = frames.length > 0 ? frames : replayEngine.buildDemoFrames();
      await replayEngine.play(toPlay, { title: t('replay.commitTitle', { title: titleLabel }) });
    }
  });

  return graph;
}

async function runCommitDiff() {
  if (selectedDiffCommits.length !== 2) return;
  const [c1, c2] = selectedDiffCommits;
  const qs = new URLSearchParams({ workspaceId, baseCommitId: c2, targetCommitId: c1 });
  const res = await fetch(`/api/git/diff?${qs}`);
  if (!res.ok) return;
  const diff = await res.json();

  diffPanel.classList.add('visible');
  if (!diff.ops || diff.ops.length === 0) {
    diffPanel.innerHTML = `<div class="drawer-sub">${escapeHtml(t('workbench.diff.none'))}</div>`;
    return;
  }

  const rows = diff.ops.slice(0, 30).map((op) => {
    const desc = describeSemanticDiffOp(op);
    const cls = op.op === 'add' ? 'diff-add' : op.op === 'remove' ? 'diff-remove' : 'diff-replace';
    const opLabel = op.op === 'add' ? t('history.diffAdd') : op.op === 'remove' ? t('history.diffRemove') : t('history.diffReplace');
    const valStr = op.value === undefined ? '' : typeof op.value === 'object' ? JSON.stringify(op.value) : String(op.value);
    return `
      <div class="diff-item">
        <div><span class="diff-badge ${cls}">${escapeHtml(opLabel)}</span><strong>${escapeHtml(desc.target)}</strong></div>
        ${valStr ? `<div class="diff-val">${escapeHtml(valStr.slice(0, 140))}</div>` : ''}
      </div>
    `;
  }).join('');

  diffPanel.innerHTML = `
    <div class="diff-panel-head">
      <strong>${escapeHtml(t('history.diffTitle', { count: diff.changeCount }))}</strong>
      <button id="btn-close-diff" class="icon-close" type="button">✕</button>
    </div>
    ${rows}
  `;
  diffPanel.querySelector('#btn-close-diff')?.addEventListener('click', () => diffPanel.classList.remove('visible'));
}

async function saveManualCheckpoint(message, forceKeyframe = true) {
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  const res = await fetch('/api/git/checkpoint', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      workspaceId,
      branchId,
      documentId: currentDocId,
      snapshotJson: JSON.stringify(wb.save()),
      message,
      forceKeyframe
    })
  });
  if (res.ok) await refreshTimeline();
}

// Document Catalog, Import & Export
async function syncActiveKind() {
  try {
    await fetch('/api/workspace/active-kinds', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, documentKinds: [APP_KIND] })
    });
  } catch { /* ignore */ }
}

async function refreshDocumentCatalog() {
  try {
    const res = await fetch('/api/workspace/documents');
    if (!res.ok) return;
    const data = await res.json();
    const excelDocs = (data.documents ?? []).filter((d) => d.kind === APP_KIND);

    docSelect.innerHTML = '';
    const seen = new Set();
    const combined = [];
    for (const d of [
      ...excelDocs,
      {
        documentId: currentDocId,
        kind: APP_KIND,
        displayName: currentDocId === DEFAULT_DOC_ID ? t('app.excel.defaultDoc') : currentDocId
      }
    ]) {
      if (seen.has(d.documentId)) continue;
      seen.add(d.documentId);
      combined.push(d);
    }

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
  if (!ACCEPTED_EXTS.includes(ext)) {
    showToast(t('import.toast.badType', { app: t('app.excel.name'), accept: ACCEPTED_EXTS.join(',') }), 'warn');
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
        const pct = Math.min(68, Math.round(12 + ratio * 56));
        setImportLoading({
          visible: true,
          fileName: file.name,
          fileSize: file.size,
          stage: ratio < 0.99 ? t('import.stage.upload') : t('import.stage.saving'),
          percent: pct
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
      percent: 84
    });

    currentDocId = payload.document.documentId;
    if (payload.univerSnapshotJson) {
      await bridge.applySnapshotFlickerFree(payload.univerSnapshotJson);
    }

    await refreshDocumentCatalog();
    await refreshTimeline();

    const elapsedSec = ((performance.now() - startedAt) / 1000).toFixed(2);
    setImportLoading({
      visible: true,
      fileName: file.name,
      fileSize: file.size,
      stage: t('import.stage.done', { sec: elapsedSec }),
      percent: 100,
      done: true
    });
    await new Promise((r) => setTimeout(r, 320));
    setImportLoading({ visible: false });
    showToast(t('import.toast.done', { name: file.name, sec: elapsedSec }), 'success');
  } catch (err) {
    setImportLoading({ visible: false });
    showToast(err instanceof Error ? err.message : t('import.toast.failed'), 'error');
  } finally {
    btnUpload.disabled = false;
  }
}

async function exportCurrentDocument() {
  const wb = univerAPI.getActiveWorkbook();
  if (!wb) return;
  const res = await fetch('/api/excel/export', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      documentId: currentDocId,
      snapshotJson: JSON.stringify(wb.save()),
      message: `Export Excel ${currentDocId}`
    })
  });
  const payload = await res.json();
  if (!res.ok) {
    showToast(payload.error || t('workbench.export.failed'), 'error');
    return;
  }
  showToast(t('workbench.export.started', { name: `${currentDocId}.xlsx` }), 'success');
  window.open(payload.downloadUrl, '_blank', 'noopener');
}

async function loadInitialCursors() {
  try {
    const res = await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`);
    if (!res.ok) return;
    const data = await res.json();
    replayEngine.syncCursors(data?.cursors ?? []);
  } catch { /* ignore */ }
}

// Event Bindings (strict CSP: zero inline handlers)
btnLangTopbar?.addEventListener('click', () => toggleLocale());

window.addEventListener('oas:locale-change', () => {
  document.title = t('excel.workspaceTitle');
  dropSubHint.textContent = t('drop.sub.app', { accept: ACCEPTED_EXTS.join(','), app: t('app.excel.name') });
  wsStatus.textContent = wsDot.classList.contains('online') ? t('topbar.sync.online') : t('topbar.sync.connecting');
  settingsModalCtrl.updateBadge();
  updateAssistantContext();
  renderChatMessages();
  refreshTimeline();
  renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  inlineSkillsRail.render();
});

btnToggleRight.addEventListener('click', () => {
  const collapsed = layoutEl.classList.toggle('right-collapsed');
  btnToggleRight.classList.toggle('active', !collapsed);
  setTimeout(() => window.dispatchEvent(new Event('resize')), 60);
});

btnReplayLast.addEventListener('click', () => {
  if (lastReplaySession && lastReplaySession.steps.length > 0) {
    playRealSessionReplay(lastReplaySession);
  } else {
    replayEngine.play(replayEngine.buildDemoFrames(), {
      title: t('replay.demoTitle', { app: t('app.excel.name') })
    });
  }
});

btnCursorVisibility?.addEventListener('click', () => {
  replayEngine.setOverlayVisible(!replayEngine.overlayVisible);
});

btnCursorClear?.addEventListener('click', async () => {
  followingCursorId = null;
  replayEngine.clearAllCursors();
  try {
    await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`, { method: 'DELETE' });
  } catch { /* ignore */ }
});

btnCursorDemo?.addEventListener('click', () => {
  replayEngine.setOverlayVisible(true);
  replayEngine.playMultiCursorDemo(async (round) => {
    await fetch('/api/canvas/cursors', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        cursors: round.map((c) => ({
          cursorId: c.cursorId,
          documentId: currentDocId,
          agentName: c.agentName,
          color: c.color,
          sheetName: c.sheetName,
          anchor: c.anchor,
          phase: c.phase,
          statusLabel: c.statusLabel,
          ttlMs: 18000
        }))
      })
    });
  });
});

window.addEventListener('resize', () => replayEngine.refreshCursorPositions());

btnSendChat.addEventListener('click', sendChatMessage);
chatInputEl.addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && !e.shiftKey) {
    e.preventDefault();
    sendChatMessage();
  }
});
btnClearChat.addEventListener('click', () => {
  chatHistory = [];
  renderChatMessages();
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

branchSelect.addEventListener('change', async () => {
  branchId = branchSelect.value || 'main';
  await refreshTimeline();
});

btnNewBranch.addEventListener('click', async () => {
  const name = window.prompt(t('history.promptNewBranch'));
  if (!name || !name.trim()) return;
  const res = await fetch('/api/git/branch', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ workspaceId, newBranchId: name.trim(), sourceBranchId: branchId })
  });
  if (res.ok) {
    branchId = name.trim();
    await refreshTimeline();
  } else {
    const payload = await res.json();
    showToast(payload.error || t('workbench.branch.failed'), 'error');
  }
});

btnSnapshot.addEventListener('click', () => {
  const note = window.prompt(t('history.promptCheckpoint'), t('history.defaultCheckpoint'));
  if (note === null) return;
  saveManualCheckpoint(note.trim() || t('history.manualLayer'), true);
});
btnDiff.addEventListener('click', () => runCommitDiff());
btnExportDoc.addEventListener('click', () => exportCurrentDocument());
btnUpload.addEventListener('click', () => fileUploadInput.click());
fileUploadInput.addEventListener('change', async () => {
  const file = fileUploadInput.files?.[0];
  if (file) {
    await handleFileUpload(file);
    fileUploadInput.value = '';
  }
});

docSelect.addEventListener('change', async () => {
  const nextDocId = docSelect.value;
  if (!nextDocId || nextDocId === currentDocId) return;
  currentDocId = nextDocId;
  try {
    const res = await fetch(`/api/excel/snapshot?documentId=${encodeURIComponent(currentDocId)}`);
    if (res.ok) {
      const data = await res.json();
      await bridge.applySnapshotFlickerFree(data.snapshotJson);
    }
  } catch { /* ignore */ }
  updateAssistantContext();
  await refreshTimeline();
});

// Boot Sequence
renderChatMessages();
renderCursorPresencePanel([], true);
bridge.connect();
refreshApprovals();
syncActiveKind();
loadInitialCursors();

(async () => {
  await refreshDocumentCatalog();
  const graph = await refreshTimeline();
  if (!graph || graph.commits.length === 0) {
    await saveManualCheckpoint('Initial workbook', true);
  }
})();
