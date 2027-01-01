// src/Studio.Host/wwwroot/apps/word/word-app.js
// Standalone WordAgent (智办文档) 3-column zero-build native ES Module workbench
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

const APP_KIND = 'word';
const ACCEPTED_EXTS = ['.docx'];
const DEFAULT_DOC_ID = 'report-q4-01';

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'studio-word';
let currentDocId = params.get('doc') || DEFAULT_DOC_ID;
let branchId = params.get('branch') || 'main';

const selectedDiffCommits = [];
let projection = null;
let viewMode = 'revisions'; // 'revisions' | 'final' | 'original'
let selectedBlockId = null;
let chatHistory = [];
let lastReplaySession = null;
let isChatBusy = false;
let timelineSeq = 0;
let activeSkillName = null;
let followingCursorId = null;

// Lightweight Word-only WebSocket Sync Client (zero Excel/Univer dependency)
class WordSyncClient {
  constructor({ workspaceId: wsId, onStatusChange, onTrace, onWordProjection, onCursorsSync, onApprovalRequested }) {
    this.workspaceId = wsId;
    this.onStatusChange = onStatusChange ?? (() => {});
    this.onTrace = onTrace ?? (() => {});
    this.onWordProjection = onWordProjection ?? (() => {});
    this.onCursorsSync = onCursorsSync ?? (() => {});
    this.onApprovalRequested = onApprovalRequested ?? (() => {});
    this.ws = null;
    this.reconnectTimer = null;
    this.reconnectDelayMs = 1000;
    this.closedManually = false;
  }

  connect() {
    this.closedManually = false;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    if (this.ws) {
      const stale = this.ws;
      this.ws = null;
      try { stale.close(); } catch { /* ignore */ }
    }

    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const url = `${protocol}//${location.host}/ws/canvas/${encodeURIComponent(this.workspaceId)}`;
    this.onStatusChange(false, 'Connecting...');
    const socket = new WebSocket(url);
    this.ws = socket;

    socket.addEventListener('open', () => {
      if (this.ws !== socket) return;
      this.reconnectDelayMs = 1000;
      this.onStatusChange(true, 'Connected');
      this.onTrace('ws.open', { url });
    });

    socket.addEventListener('message', async (event) => {
      if (this.ws !== socket) return;
      let msg;
      try { msg = JSON.parse(event.data); } catch { return; }
      const { method, params: msgParams } = msg || {};
      if (method === 'word_render_projection') {
        await Promise.resolve(this.onWordProjection(msgParams ?? {}));
      } else if (method === 'canvas_cursors_sync') {
        await Promise.resolve(this.onCursorsSync(msgParams ?? {}));
      } else if (method === 'approval_requested') {
        await Promise.resolve(this.onApprovalRequested(msgParams ?? {}));
      }
    });

    socket.addEventListener('close', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Reconnecting...');
      if (!this.closedManually) {
        const delay = this.reconnectDelayMs + Math.floor(Math.random() * 250);
        this.reconnectDelayMs = Math.min(this.reconnectDelayMs * 2, 10000);
        this.reconnectTimer = setTimeout(() => {
          this.reconnectTimer = null;
          this.connect();
        }, delay);
      }
    });

    socket.addEventListener('error', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Socket Error');
    });
  }
}

// DOM Elements
const layoutEl = document.getElementById('studio-layout');
const btnToggleOutline = document.getElementById('btn-toggle-outline');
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

// Outline & Paper Elements
const outlineStats = document.getElementById('outline-stats');
const outlineList = document.getElementById('outline-list');
const canvasStageEl = document.getElementById('canvas-stage');
const approvalBanner = document.getElementById('approval-banner');
const dropOverlay = document.getElementById('drop-overlay');
const dropSubHint = document.getElementById('drop-sub-hint');
const viewModeButtons = [...document.querySelectorAll('[data-view-mode]')];
const selectedBlockPill = document.getElementById('selected-block-pill');
const bulkRevActions = document.getElementById('bulk-rev-actions');
const btnAcceptAll = document.getElementById('btn-accept-all');
const btnRejectAll = document.getElementById('btn-reject-all');
const paperSheetEl = document.getElementById('word-paper-sheet');

// Right Context Rail Elements
const railTabs = [...document.querySelectorAll('[data-rail-tab]')];
const railPanels = [...document.querySelectorAll('[data-rail-panel]')];
const reviewCountBadge = document.getElementById('review-count-badge');
const cursorCountBadge = document.getElementById('cursor-count-badge');
const cursorPanelCount = document.getElementById('cursor-panel-count');
const cursorPresenceList = document.getElementById('cursor-presence-list');
const btnCursorVisibility = document.getElementById('btn-cursor-visibility');
const btnCursorDemo = document.getElementById('btn-cursor-demo');
const btnCursorClear = document.getElementById('btn-cursor-clear');
const btnReplayLast = document.getElementById('btn-replay-last');

// Review Tab Elements
const revSectionTitle = document.getElementById('rev-section-title');
const revisionsListEl = document.getElementById('revisions-list');
const commentSectionTitle = document.getElementById('comment-section-title');
const commentsListEl = document.getElementById('comments-list');
const commentTargetBadge = document.getElementById('comment-target-badge');
const commentInputEl = document.getElementById('comment-input');
const btnAddComment = document.getElementById('btn-add-comment');
const proposeFindInput = document.getElementById('propose-find-input');
const proposeReplaceInput = document.getElementById('propose-replace-input');
const btnProposeEdit = document.getElementById('btn-propose-edit');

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
const btnDiff = document.getElementById('btn-diff');
const diffPanel = document.getElementById('diff-panel');
const timelineList = document.getElementById('timeline-list');

// Skills Elements
const btnOpenSkillsDrawer = document.getElementById('btn-open-skills-drawer');
const railSkillsList = document.getElementById('rail-skills-list');
const traceList = document.getElementById('trace-list');

// Boot i18n & Shared Controllers
applyI18nToDom(document);
document.title = t('word.workspaceTitle');
wsLabel.textContent = workspaceId;
dropSubHint.textContent = t('drop.sub.app', { accept: ACCEPTED_EXTS.join(','), app: t('app.word.name') });

const showToast = createToastController(document.getElementById('studio-toast'));
const setImportLoading = createImportOverlayController({
  iconChar: '📝',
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

// Right Rail Tab Switching
function switchRailTab(tabId) {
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

// Skills Panel & Inline Rail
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
  onCursorsUpdated: (cursors, overlayVisible) => renderCursorPresencePanel(cursors, overlayVisible),
  appKind: APP_KIND
});

function scrollToBlock(blockId, flash = true) {
  if (!blockId) return;
  const el = paperSheetEl.querySelector(`[data-block-id="${CSS.escape(blockId)}"]`);
  if (!el) return;
  el.scrollIntoView({ behavior: 'smooth', block: 'center' });
  selectBlock(blockId);
  if (flash) {
    el.classList.remove('is-flash');
    void el.offsetWidth;
    el.classList.add('is-flash');
  }
}

function selectBlock(blockId) {
  selectedBlockId = blockId || null;
  paperSheetEl.querySelectorAll('.is-selected').forEach((el) => el.classList.remove('is-selected'));
  if (selectedBlockId) {
    const target = paperSheetEl.querySelector(`[data-block-id="${CSS.escape(selectedBlockId)}"]`);
    if (target) target.classList.add('is-selected');
    selectedBlockPill.textContent = t('word.paper.selectedBlock', { blockId: selectedBlockId });
    commentTargetBadge.textContent = selectedBlockId;
  } else {
    selectedBlockPill.textContent = t('word.paper.noBlockSelected');
    commentTargetBadge.textContent = projection?.blocks?.[0]?.blockId || 'p_001';
  }
}

function renderSegment(seg, mode) {
  if (mode === 'final' && seg.kind === 'del') return '';
  if (mode === 'original' && seg.kind === 'ins') return '';

  let inner = escapeHtml(seg.text);
  if (seg.bold) inner = `<strong>${inner}</strong>`;
  if (seg.italic) inner = `<em>${inner}</em>`;

  if (mode === 'revisions') {
    if (seg.kind === 'del') {
      const title = escapeHtml(`${t('word.rev.del')} #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<del class="rev-del" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}">${inner}</del>`;
    }
    if (seg.kind === 'ins') {
      const title = escapeHtml(`${t('word.rev.ins')} #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<ins class="rev-ins" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}">${inner}</ins>`;
    }
  }
  return `<span>${inner}</span>`;
}

function parseTableCellId(blockId) {
  const m = /^tbl_(\d+)_r(\d+)_c(\d+)$/i.exec(String(blockId ?? ''));
  if (!m) return null;
  return { tableKey: `tbl_${m[1]}`, row: Number(m[2]), col: Number(m[3]) };
}

function renderBlocksWithTables(blocks, mode) {
  const htmlParts = [];
  let i = 0;
  let tableCount = 0;

  while (i < blocks.length) {
    const block = blocks[i];
    const parsed = block.kind === 'table_cell' ? parseTableCellId(block.blockId) : null;

    if (parsed) {
      tableCount++;
      const tableKey = parsed.tableKey;
      const rowsMap = new Map();
      let maxCol = 1;

      while (i < blocks.length) {
        const cur = blocks[i];
        const info = cur.kind === 'table_cell' ? parseTableCellId(cur.blockId) : null;
        if (!info || info.tableKey !== tableKey) break;
        if (!rowsMap.has(info.row)) rowsMap.set(info.row, new Map());
        rowsMap.get(info.row).set(info.col, cur);
        if (info.col > maxCol) maxCol = info.col;
        i++;
      }

      const sortedRows = [...rowsMap.keys()].sort((a, b) => a - b);
      const rowsHtml = sortedRows.map((rNum) => {
        const colMap = rowsMap.get(rNum);
        const cells = [];
        for (let c = 1; c <= maxCol; c++) {
          const cellBlock = colMap.get(c);
          if (!cellBlock) {
            cells.push('<td></td>');
          } else {
            const segs = (cellBlock.segments ?? []).map((s) => renderSegment(s, mode)).join('');
            cells.push(`<td data-block-id="${escapeHtml(cellBlock.blockId)}">${segs || '&nbsp;'}</td>`);
          }
        }
        return `<tr>${cells.join('')}</tr>`;
      }).join('');

      htmlParts.push(`<div class="word-table-wrap"><table class="word-table">${rowsHtml}</table></div>`);
      continue;
    }

    const segmentsHtml = (block.segments ?? []).map((s) => renderSegment(s, mode)).join('');
    const tag = block.headingLevel ? `h${Math.min(Math.max(block.headingLevel, 1), 6)}` : 'p';
    htmlParts.push(`
      <div class="word-block" data-block-id="${escapeHtml(block.blockId)}">
        <span class="word-block-id">${escapeHtml(block.blockId)}</span>
        <${tag} class="word-block-content">${segmentsHtml || '&nbsp;'}</${tag}>
      </div>
    `);
    i++;
  }

  return { html: htmlParts.join(''), tableCount };
}

function renderDocumentProjection(nextProjection) {
  projection = nextProjection;
  const blocks = projection?.blocks ?? [];
  const revisions = projection?.pendingRevisions ?? [];
  const comments = projection?.comments ?? [];

  // 1. Render Centered Paper
  const { html, tableCount } = renderBlocksWithTables(blocks, viewMode);
  paperSheetEl.innerHTML = html || `<div class="word-muted">${escapeHtml(t('word.paper.empty'))}</div>`;

  // Ensure a valid selectedBlockId
  if (!selectedBlockId || !blocks.some((b) => b.blockId === selectedBlockId)) {
    selectedBlockId = blocks[0]?.blockId || null;
  }
  selectBlock(selectedBlockId);

  // Bind block click selection
  paperSheetEl.querySelectorAll('[data-block-id]').forEach((el) => {
    el.addEventListener('click', (e) => {
      e.stopPropagation();
      selectBlock(el.getAttribute('data-block-id'));
    });
  });

  // Bulk revision controls
  bulkRevActions.hidden = revisions.length === 0;

  // 2. Render Left Document Outline
  const headings = blocks.filter((b) => b.headingLevel && b.headingLevel >= 1);
  outlineStats.textContent = t('word.outline.stats', { blocks: blocks.length, tables: tableCount });
  outlineList.innerHTML = '';

  if (headings.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'outline-empty';
    empty.textContent = t('word.outline.empty');
    outlineList.appendChild(empty);
  } else {
    headings.forEach((h, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `outline-item level-${Math.min(6, Math.max(1, h.headingLevel))}${idx === 0 ? ' active' : ''}`;
      btn.dataset.outlineBlock = h.blockId;
      btn.textContent = h.plainText || h.blockId;
      btn.title = h.plainText || h.blockId;
      btn.addEventListener('click', () => {
        outlineList.querySelectorAll('.outline-item').forEach((item) => item.classList.remove('active'));
        btn.classList.add('active');
        scrollToBlock(h.blockId);
      });
      outlineList.appendChild(btn);
    });
  }

  // 3. Render Right Review Panel (Revisions + Comments)
  const totalReviewCount = revisions.length + comments.length;
  reviewCountBadge.textContent = String(totalReviewCount);
  reviewCountBadge.classList.toggle('has-active', revisions.length > 0);
  revSectionTitle.textContent = t('word.rev.pendingCount', { count: revisions.length });
  commentSectionTitle.textContent = t('word.comment.count', { count: comments.length });

  revisionsListEl.innerHTML = '';
  if (revisions.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'word-muted';
    empty.textContent = t('word.noRevisions');
    revisionsListEl.appendChild(empty);
  } else {
    for (const rev of revisions) {
      const isIns = rev.kind === 'ins';
      const card = document.createElement('div');
      card.className = 'rev-card';
      card.dataset.revId = rev.revisionId;
      card.innerHTML = `
        <div class="rev-card-head">
          <span class="${isIns ? 'rev-badge-ins' : 'rev-badge-del'}">${escapeHtml(isIns ? t('word.rev.ins') : t('word.rev.del'))} #${escapeHtml(rev.revisionId)}</span>
          <span class="word-muted">${escapeHtml(rev.blockId)} · ${escapeHtml(rev.author || 'unknown')}</span>
        </div>
        <div class="rev-card-text">${escapeHtml(rev.text)}</div>
        <div class="rev-card-actions">
          <button type="button" class="btn-rev-accept" data-action="accept" data-rev-id="${escapeHtml(rev.revisionId)}">${escapeHtml(t('word.rev.accept'))}</button>
          <button type="button" class="btn-rev-reject" data-action="reject" data-rev-id="${escapeHtml(rev.revisionId)}">${escapeHtml(t('word.rev.reject'))}</button>
        </div>
      `;
      card.addEventListener('click', (e) => {
        if (e.target.closest('button')) return;
        scrollToBlock(rev.blockId);
      });
      card.querySelector('[data-action="accept"]').addEventListener('click', () => resolveRevisions([rev.revisionId], true));
      card.querySelector('[data-action="reject"]').addEventListener('click', () => resolveRevisions([rev.revisionId], false));
      revisionsListEl.appendChild(card);
    }
  }

  commentsListEl.innerHTML = '';
  if (comments.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'word-muted';
    empty.textContent = t('word.noComments');
    commentsListEl.appendChild(empty);
  } else {
    for (const c of comments) {
      const card = document.createElement('div');
      card.className = 'rev-card';
      card.innerHTML = `
        <div class="rev-card-head">
          <span class="rev-badge-comment">${escapeHtml(t('word.comment.badge', { id: c.commentId }))}</span>
          <span class="word-muted">${escapeHtml(c.blockId)} · ${escapeHtml(c.author || 'unknown')}</span>
        </div>
        <div class="rev-card-text">${escapeHtml(c.text)}</div>
      `;
      card.addEventListener('click', () => scrollToBlock(c.blockId));
      commentsListEl.appendChild(card);
    }
  }
}

async function loadWordDocument() {
  const qs = new URLSearchParams({ workspaceId, documentId: currentDocId });
  const res = await fetch(`/api/word/projection?${qs}`);
  if (!res.ok) {
    paperSheetEl.innerHTML = `<div class="word-empty">${escapeHtml(t('word.loadFailed', { status: res.status }))}</div>`;
    return;
  }
  const data = await res.json();
  renderDocumentProjection(data.projection ?? data);
}

async function resolveRevisions(revisionIds, accept) {
  const res = await fetch('/api/word/revisions/resolve', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      workspaceId,
      branchId,
      documentId: currentDocId,
      revisionIds,
      accept,
      author: 'human:word-agent'
    })
  });
  const payload = await res.json();
  if (!res.ok) {
    appendTrace('word.resolve.err', payload);
    showToast(payload.error || t('word.rev.resolveFailed'), 'error');
    return;
  }
  const count = (payload.resolved?.acceptedCount ?? 0) + (payload.resolved?.rejectedCount ?? 0);
  showToast(t('word.rev.resolvedToast', { count }), 'success');
  if (payload.track?.projection) {
    renderDocumentProjection(payload.track.projection);
  } else {
    await loadWordDocument();
  }
  await refreshTimeline();
}

async function submitComment() {
  const commentText = commentInputEl.value.trim();
  const blockId = selectedBlockId || projection?.blocks?.[0]?.blockId;
  if (!commentText || !blockId) return;

  btnAddComment.disabled = true;
  try {
    const res = await fetch('/api/word/comments', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        branchId,
        documentId: currentDocId,
        blockId,
        commentText,
        author: 'human:word-agent'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      showToast(payload.error || t('word.comment.failed'), 'error');
      return;
    }
    commentInputEl.value = '';
    showToast(t('word.comment.added', { blockId }), 'success');
    if (payload.track?.projection) {
      renderDocumentProjection(payload.track.projection);
    } else {
      await loadWordDocument();
    }
    await refreshTimeline();
  } finally {
    btnAddComment.disabled = false;
  }
}

async function submitProposeEdit() {
  const findText = proposeFindInput.value.trim();
  const replaceText = proposeReplaceInput.value;
  const blockId = selectedBlockId || projection?.blocks?.[0]?.blockId;
  if (!findText || !blockId) return;

  btnProposeEdit.disabled = true;
  try {
    const res = await fetch('/api/word/propose-edit', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        branchId,
        documentId: currentDocId,
        blockId,
        findText,
        replaceText,
        author: 'human:word-agent'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      showToast(payload.error || t('word.propose.failed'), 'error');
      return;
    }
    proposeFindInput.value = '';
    proposeReplaceInput.value = '';
    viewMode = 'revisions';
    syncViewModeButtons();
    showToast(t('word.propose.added', { blockId }), 'success');
    if (payload.track?.projection) {
      renderDocumentProjection(payload.track.projection);
    } else {
      await loadWordDocument();
    }
    await refreshTimeline();
  } finally {
    btnProposeEdit.disabled = false;
  }
}

function syncViewModeButtons() {
  for (const btn of viewModeButtons) {
    btn.classList.toggle('active', btn.dataset.viewMode === viewMode);
  }
}

// Multi-Cursor Presence Panel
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

  for (const c of list) {
    const isFollowing = followingCursorId === c.cursorId;
    const card = document.createElement('div');
    card.className = `cursor-card${isFollowing ? ' is-following' : ''}`;
    card.style.setProperty('--cursor-color', c.color || '#4F46E5');
    card.addEventListener('click', () => scrollToBlock(c.anchor));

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
    anchor.className = 'cursor-card-anchor';
    anchor.textContent = c.anchor || 'p_001';

    const followBtn = document.createElement('button');
    followBtn.type = 'button';
    followBtn.className = `cursor-follow-btn${isFollowing ? ' active' : ''}`;
    followBtn.textContent = isFollowing ? t('cursors.following') : t('cursors.follow');
    followBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      followingCursorId = isFollowing ? null : c.cursorId;
      if (followingCursorId) scrollToBlock(c.anchor);
      renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    });

    foot.append(anchor, followBtn);
    card.append(top);
    if (status.textContent) card.append(status);
    card.append(foot);
    cursorPresenceList.appendChild(card);
  }
}

// Replay Helpers
async function fetchSnapshotByCommitId(commitId) {
  if (!commitId) return null;
  const qs = new URLSearchParams({ workspaceId, commitId });
  const res = await fetch(`/api/git/snapshot?${qs}`);
  if (!res.ok) return null;
  const data = await res.json();
  return data.snapshotJson || null;
}

async function applyVisualPreviewSnapshot(snapshotJson) {
  if (!snapshotJson) return;
  try {
    renderDocumentProjection(JSON.parse(snapshotJson));
  } catch { /* ignore */ }
}

async function playRealSessionReplay({ title, beforeCommitId, steps }) {
  if (!Array.isArray(steps) || steps.length === 0) return;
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
        await applyVisualPreviewSnapshot(step.snapshotJson);
      } else if (step.commitId) {
        const snapJson = await fetchSnapshotByCommitId(step.commitId);
        if (snapJson) await applyVisualPreviewSnapshot(snapJson);
      }
    },
    onEnd: async () => {
      if (lastStepCommitId) {
        const endJson = await fetchSnapshotByCommitId(lastStepCommitId);
        if (endJson) await applyVisualPreviewSnapshot(endJson);
      } else {
        await loadWordDocument();
      }
    }
  });
}

// Chat & Approvals
function updateAssistantContext() {
  const selectedOpt = docSelect.options[docSelect.selectedIndex];
  const docLabel = selectedOpt ? selectedOpt.textContent : currentDocId;
  assistantContextPill.textContent = t('chat.focus', { doc: docLabel });
  renderQuickPrompts();
}

function renderQuickPrompts() {
  quickPromptsEl.innerHTML = '';
  if (chatHistory.length > 0) return;
  const prompts = [t('app.word.prompt1'), t('app.word.prompt2'), t('app.word.prompt3')];
  for (const text of prompts) {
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
      <div class="chat-welcome-icon">📝</div>
      <div class="chat-welcome-title">${escapeHtml(t('chat.welcomeTitle', { app: t('app.word.name') }))}</div>
      <div class="chat-welcome-sub">${escapeHtml(t('chat.welcomeSub'))}</div>
    `;
    const demoBtn = document.createElement('button');
    demoBtn.type = 'button';
    demoBtn.className = 'chat-replay-btn';
    demoBtn.textContent = t('replay.demoBtn');
    demoBtn.addEventListener('click', () => {
      replayEngine.play(replayEngine.buildDemoFrames(), {
        title: t('replay.demoTitle', { app: t('app.word.name') })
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
    body: JSON.stringify({ approve, note: approve ? 'Approved in WordAgent' : 'Cancelled in WordAgent' })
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
      await loadWordDocument();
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
      await loadWordDocument();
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
      await loadWordDocument();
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
              targetAnchor: desc.anchor || 'p_001'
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

// Catalog, Import & Export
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
    const wordDocs = (data.documents ?? []).filter((d) => d.kind === APP_KIND);

    docSelect.innerHTML = '';
    const seen = new Set();
    const combined = [];
    for (const d of [
      ...wordDocs,
      {
        documentId: currentDocId,
        kind: APP_KIND,
        displayName: currentDocId === DEFAULT_DOC_ID ? t('app.word.defaultDoc') : currentDocId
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
    showToast(t('import.toast.badType', { app: t('app.word.name'), accept: ACCEPTED_EXTS.join(',') }), 'warn');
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
    await loadWordDocument();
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

async function loadInitialCursors() {
  try {
    const res = await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`);
    if (!res.ok) return;
    const data = await res.json();
    replayEngine.syncCursors(data?.cursors ?? []);
  } catch { /* ignore */ }
}

// WebSocket Sync
const syncClient = new WordSyncClient({
  workspaceId,
  onStatusChange: (online, text) => {
    wsDot.classList.toggle('online', online);
    wsStatus.textContent = online
      ? t('topbar.sync.online')
      : text === 'Connecting...' ? t('topbar.sync.connecting') : t('topbar.sync.reconnecting');
  },
  onTrace: appendTrace,
  onWordProjection: async ({ documentId, projection: nextProj }) => {
    if (documentId) currentDocId = documentId;
    if (nextProj) renderDocumentProjection(nextProj);
    const anchor = selectedBlockId || nextProj?.blocks?.[0]?.blockId || 'p_001';
    replayEngine.animateLivePointer({
      visible: true,
      cursorId: 'agent:word-sync',
      phase: 'executing',
      anchor,
      label: t('word.ws.updated')
    });
    setTimeout(() => replayEngine.animateLivePointer({ visible: false, cursorId: 'agent:word-sync' }), 1200);
    await refreshTimeline();
  },
  onCursorsSync: (payload) => replayEngine.syncCursors(payload?.cursors ?? []),
  onApprovalRequested: async () => { await refreshApprovals(); }
});

// Event Bindings (strict CSP: zero inline handlers)
btnLangTopbar?.addEventListener('click', () => toggleLocale());

window.addEventListener('oas:locale-change', () => {
  document.title = t('word.workspaceTitle');
  dropSubHint.textContent = t('drop.sub.app', { accept: ACCEPTED_EXTS.join(','), app: t('app.word.name') });
  wsStatus.textContent = wsDot.classList.contains('online') ? t('topbar.sync.online') : t('topbar.sync.connecting');
  settingsModalCtrl.updateBadge();
  updateAssistantContext();
  renderChatMessages();
  if (projection) renderDocumentProjection(projection);
  refreshTimeline();
  renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
  inlineSkillsRail.render();
});

btnToggleOutline?.addEventListener('click', () => {
  const collapsed = layoutEl.classList.toggle('outline-collapsed');
  btnToggleOutline.classList.toggle('active', !collapsed);
});

btnToggleRight?.addEventListener('click', () => {
  const collapsed = layoutEl.classList.toggle('right-collapsed');
  btnToggleRight.classList.toggle('active', !collapsed);
});

for (const btn of viewModeButtons) {
  btn.addEventListener('click', () => {
    const nextMode = btn.dataset.viewMode;
    if (!nextMode || nextMode === viewMode) return;
    viewMode = nextMode;
    syncViewModeButtons();
    if (projection) renderDocumentProjection(projection);
  });
}

btnAcceptAll?.addEventListener('click', () => resolveRevisions(null, true));
btnRejectAll?.addEventListener('click', () => resolveRevisions(null, false));
btnAddComment?.addEventListener('click', submitComment);
btnProposeEdit?.addEventListener('click', submitProposeEdit);

btnReplayLast?.addEventListener('click', () => {
  if (lastReplaySession && lastReplaySession.steps.length > 0) {
    playRealSessionReplay(lastReplaySession);
  } else {
    replayEngine.play(replayEngine.buildDemoFrames(), {
      title: t('replay.demoTitle', { app: t('app.word.name') })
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
  const blockIds = (projection?.blocks ?? []).slice(0, 3).map((b) => b.blockId);
  const anchors = [blockIds[0] || 'p_001', blockIds[1] || 'p_002', blockIds[2] || 'p_003'];
  const demoCursors = [
    { cursorId: 'agent:reviewer', agentName: t('cursors.demo.analyst'), color: '#4F46E5', anchor: anchors[0], phase: 'reading', statusLabel: t('replay.demo.word1') },
    { cursorId: 'agent:editor', agentName: t('cursors.demo.modeler'), color: '#059669', anchor: anchors[1], phase: 'executing', statusLabel: t('replay.demo.word3') }
  ];
  for (const c of demoCursors) {
    replayEngine.upsertCursor({ ...c, visible: true, ttlMs: 18000 });
  }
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
  await loadWordDocument();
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

btnDiff.addEventListener('click', () => runCommitDiff());

btnExportDoc.addEventListener('click', () => {
  showToast(t('workbench.export.started', { name: `${currentDocId}.docx` }), 'success');
  window.open(`/api/word/export?documentId=${encodeURIComponent(currentDocId)}`, '_blank', 'noopener');
});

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
  await loadWordDocument();
  updateAssistantContext();
  await refreshTimeline();
});

// Boot Sequence
renderChatMessages();
renderCursorPresencePanel([], true);
syncClient.connect();
refreshApprovals();
syncActiveKind();
loadInitialCursors();

(async () => {
  await loadWordDocument();
  await refreshDocumentCatalog();
  await refreshTimeline();
})();
