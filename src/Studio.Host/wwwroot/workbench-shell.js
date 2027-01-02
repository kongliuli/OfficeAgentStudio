// src/Studio.Host/wwwroot/workbench-shell.js
// Shared standalone workbench controller for PdfAgent & PptAgent (zero-build ES Module, strict CSP, zero Excel/Word deps)
import { AgentMotionReplayEngine } from './replay-engine.js?v=2.1.1';
import { renderLayerFsGitGraph } from './git-layer-graph.js?v=2.1.1';
import { SkillsPanelController } from './skills-panel.js?v=2.1.1';
import { t, getLocale, toggleLocale, applyI18nToDom } from './i18n.js?v=2.1.1';

class StandaloneCanvasBridge {
  constructor(options = {}) {
    this.workspaceId = options.workspaceId || 'studio-main';
    this.onStatusChange = options.onStatusChange || (() => {});
    this.onTrace = options.onTrace || (() => {});
    this.onCursorChange = options.onCursorChange || (() => {});
    this.onCursorsSync = options.onCursorsSync || (() => {});
    this.onSnapshotCommitted = options.onSnapshotCommitted || (() => {});
    this.onApprovalRequested = options.onApprovalRequested || (() => {});
    this.onPdfFocus = options.onPdfFocus || (() => {});
    this.onPdfOverlay = options.onPdfOverlay || (() => {});
    this.onPdfRenderPageImage = options.onPdfRenderPageImage || null;
    this.onPptRender = options.onPptRender || (() => {});
    this.onPptFocus = options.onPptFocus || (() => {});

    this.ws = null;
    this.reconnectDelayMs = 1000;
    this.disposed = false;
    this._reconnectTimer = null;
  }

  connect() {
    if (this.disposed) return;
    if (this.ws && (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING)) {
      return;
    }

    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const url = `${protocol}//${location.host}/ws/canvas/${encodeURIComponent(this.workspaceId)}`;
    this.onStatusChange(false, 'Connecting...');

    const socket = new WebSocket(url);
    this.ws = socket;

    socket.addEventListener('open', () => {
      if (this.ws !== socket) return;
      this.reconnectDelayMs = 1000;
      this.onStatusChange(true, 'Online');
    });

    socket.addEventListener('message', (event) => {
      void this._handleMessage(event.data);
    });

    socket.addEventListener('close', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Reconnecting...');
      if (!this.disposed) {
        const delay = this.reconnectDelayMs;
        this.reconnectDelayMs = Math.min(8000, Math.round(this.reconnectDelayMs * 1.5));
        this._reconnectTimer = setTimeout(() => this.connect(), delay);
      }
    });

    socket.addEventListener('error', () => {
      if (this.ws !== socket) return;
      try { socket.close(); } catch { /* ignore */ }
    });
  }

  dispose() {
    this.disposed = true;
    if (this._reconnectTimer) clearTimeout(this._reconnectTimer);
    if (this.ws) {
      try { this.ws.close(); } catch { /* ignore */ }
      this.ws = null;
    }
  }

  sendResponse(payload) {
    if (this.ws && this.ws.readyState === WebSocket.OPEN) {
      this.ws.send(JSON.stringify(payload));
      return true;
    }
    return false;
  }

  async _handleMessage(rawData) {
    let msg;
    try {
      msg = JSON.parse(rawData);
    } catch {
      return;
    }
    const { id, method, params } = msg || {};
    if (!method) return;

    if (method === 'pdf_focus_highlight') {
      this.onTrace('ws.push:pdf_focus_highlight', { documentId: params?.documentId, pageNumber: params?.pageNumber });
      await Promise.resolve(this.onPdfFocus(params ?? {}));
      return;
    }
    if (method === 'pdf_render_overlay') {
      this.onTrace('ws.push:pdf_render_overlay', { documentId: params?.documentId, focusPage: params?.focusPage });
      await Promise.resolve(this.onPdfOverlay(params ?? {}));
      return;
    }
    if (method === 'ppt_render_deck') {
      this.onTrace('ws.push:ppt_render_deck', { documentId: params?.documentId, slideCount: params?.projection?.slideCount ?? 0 });
      await Promise.resolve(this.onPptRender(params ?? {}));
      return;
    }
    if (method === 'ppt_focus_shape') {
      this.onTrace('ws.push:ppt_focus_shape', { documentId: params?.documentId, slideNumber: params?.slideNumber, shapeId: params?.shapeId });
      await Promise.resolve(this.onPptFocus(params ?? {}));
      return;
    }
    if (method === 'approval_requested') {
      this.onTrace('ws.push:approval_requested', { requestId: params?.requestId });
      await Promise.resolve(this.onApprovalRequested(params ?? {}));
      return;
    }
    if (method === 'canvas_cursors_sync') {
      this.onTrace('ws.push:canvas_cursors_sync', { count: Array.isArray(params?.cursors) ? params.cursors.length : 0 });
      await Promise.resolve(this.onCursorsSync(params ?? {}));
      return;
    }
    if (method === 'snapshot_committed') {
      await Promise.resolve(this.onSnapshotCommitted(params ?? {}));
      return;
    }
    if (method === 'agent_cursor') {
      await Promise.resolve(this.onCursorChange(params ?? {}));
      return;
    }

    if (id !== undefined && id !== null) {
      try {
        let result;
        if (method === 'pdf_render_page_image') {
          result = typeof this.onPdfRenderPageImage === 'function'
            ? await this.onPdfRenderPageImage(params ?? {})
            : { status: 'canvas_unavailable', page_number: params?.page_number ?? 1 };
        } else {
          throw new Error(`Unsupported RPC method on standalone workbench: ${method}`);
        }
        this.sendResponse({ jsonrpc: '2.0', id, result });
      } catch (err) {
        const message = err?.message || String(err);
        this.sendResponse({ jsonrpc: '2.0', id, error: { code: -32000, message } });
        this.onTrace(`rpc.err:${method}`, { error: message });
      }
    }
  }
}

const MODEL_CFG_KEY = 'oas.modelConfig.v1';
const MODEL_PRESETS = {
  ollama: { baseUrl: 'http://localhost:11434/v1', apiKey: '', model: 'qwen2.5:14b' },
  deepseek: { baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat' },
  openai: { baseUrl: 'https://api.openai.com/v1', apiKey: '', model: 'gpt-4o-mini' },
  siliconflow: { baseUrl: 'https://api.siliconflow.cn/v1', apiKey: '', model: 'Qwen/Qwen2.5-72B-Instruct' }
};

export function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function renderSafeMarkdown(rawText) {
  const text = String(rawText ?? '').replace(/\r\n/g, '\n');
  const lines = text.split('\n');
  const htmlParts = [];
  let i = 0;

  const formatInline = (str) => escapeHtml(str)
    .replace(/`([^`]+)`/g, '<code class="md-code">$1</code>')
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');

  while (i < lines.length) {
    const line = lines[i];
    if (line.trim().startsWith('|') && i + 1 < lines.length && /^\s*\|?[\s:-]+\|/.test(lines[i + 1])) {
      const parseRow = (rowStr) => rowStr.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map((c) => c.trim());
      const headers = parseRow(line);
      i += 2;
      const bodyRows = [];
      while (i < lines.length && lines[i].trim().startsWith('|')) {
        bodyRows.push(parseRow(lines[i]));
        i++;
      }
      const thead = `<thead><tr>${headers.map((h) => `<th>${formatInline(h)}</th>`).join('')}</tr></thead>`;
      const tbody = `<tbody>${bodyRows.map((r) => `<tr>${r.map((c) => `<td>${formatInline(c)}</td>`).join('')}</tr>`).join('')}</tbody>`;
      htmlParts.push(`<div class="md-table-wrap"><table class="md-table">${thead}${tbody}</table></div>`);
      continue;
    }

    if (/^\s*[-*•]\s+/.test(line)) {
      const items = [];
      while (i < lines.length && /^\s*[-*•]\s+/.test(lines[i])) {
        items.push(`<li>${formatInline(lines[i].replace(/^\s*[-*•]\s+/, ''))}</li>`);
        i++;
      }
      htmlParts.push(`<ul class="md-list">${items.join('')}</ul>`);
      continue;
    }

    const headingMatch = line.match(/^(#{1,3})\s+(.+)$/);
    if (headingMatch) {
      htmlParts.push(`<div class="md-heading">${formatInline(headingMatch[2])}</div>`);
      i++;
      continue;
    }

    if (line.trim() === '') {
      htmlParts.push('<div class="md-gap"></div>');
    } else {
      htmlParts.push(`<p class="md-p">${formatInline(line)}</p>`);
    }
    i++;
  }

  return htmlParts.join('');
}

function formatFileSize(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function getAppMeta(kind) {
  const base = {
    pdf: { icon: '📑', tone: 'tone-pdf', accept: '.pdf', defaultDocId: 'filing-q4-01' },
    ppt: { icon: '📽', tone: 'tone-ppt', accept: '.pptx', defaultDocId: 'deck-q4-01' }
  }[kind];
  const name = t(`app.${kind}.name`);
  return {
    ...base,
    name,
    defaultDisplayName: t(`app.${kind}.defaultDoc`),
    exportLabel: t(`app.${kind}.export`),
    dropHint: t('drop.sub.app', { accept: base.accept, app: name }),
    quickPrompts: [t(`app.${kind}.prompt1`), t(`app.${kind}.prompt2`), t(`app.${kind}.prompt3`)]
  };
}

export function createStandaloneWorkbench({
  kind,
  onLoadDocument,
  onApplySnapshotPreview,
  onWsEvents = {},
  onLocaleChanged = () => {},
  onBranchChanged = () => {},
  onReplayNavigate = null
}) {
  const params = new URLSearchParams(location.search);
  let meta = getAppMeta(kind);
  const workspaceId = params.get('workspace') || `studio-${kind}`;
  let currentDocId = params.get('doc') || meta.defaultDocId;
  let branchId = params.get('branch') || 'main';

  const selectedDiffCommits = [];
  let chatHistory = [];
  let lastReplaySession = null;
  let isChatBusy = false;
  let timelineSeq = 0;
  let followingCursorId = null;
  let toastTimer = null;

  applyI18nToDom(document);
  document.title = t('site.title.app', { appName: meta.name });

  const layoutEl = document.getElementById('studio-layout');
  const wsDot = document.getElementById('ws-dot');
  const wsStatus = document.getElementById('ws-status');
  const docSelect = document.getElementById('doc-select');
  const btnUpload = document.getElementById('btn-upload');
  const fileUploadInput = document.getElementById('file-upload-input');
  const btnLangTopbar = document.getElementById('btn-lang-topbar');
  const btnOpenSettings = document.getElementById('btn-open-settings');
  const btnToggleRight = document.getElementById('btn-toggle-right');
  const resizerRight = document.getElementById('resizer-right');
  const canvasStageEl = document.getElementById('canvas-stage');
  const approvalBanner = document.getElementById('approval-banner');
  const dropOverlay = document.getElementById('drop-overlay');
  const dropSubHint = document.getElementById('drop-sub-hint');
  const studioToast = document.getElementById('studio-toast');

  const importTopBar = document.getElementById('import-top-bar');
  const importTopFill = document.getElementById('import-top-fill');
  const importLoadingOverlay = document.getElementById('import-loading-overlay');
  const importLoadingIcon = document.getElementById('import-loading-icon');
  const importLoadingTitle = document.getElementById('import-loading-title');
  const importLoadingMeta = document.getElementById('import-loading-meta');
  const importProgressFill = document.getElementById('import-progress-fill');
  const importStageText = document.getElementById('import-stage-text');
  const importPercentText = document.getElementById('import-percent-text');

  // Right sidebar elements
  const assistantContextPill = document.getElementById('assistant-context-pill');
  const btnModelBadge = document.getElementById('btn-model-badge');
  const btnClearChat = document.getElementById('btn-clear-chat');
  const approvalSection = document.getElementById('approval-section');
  const approvalList = document.getElementById('approval-list');
  const chatMessagesEl = document.getElementById('chat-messages');
  const quickPromptsEl = document.getElementById('chat-quick-prompts');
  const chatInputEl = document.getElementById('chat-input');
  const btnSendChat = document.getElementById('btn-send-chat');

  // Converged Versions & Presence elements inside Right Sidebar
  const timelineList = document.getElementById('timeline-list');
  const diffPanel = document.getElementById('diff-panel');
  const branchSelect = document.getElementById('branch-select');
  const btnNewBranch = document.getElementById('btn-new-branch');
  const btnDiff = document.getElementById('btn-diff');
  const btnSnapshot = document.getElementById('btn-snapshot');
  const cursorPanelCount = document.getElementById('cursor-panel-count');
  const cursorPresenceList = document.getElementById('cursor-presence-list');
  const btnCursorVisibility = document.getElementById('btn-cursor-visibility');
  const btnCursorDemo = document.getElementById('btn-cursor-demo');
  const btnCursorClear = document.getElementById('btn-cursor-clear');
  const btnReplayLast = document.getElementById('btn-replay-last');
  const btnReplayDemo = document.getElementById('btn-replay-demo');

  // Converged Skills tab elements
  const skillsQuickList = document.getElementById('wb-skills-list');
  const btnOpenSkillsDrawer = document.getElementById('btn-open-skills-drawer');

  // Settings modal elements
  const settingsModal = document.getElementById('settings-modal');
  const btnCloseSettings = document.getElementById('btn-close-settings');
  const btnCancelSettings = document.getElementById('btn-cancel-settings');
  const btnSaveSettings = document.getElementById('btn-save-settings');
  const cfgBaseUrl = document.getElementById('cfg-base-url');
  const cfgApiKey = document.getElementById('cfg-api-key');
  const cfgModel = document.getElementById('cfg-model');
  const cfgStatusMsg = document.getElementById('cfg-status-msg');
  const traceList = document.getElementById('trace-list');

  if (fileUploadInput) fileUploadInput.accept = meta.accept;
  if (dropSubHint) dropSubHint.textContent = meta.dropHint;

  function showToast(text, tone = 'success') {
    if (!studioToast) return;
    clearTimeout(toastTimer);
    studioToast.textContent = text;
    studioToast.className = `studio-toast visible tone-${tone}`;
    toastTimer = setTimeout(() => {
      studioToast.classList.remove('visible');
    }, 3200);
  }

  function appendTrace(tag, detail) {
    if (!traceList) return;
    const item = document.createElement('div');
    item.className = 'trace-card';
    const time = new Date().toLocaleTimeString();
    const header = document.createElement('div');
    const strong = document.createElement('strong');
    strong.textContent = `${String(tag ?? '')} · ${time}`;
    header.appendChild(strong);

    const pre = document.createElement('pre');
    pre.className = 'wb-trace-pre';
    pre.textContent = typeof detail === 'string' ? detail : JSON.stringify(detail);

    item.append(header, pre);
    traceList.prepend(item);
    while (traceList.children.length > 30) {
      traceList.lastElementChild.remove();
    }
  }

  function switchRightTab(tabId) {
    document.querySelectorAll('[data-wb-tab]').forEach((btn) => {
      const active = btn.getAttribute('data-wb-tab') === tabId;
      btn.classList.toggle('active', active);
      btn.setAttribute('aria-selected', String(active));
    });
    document.querySelectorAll('[data-wb-panel]').forEach((panel) => {
      const active = panel.getAttribute('data-wb-panel') === tabId;
      panel.hidden = !active;
      panel.classList.toggle('active', active);
    });
    if (tabId === 'versions') {
      void refreshTimeline();
      renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    } else if (tabId === 'skills') {
      void refreshSkillsQuickList();
    }
  }

  document.querySelectorAll('[data-wb-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const tabId = btn.getAttribute('data-wb-tab');
      if (tabId) switchRightTab(tabId);
    });
  });

  // Model config
  function loadModelConfig() {
    try {
      const raw = localStorage.getItem(MODEL_CFG_KEY);
      if (!raw) return { baseUrl: '', apiKey: '', model: '' };
      const parsed = JSON.parse(raw);
      return {
        baseUrl: String(parsed.baseUrl ?? ''),
        apiKey: String(parsed.apiKey ?? ''),
        model: String(parsed.model ?? '')
      };
    } catch {
      return { baseUrl: '', apiKey: '', model: '' };
    }
  }

  function saveModelConfig(cfg) {
    localStorage.setItem(MODEL_CFG_KEY, JSON.stringify(cfg));
    updateModelBadge();
  }

  function updateModelBadge() {
    if (!btnModelBadge) return;
    const cfg = loadModelConfig();
    if (cfg.baseUrl && cfg.model) {
      btnModelBadge.textContent = cfg.model;
      btnModelBadge.classList.add('ready');
    } else {
      btnModelBadge.textContent = t('chat.configModel');
      btnModelBadge.classList.remove('ready');
    }
  }

  function openSettingsModal() {
    const cfg = loadModelConfig();
    if (cfgBaseUrl) cfgBaseUrl.value = cfg.baseUrl;
    if (cfgApiKey) cfgApiKey.value = cfg.apiKey;
    if (cfgModel) cfgModel.value = cfg.model;
    if (cfgStatusMsg) cfgStatusMsg.textContent = t('settings.localNote');
    settingsModal?.classList.add('open');
  }

  function closeSettingsModal() {
    settingsModal?.classList.remove('open');
  }

  // Motion Replay & Multi-Cursor Engine
  const replayEngine = new AgentMotionReplayEngine({
    stageEl: canvasStageEl,
    pointerEl: document.getElementById('agent-ghost-pointer'),
    rippleEl: document.getElementById('agent-ripple'),
    replayBarEl: document.getElementById('replay-bar'),
    cursorsLayerEl: document.getElementById('agent-cursors-layer'),
    appKind: kind,
    onCursorsUpdated: (list, visible) => {
      renderCursorPresencePanel(list, visible);
    }
  });

  function renderCursorPresencePanel(list, visible) {
    const count = Array.isArray(list) ? list.length : 0;
    if (cursorPanelCount) cursorPanelCount.textContent = String(count);
    if (btnCursorVisibility) {
      btnCursorVisibility.textContent = visible ? t('cursors.hide') : t('cursors.show');
    }
    if (!cursorPresenceList) return;

    if (count === 0) {
      cursorPresenceList.innerHTML = `<div class="wb-empty-note">${escapeHtml(t('cursors.empty'))}</div>`;
      return;
    }

    cursorPresenceList.innerHTML = '';
    for (const c of list) {
      const row = document.createElement('div');
      row.className = `cursor-item${followingCursorId === c.cursorId ? ' is-following' : ''}`;
      const phaseKey = `cursors.phase.${c.phase || 'reading'}`;
      row.innerHTML = `
        <span class="cursor-item-dot" style="background:${escapeHtml(c.color || '#4F46E5')}"></span>
        <div class="cursor-item-main">
          <div class="cursor-item-head">
            <strong>${escapeHtml(c.agentName || c.cursorId)}</strong>
            <span class="cursor-phase-badge phase-${escapeHtml(c.phase || 'reading')}">${escapeHtml(t(phaseKey))}</span>
          </div>
          <div class="cursor-item-sub">${escapeHtml(c.statusLabel || c.anchor || '')}</div>
        </div>
        <button type="button" class="soft-btn cursor-mini-btn" data-follow-cursor="${escapeHtml(c.cursorId)}">
          ${escapeHtml(followingCursorId === c.cursorId ? t('cursors.following') : t('cursors.follow'))}
        </button>
      `;
      row.querySelector('[data-follow-cursor]')?.addEventListener('click', () => {
        followingCursorId = followingCursorId === c.cursorId ? null : c.cursorId;
        renderCursorPresencePanel(list, visible);
      });
      cursorPresenceList.appendChild(row);
    }
  }

  // Skills Panel Controller (for full drawer + /skill autocomplete)
  const skillsPanel = new SkillsPanelController({
    mountTarget: document.body,
    appKind: kind,
    getLocale,
    t,
    onSelectSkill: (skillName) => {
      insertSkillIntoChat(skillName);
    }
  });
  if (chatInputEl) {
    skillsPanel.attachSlashAutocomplete(chatInputEl);
  }

  function insertSkillIntoChat(skillName) {
    if (!chatInputEl) return;
    const prefix = `/${skillName} `;
    chatInputEl.value = chatInputEl.value.trim() ? `${prefix}${chatInputEl.value.trim()}` : prefix;
    switchRightTab('ai');
    chatInputEl.focus();
  }

  async function refreshSkillsQuickList() {
    if (!skillsQuickList) return;
    try {
      const res = await fetch(`/api/skills?app=${encodeURIComponent(kind)}`);
      if (!res.ok) return;
      const data = await res.json();
      const skills = (data.skills ?? data ?? []).filter((s) => s.enabled !== false);
      if (skills.length === 0) {
        skillsQuickList.innerHTML = `<div class="wb-empty-note">${escapeHtml(t('wb.skills.empty'))}</div>`;
        return;
      }
      skillsQuickList.innerHTML = '';
      for (const s of skills) {
        const metaObj = s.metadata || s.Metadata || s;
        const name = metaObj.name || s.name || '';
        const desc = metaObj.description || s.description || '';
        const card = document.createElement('div');
        card.className = 'wb-skill-card';
        card.innerHTML = `
          <div class="wb-skill-card-head">
            <strong class="wb-skill-name">/${escapeHtml(name)}</strong>
            <button type="button" class="soft-btn wb-skill-use-btn">${escapeHtml(t('wb.skills.insert'))}</button>
          </div>
          <div class="wb-skill-desc">${escapeHtml(desc)}</div>
        `;
        card.querySelector('.wb-skill-use-btn')?.addEventListener('click', () => {
          insertSkillIntoChat(name);
        });
        skillsQuickList.appendChild(card);
      }
    } catch {
      /* non-fatal */
    }
  }

  // Import loading UI
  function setImportLoading({ visible, fileName, fileSize, stage, percent, done = false }) {
    if (!importLoadingOverlay) return;
    if (!visible) {
      importLoadingOverlay.classList.remove('visible', 'is-done');
      importTopBar?.classList.remove('visible');
      return;
    }
    importLoadingOverlay.classList.add('visible');
    importLoadingOverlay.classList.toggle('is-done', done);
    importTopBar?.classList.add('visible');
    if (importLoadingIcon) importLoadingIcon.textContent = done ? '✓' : meta.icon;
    if (importLoadingTitle) importLoadingTitle.textContent = done ? t('import.done.title') : t('import.title');
    if (importLoadingMeta && fileName) {
      const sizeStr = formatFileSize(fileSize);
      importLoadingMeta.textContent = sizeStr ? `${fileName} · ${sizeStr}` : fileName;
    }
    if (importStageText && stage) importStageText.textContent = stage;
    const pct = Math.max(0, Math.min(100, Math.round(percent ?? 0)));
    if (importPercentText) importPercentText.textContent = `${pct}%`;
    if (importProgressFill) importProgressFill.style.width = `${pct}%`;
    if (importTopFill) importTopFill.style.width = `${pct}%`;
  }

  function uploadFormWithProgress(url, formData, onProgress) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', url, true);
      xhr.upload.addEventListener('progress', (e) => {
        if (e.lengthComputable && e.total > 0) onProgress(e.loaded / e.total);
      });
      xhr.addEventListener('load', () => {
        let payload = {};
        try { payload = JSON.parse(xhr.responseText || '{}'); } catch { /* ignore */ }
        resolve({ ok: xhr.status >= 200 && xhr.status < 300, status: xhr.status, payload });
      });
      xhr.addEventListener('error', () => reject(new Error(t('import.err.network'))));
      xhr.addEventListener('abort', () => reject(new Error(t('import.err.abort'))));
      xhr.send(formData);
    });
  }

  async function handleFileUpload(file) {
    const ext = '.' + (file.name.split('.').pop() || '').toLowerCase();
    const allowed = meta.accept.split(',');
    if (!allowed.includes(ext)) {
      showToast(t('import.toast.badType', { app: meta.name, accept: meta.accept }), 'warn');
      return;
    }
    const startedAt = performance.now();
    if (btnUpload) btnUpload.disabled = true;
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

      const { ok, payload } = await uploadFormWithProgress('/api/workspace/documents/upload', form, (ratio) => {
        const pct = Math.min(68, Math.round(12 + ratio * 56));
        setImportLoading({
          visible: true,
          fileName: file.name,
          fileSize: file.size,
          stage: ratio < 0.99 ? t('import.stage.upload') : t('import.stage.saving'),
          percent: pct
        });
      });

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
      await onLoadDocument(currentDocId, true);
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
      if (btnUpload) btnUpload.disabled = false;
    }
  }

  // Document catalog & active kind
  async function syncActiveKind() {
    try {
      await fetch('/api/workspace/active-kinds', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ workspaceId, documentKinds: [kind] })
      });
    } catch { /* ignore */ }
  }

  function updateAssistantContext() {
    if (!assistantContextPill) return;
    const selectedOpt = docSelect?.options?.[docSelect.selectedIndex];
    const docLabel = selectedOpt ? selectedOpt.textContent : currentDocId;
    assistantContextPill.textContent = t('chat.focus', { doc: docLabel });
    renderQuickPrompts();
  }

  async function refreshDocumentCatalog() {
    if (!docSelect) return;
    try {
      const res = await fetch('/api/workspace/documents');
      if (!res.ok) return;
      const data = await res.json();
      const sameKindDocs = (data.documents ?? []).filter((d) => d.kind === kind);

      docSelect.innerHTML = '';
      const seen = new Set();
      const combined = [];
      for (const d of [
        ...sameKindDocs,
        {
          documentId: currentDocId,
          kind,
          displayName: currentDocId === meta.defaultDocId ? meta.defaultDisplayName : currentDocId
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

  // Snapshot & Session Replay
  async function fetchSnapshotByCommitId(commitId) {
    if (!commitId) return null;
    const qs = new URLSearchParams({ workspaceId, commitId });
    const res = await fetch(`/api/git/snapshot?${qs}`);
    if (!res.ok) return null;
    const data = await res.json();
    return data.snapshotJson || null;
  }

  async function playRealSessionReplay({ title, beforeCommitId, steps }) {
    if (!Array.isArray(steps) || steps.length === 0) return;
    const lastStepCommitId = [...steps].reverse().find((s) => s.commitId)?.commitId ?? null;
    await replayEngine.play(steps, {
      title,
      onStart: async () => {
        if (beforeCommitId && onApplySnapshotPreview) {
          const beforeJson = await fetchSnapshotByCommitId(beforeCommitId);
          if (beforeJson) await onApplySnapshotPreview(beforeJson);
        }
      },
      onStep: async (step) => {
        if (!onApplySnapshotPreview) return;
        if (step.snapshotJson) {
          await onApplySnapshotPreview(step.snapshotJson);
          return;
        }
        if (step.commitId) {
          const snapJson = await fetchSnapshotByCommitId(step.commitId);
          if (snapJson) await onApplySnapshotPreview(snapJson);
        }
      },
      onEnd: async () => {
        if (lastStepCommitId && onApplySnapshotPreview) {
          const endJson = await fetchSnapshotByCommitId(lastStepCommitId);
          if (endJson) await onApplySnapshotPreview(endJson);
        }
      }
    });
  }

  // Chat & Approvals
  function renderQuickPrompts() {
    if (!quickPromptsEl) return;
    quickPromptsEl.innerHTML = '';
    if (chatHistory.length > 0) return;

    for (const text of meta.quickPrompts) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'quick-chip';
      btn.textContent = text;
      btn.addEventListener('click', () => {
        if (chatInputEl) chatInputEl.value = text;
        void sendChatMessage();
      });
      quickPromptsEl.appendChild(btn);
    }
  }

  function renderChatMessages() {
    if (!chatMessagesEl) return;
    chatMessagesEl.innerHTML = '';
    if (chatHistory.length === 0) {
      const welcome = document.createElement('div');
      welcome.className = 'chat-welcome';
      welcome.innerHTML = `
        <div class="chat-welcome-icon">${meta.icon}</div>
        <div class="chat-welcome-title">${escapeHtml(t('chat.welcomeTitle', { app: meta.name }))}</div>
        <div class="chat-welcome-sub">${escapeHtml(t('chat.welcomeSub'))}</div>
      `;
      const demoBtn = document.createElement('button');
      demoBtn.type = 'button';
      demoBtn.className = 'chat-replay-btn wb-mt-12';
      demoBtn.textContent = t('replay.demoBtn');
      demoBtn.addEventListener('click', () => {
        replayEngine.play(replayEngine.buildDemoFrames(), {
          title: t('replay.demoTitle', { app: meta.name }),
          onStep: onReplayNavigate ? async (f) => { await onReplayNavigate(f); } : null
        });
      });
      welcome.appendChild(demoBtn);
      chatMessagesEl.appendChild(welcome);
      renderQuickPrompts();
      return;
    }

    if (quickPromptsEl) quickPromptsEl.innerHTML = '';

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
          void playRealSessionReplay({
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
        desc.className = 'inline-confirm-desc';
        desc.textContent = msg.pendingApproval.summary || '';

        const actions = document.createElement('div');
        actions.className = 'inline-confirm-actions';

        const btnAllow = document.createElement('button');
        btnAllow.type = 'button';
        btnAllow.className = 'btn-rev-accept';
        btnAllow.textContent = t('chat.allow');
        btnAllow.addEventListener('click', async () => {
          msg.approvalResolved = true;
          renderChatMessages();
          await decideApproval(msg.pendingApproval.approvalId, true);
          await resumeApprovedTool(msg.pendingApproval);
        });

        const btnCancel = document.createElement('button');
        btnCancel.type = 'button';
        btnCancel.className = 'btn-rev-reject';
        btnCancel.textContent = t('common.cancel');
        btnCancel.addEventListener('click', async () => {
          msg.approvalResolved = true;
          chatHistory.push({ role: 'assistant', content: t('chat.cancelled') });
          renderChatMessages();
          await decideApproval(msg.pendingApproval.approvalId, false);
        });

        actions.append(btnAllow, btnCancel);
        card.append(title, desc, actions);
        row.appendChild(card);
      }

      chatMessagesEl.appendChild(row);
    }

    chatMessagesEl.scrollTop = chatMessagesEl.scrollHeight;
  }

  async function resumeApprovedTool(pending) {
    const cfg = loadModelConfig();
    chatHistory.push({ role: 'assistant', content: t('chat.executingApproved') });
    const idx = chatHistory.length - 1;
    renderChatMessages();

    try {
      const res = await fetch('/api/agent/chat', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId,
          branchId,
          documentId: currentDocId,
          activeKind: kind,
          baseUrl: cfg.baseUrl,
          apiKey: cfg.apiKey,
          model: cfg.model,
          messages: chatHistory.filter((m) => !m.isError).slice(0, -1).map((m) => ({ role: m.role, content: m.content })),
          approvedToolCall: {
            approvalId: pending.approvalId,
            toolName: pending.toolName,
            argumentsJson: pending.argumentsJson
          }
        })
      });
      const data = await res.json();
      if (!res.ok) {
        chatHistory[idx] = { role: 'assistant', content: data.error || `HTTP ${res.status}`, isError: true };
      } else {
        chatHistory[idx] = {
          role: 'assistant',
          content: data.reply || t('chat.stepDone'),
          steps: data.steps ?? [],
          pendingApproval: data.pendingApproval ?? null
        };
        await refreshTimeline();
        await refreshApprovals();
      }
    } catch (err) {
      chatHistory[idx] = { role: 'assistant', content: err instanceof Error ? err.message : String(err), isError: true };
    } finally {
      renderChatMessages();
    }
  }

  async function sendChatMessage() {
    if (isChatBusy || !chatInputEl) return;
    const text = chatInputEl.value.trim();
    if (!text) return;

    const cfg = loadModelConfig();
    if (!cfg.baseUrl || !cfg.model) {
      chatHistory.push({ role: 'user', content: text });
      chatHistory.push({ role: 'assistant', content: t('chat.noModelHint') });
      chatInputEl.value = '';
      renderChatMessages();
      openSettingsModal();
      return;
    }

    isChatBusy = true;
    if (btnSendChat) btnSendChat.disabled = true;
    chatInputEl.value = '';
    chatHistory.push({ role: 'user', content: text });
    const thinkingIdx = chatHistory.length;
    chatHistory.push({ role: 'assistant', content: t('chat.thinking') });
    renderChatMessages();

    let beforeCommitId = null;
    try {
      const gRes = await fetch(`/api/git/graph?workspaceId=${encodeURIComponent(workspaceId)}&documentId=${encodeURIComponent(currentDocId)}&limit=1`);
      if (gRes.ok) {
        const gData = await gRes.json();
        beforeCommitId = gData.commits?.[0]?.commitId ?? null;
      }
    } catch { /* ignore */ }

    try {
      const res = await fetch('/api/agent/chat', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId,
          branchId,
          documentId: currentDocId,
          activeKind: kind,
          baseUrl: cfg.baseUrl,
          apiKey: cfg.apiKey,
          model: cfg.model,
          messages: chatHistory.slice(0, thinkingIdx).filter((m) => !m.isError).map((m) => ({ role: m.role, content: m.content }))
        })
      });
      const data = await res.json();
      if (!res.ok) {
        chatHistory[thinkingIdx] = { role: 'assistant', content: data.error || `HTTP ${res.status}`, isError: true };
      } else {
        const steps = data.steps ?? [];
        const replayTitle = `${text.slice(0, 22)}${text.length > 22 ? '…' : ''}`;
        if (steps.length > 0) {
          lastReplaySession = { title: replayTitle, beforeCommitId, steps };
        }
        chatHistory[thinkingIdx] = {
          role: 'assistant',
          content: data.reply || t('chat.stepDone'),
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
        content: err instanceof Error ? err.message : String(err),
        isError: true
      };
    } finally {
      isChatBusy = false;
      if (btnSendChat) btnSendChat.disabled = false;
      renderChatMessages();
    }
  }

  async function refreshApprovals() {
    try {
      const qs = new URLSearchParams({ workspaceId, status: 'pending' });
      const res = await fetch(`/api/approvals?${qs}`);
      if (!res.ok) return;
      const data = await res.json();
      const tickets = data.tickets ?? [];

      if (tickets.length === 0) {
        approvalSection?.classList.remove('visible');
        if (approvalList) approvalList.innerHTML = '';
        approvalBanner?.classList.remove('visible');
        if (approvalBanner) approvalBanner.innerHTML = '';
        return;
      }

      const top = tickets[0];
      if (approvalBanner) {
        approvalBanner.classList.add('visible');
        approvalBanner.innerHTML = `
          <div><strong>${escapeHtml(t('chat.needConfirmCount', { count: tickets.length }))}</strong>: ${escapeHtml(top.summary)}</div>
          <div class="wb-inline-actions">
            <button class="btn-rev-accept" data-banner-apr="yes" type="button">${escapeHtml(t('chat.allow'))}</button>
            <button class="btn-rev-reject" data-banner-apr="no" type="button">${escapeHtml(t('common.cancel'))}</button>
          </div>
        `;
        approvalBanner.querySelector('[data-banner-apr="yes"]')?.addEventListener('click', () => decideApproval(top.approvalId, true));
        approvalBanner.querySelector('[data-banner-apr="no"]')?.addEventListener('click', () => decideApproval(top.approvalId, false));
      }

      if (approvalSection && approvalList) {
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
          card.querySelector('[data-apr="yes"]')?.addEventListener('click', () => decideApproval(ticket.approvalId, true));
          card.querySelector('[data-apr="no"]')?.addEventListener('click', () => decideApproval(ticket.approvalId, false));
          approvalList.appendChild(card);
        }
      }
    } catch (err) {
      appendTrace('approval.err', { error: err instanceof Error ? err.message : String(err) });
    }
  }

  async function decideApproval(approvalId, approve) {
    await fetch(`/api/approvals/${encodeURIComponent(approvalId)}/decide`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ approve, note: approve ? 'Approved in workbench' : 'Rejected in workbench' })
    });
    await refreshApprovals();
  }

  // LayerFS Version Graph
  function describeSemanticDiffOp(op) {
    const path = String(op.path ?? '');
    const slideMatch = /^\/slides\/(\d+)\/shapes\/(\d+)\/(.+)/.exec(path);
    if (slideMatch) return { target: `Slide ${Number(slideMatch[1]) + 1} · Shape ${Number(slideMatch[2]) + 1}`, value: op.value };
    const hlMatch = /^\/highlights\/(\d+)/.exec(path);
    if (hlMatch) return { target: `PDF Highlight #${Number(hlMatch[1]) + 1}`, value: op.value };
    return { target: path || 'Change', value: op.value };
  }

  async function refreshTimeline() {
    if (!timelineList) return null;
    const mySeq = ++timelineSeq;
    const qs = new URLSearchParams({ workspaceId, documentId: currentDocId, limit: '60' });
    const res = await fetch(`/api/git/graph?${qs}`);
    if (!res.ok || mySeq !== timelineSeq) return null;
    const graph = await res.json();
    if (mySeq !== timelineSeq) return null;

    const branches = graph.branches ?? [];
    const branchIds = branches.length > 0 ? branches.map((b) => b.branchId) : [branchId];
    if (!branchIds.includes(branchId)) branchIds.unshift(branchId);
    if (branchSelect) {
      branchSelect.innerHTML = branchIds
        .map((b) => `<option value="${escapeHtml(b)}"${b === branchId ? ' selected' : ''}>${escapeHtml(b === 'main' ? t('history.mainBranch') : b)}</option>`)
        .join('');
    }

    selectedDiffCommits.length = 0;
    if (btnDiff) btnDiff.disabled = true;

    renderLayerFsGitGraph({
      container: timelineList,
      graph,
      activeBranchId: branchId,
      selectedDiffCommits,
      onSelectionChange: (count) => { if (btnDiff) btnDiff.disabled = count !== 2; },
      onRestore: async (commit, titleLabel, timeLabel) => {
        if (!window.confirm(t('history.confirmRestore', { title: titleLabel, time: timeLabel }))) return;
        const rbRes = await fetch('/api/git/rollback', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ workspaceId, branchId, targetCommitId: commit.commitId })
        });
        appendTrace('layer.restore', { ok: rbRes.ok });
        if (rbRes.ok) {
          await onLoadDocument(currentDocId, true);
          showToast(t('wb.toast.saved'), 'success');
        }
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
          onBranchChanged(branchId);
          await refreshTimeline();
        } else {
          const err = await brRes.json();
          showToast(t('wb.toast.failed', { error: err.error || brRes.status }), 'error');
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
              frames.push({
                friendlyLabel: `${op.op === 'add' ? t('history.diffAdd') : op.op === 'remove' ? t('history.diffRemove') : t('history.diffReplace')} ${desc.target}`,
                phase: 'executing',
                targetAnchor: desc.target
              });
            }
          }
        }
        const toPlay = frames.length > 0 ? frames : replayEngine.buildDemoFrames();
        await replayEngine.play(toPlay, {
          title: t('replay.commitTitle', { title: titleLabel }),
          onStep: onReplayNavigate ? async (f) => { await onReplayNavigate(f); } : null
        });
      }
    });

    return graph;
  }

  async function runCommitDiff() {
    if (selectedDiffCommits.length !== 2 || !diffPanel) return;
    const [c1, c2] = selectedDiffCommits;
    const qs = new URLSearchParams({ workspaceId, baseCommitId: c2, targetCommitId: c1 });
    const res = await fetch(`/api/git/diff?${qs}`);
    if (!res.ok) return;
    const diff = await res.json();

    diffPanel.classList.add('visible');
    if (!diff.ops || diff.ops.length === 0) {
      diffPanel.innerHTML = `<div class="drawer-sub">${escapeHtml(t('history.diffTitle', { count: 0 }))}</div>`;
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
      <div class="wb-diff-head">
        <strong>${escapeHtml(t('history.diffTitle', { count: diff.changeCount }))}</strong>
        <button id="btn-close-diff" class="icon-close" type="button">✕</button>
      </div>
      ${rows}
    `;
    diffPanel.querySelector('#btn-close-diff')?.addEventListener('click', () => diffPanel.classList.remove('visible'));
  }

  // Standalone WebSocket Bridge (zero dependency on UniverCanvasBridge)
  const bridge = new StandaloneCanvasBridge({
    workspaceId,
    onStatusChange: (online, text) => {
      wsDot?.classList.toggle('online', online);
      if (wsStatus) {
        wsStatus.textContent = online
          ? t('topbar.sync.online')
          : text === 'Connecting...' ? t('topbar.sync.connecting') : t('topbar.sync.reconnecting');
      }
    },
    onTrace: appendTrace,
    onCursorChange: (cursorEvt) => replayEngine.animateLivePointer(cursorEvt),
    onCursorsSync: (payload) => replayEngine.syncCursors(payload?.cursors ?? []),
    onSnapshotCommitted: async () => { await refreshTimeline(); },
    onApprovalRequested: async () => { await refreshApprovals(); },
    ...onWsEvents
  });

  // Bind UI events
  btnLangTopbar?.addEventListener('click', () => toggleLocale());
  window.addEventListener('oas:locale-change', () => {
    meta = getAppMeta(kind);
    document.title = t('site.title.app', { appName: meta.name });
    if (dropSubHint) dropSubHint.textContent = meta.dropHint;
    if (wsStatus) {
      wsStatus.textContent = wsDot?.classList.contains('online') ? t('topbar.sync.online') : t('topbar.sync.connecting');
    }
    updateModelBadge();
    updateAssistantContext();
    renderChatMessages();
    void refreshTimeline();
    void refreshSkillsQuickList();
    renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    onLocaleChanged();
  });

  btnToggleRight?.addEventListener('click', () => {
    const collapsed = layoutEl?.classList.toggle('right-collapsed');
    btnToggleRight.classList.toggle('active', !collapsed);
    setTimeout(() => window.dispatchEvent(new Event('resize')), 60);
  });

  resizerRight?.addEventListener('mousedown', (e) => {
    e.preventDefault();
    resizerRight.classList.add('dragging');
    const onMove = (ev) => {
      const width = window.innerWidth - ev.clientX - 10;
      const clamped = Math.max(300, Math.min(540, Math.round(width)));
      document.documentElement.style.setProperty('--right-w', `${clamped}px`);
    };
    const onUp = () => {
      resizerRight.classList.remove('dragging');
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      window.removeEventListener('blur', onUp);
      window.dispatchEvent(new Event('resize'));
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
    window.addEventListener('blur', onUp);
  });

  btnOpenSettings?.addEventListener('click', openSettingsModal);
  btnModelBadge?.addEventListener('click', openSettingsModal);
  btnCloseSettings?.addEventListener('click', closeSettingsModal);
  btnCancelSettings?.addEventListener('click', closeSettingsModal);
  settingsModal?.addEventListener('click', (e) => { if (e.target === settingsModal) closeSettingsModal(); });
  settingsModal?.querySelectorAll('.preset-chip').forEach((chip) => {
    chip.addEventListener('click', () => {
      const preset = MODEL_PRESETS[chip.dataset.preset];
      if (!preset) return;
      if (cfgBaseUrl) cfgBaseUrl.value = preset.baseUrl;
      if (cfgModel) cfgModel.value = preset.model;
      if (cfgStatusMsg) cfgStatusMsg.textContent = t('settings.presetFilled', { name: chip.textContent });
    });
  });
  btnSaveSettings?.addEventListener('click', () => {
    saveModelConfig({
      baseUrl: cfgBaseUrl?.value.trim() || '',
      apiKey: cfgApiKey?.value.trim() || '',
      model: cfgModel?.value.trim() || ''
    });
    closeSettingsModal();
  });

  btnSendChat?.addEventListener('click', () => void sendChatMessage());
  chatInputEl?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      void sendChatMessage();
    }
  });
  btnClearChat?.addEventListener('click', () => {
    chatHistory = [];
    renderChatMessages();
  });

  btnOpenSkillsDrawer?.addEventListener('click', () => skillsPanel.open());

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

  btnReplayLast?.addEventListener('click', () => {
    if (lastReplaySession && lastReplaySession.steps.length > 0) {
      void playRealSessionReplay(lastReplaySession);
    } else {
      replayEngine.play(replayEngine.buildDemoFrames(), {
        title: t('replay.demoTitle', { app: meta.name }),
        onStep: onReplayNavigate ? async (f) => { await onReplayNavigate(f); } : null
      });
    }
  });
  btnReplayDemo?.addEventListener('click', () => {
    replayEngine.play(replayEngine.buildDemoFrames(), {
      title: t('replay.demoTitle', { app: meta.name }),
      onStep: onReplayNavigate ? async (f) => { await onReplayNavigate(f); } : null
    });
  });

  branchSelect?.addEventListener('change', async () => {
    branchId = branchSelect.value || 'main';
    onBranchChanged(branchId);
    await onLoadDocument(currentDocId, true);
    await refreshTimeline();
  });

  btnNewBranch?.addEventListener('click', async () => {
    const name = window.prompt(t('history.promptNewBranch'));
    if (!name || !name.trim()) return;
    const res = await fetch('/api/git/branch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, newBranchId: name.trim(), sourceBranchId: branchId })
    });
    if (res.ok) {
      branchId = name.trim();
      onBranchChanged(branchId);
      await refreshTimeline();
    } else {
      const payload = await res.json();
      showToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
    }
  });

  btnSnapshot?.addEventListener('click', () => {
    showToast(t('history.autoSavedHint'), 'success');
  });
  btnDiff?.addEventListener('click', () => void runCommitDiff());

  btnUpload?.addEventListener('click', () => fileUploadInput?.click());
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
    await onLoadDocument(currentDocId, true);
    updateAssistantContext();
    await refreshTimeline();
  });

  let dragDepth = 0;
  canvasStageEl?.addEventListener('dragenter', (e) => {
    if (e.dataTransfer?.types?.includes('Files')) {
      e.preventDefault();
      dragDepth++;
      dropOverlay?.classList.add('visible');
    }
  });
  canvasStageEl?.addEventListener('dragover', (e) => {
    if (e.dataTransfer?.types?.includes('Files')) e.preventDefault();
  });
  canvasStageEl?.addEventListener('dragleave', () => {
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) dropOverlay?.classList.remove('visible');
  });
  canvasStageEl?.addEventListener('drop', async (e) => {
    e.preventDefault();
    dragDepth = 0;
    dropOverlay?.classList.remove('visible');
    const file = e.dataTransfer?.files?.[0];
    if (file) await handleFileUpload(file);
  });

  window.addEventListener('resize', () => replayEngine.refreshCursorPositions());

  // Initial load of cursors
  async function loadInitialCursors() {
    try {
      const res = await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`);
      if (!res.ok) return;
      const data = await res.json();
      replayEngine.syncCursors(data.cursors ?? []);
    } catch { /* ignore */ }
  }

  updateModelBadge();
  renderChatMessages();
  renderCursorPresencePanel([], true);
  bridge.connect();
  void refreshApprovals();
  void syncActiveKind();
  void loadInitialCursors();
  void refreshSkillsQuickList();

  return {
    getState: () => ({ workspaceId, branchId, documentId: currentDocId }),
    setDocumentId: (id) => { currentDocId = id; },
    appendTrace,
    showToast,
    refreshTimeline,
    refreshDocumentCatalog,
    switchRightTab,
    replayEngine,
    dispatchAiPrompt: (promptText) => {
      switchRightTab('ai');
      if (chatInputEl) {
        chatInputEl.value = promptText;
        void sendChatMessage();
      }
    }
  };
}
