import {
  createUniver,
  LocaleType,
  mergeLocales,
  UniverSheetsCorePreset,
  UniverPresetSheetsCoreZhCN
} from './vendor/univer-sheets-bundle.mjs';
import { UniverCanvasBridge } from './univer-bridge.js?v=2.1.1';
import { WordRevisionViewer } from './adapters/word-viewer.js?v=2.1.1';
import { PdfCanvasViewer } from './adapters/pdf-viewer.js?v=2.1.1';
import { PptDeckViewer } from './adapters/ppt-viewer.js?v=2.1.1';
import { AgentMotionReplayEngine } from './replay-engine.js?v=2.1.1';
import { renderLayerFsGitGraph } from './git-layer-graph.js?v=2.1.1';
import { SkillsPanelController } from './skills-panel.js?v=2.1.1';
import { t, getLocale, toggleLocale, applyI18nToDom } from './i18n.js?v=2.1.1';

function getAppMeta(kind) {
  const base = {
    excel: { icon: '📊', tone: 'tone-excel', accept: '.xlsx,.xlsm', defaultDocId: 'fin-model-01' },
    word: { icon: '📝', tone: 'tone-word', accept: '.docx', defaultDocId: 'report-q4-01' },
    pdf: { icon: '📑', tone: 'tone-pdf', accept: '.pdf', defaultDocId: 'filing-q4-01' },
    ppt: { icon: '📽', tone: 'tone-ppt', accept: '.pptx', defaultDocId: 'deck-q4-01' }
  }[kind];
  if (!base) return null;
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

const VALID_APPS = new Set(['excel', 'word', 'pdf', 'ppt']);

const MODEL_CFG_KEY = 'oas.modelConfig.v1';
const MODEL_PRESETS = {
  ollama: { baseUrl: 'http://localhost:11434/v1', apiKey: '', model: 'qwen2.5:14b' },
  deepseek: { baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat' },
  openai: { baseUrl: 'https://api.openai.com/v1', apiKey: '', model: 'gpt-4o-mini' },
  siliconflow: { baseUrl: 'https://api.siliconflow.cn/v1', apiKey: '', model: 'Qwen/Qwen2.5-72B-Instruct' }
};

const params = new URLSearchParams(location.search);
const requestedApp = (params.get('app') || params.get('mode') || '').toLowerCase();
if (requestedApp === 'excel' || requestedApp === 'word') {
  const forward = new URLSearchParams();
  for (const key of ['workspace', 'doc', 'branch', 'lang']) {
    const val = params.get(key);
    if (val) forward.set(key, val);
  }
  const qs = forward.toString();
  location.replace(`/${requestedApp}${qs ? `?${qs}` : ''}`);
}
const appKind = VALID_APPS.has(requestedApp) ? requestedApp : null;

const launcherEl = document.getElementById('app-launcher');
const layoutEl = document.getElementById('studio-layout');

applyI18nToDom(document);
document.getElementById('btn-lang-launcher')?.addEventListener('click', () => {
  toggleLocale();
  document.title = t('site.title');
});
document.getElementById('btn-lang-topbar')?.addEventListener('click', () => toggleLocale());

if (!appKind) {
  document.title = t('site.title');
  launcherEl.style.display = 'flex';
  layoutEl.style.display = 'none';
} else {
  launcherEl.style.display = 'none';
  layoutEl.style.display = 'flex';
  bootIndependentApp(appKind);
}

function bootIndependentApp(kind) {
  let meta = getAppMeta(kind);
  document.title = t('site.title.app', { appName: meta.name });

  const workspaceId = params.get('workspace') || `studio-${kind}`;
  let currentDocId = params.get('doc') || meta.defaultDocId;
  let branchId = params.get('branch') || 'main';

  const selectedDiffCommits = [];
  let chatHistory = [];
  let lastReplaySession = null; // { title, beforeCommitId, steps }
  let isChatBusy = false;
  let timelineSeq = 0;

  const wsLabel = document.getElementById('ws-label');
  const wsDot = document.getElementById('ws-dot');
  const wsStatus = document.getElementById('ws-status');
  const appIdIcon = document.getElementById('app-identity-icon');
  const appIdName = document.getElementById('app-identity-name');
  const approvalBanner = document.getElementById('approval-banner');
  const dropOverlay = document.getElementById('drop-overlay');
  const dropSubHint = document.getElementById('drop-sub-hint');
  const historyDrawer = document.getElementById('history-drawer');
  const btnToggleHistory = document.getElementById('btn-toggle-history');
  const btnCloseHistory = document.getElementById('btn-close-history');
  const btnToggleSkills = document.getElementById('btn-toggle-skills');
  const btnToggleCursors = document.getElementById('btn-toggle-cursors');
  const cursorCountBadge = document.getElementById('cursor-count-badge');
  const cursorPanel = document.getElementById('cursor-presence-panel');
  const cursorPanelCount = document.getElementById('cursor-panel-count');
  const cursorPresenceList = document.getElementById('cursor-presence-list');
  const btnCloseCursors = document.getElementById('btn-close-cursors');
  const btnCursorVisibility = document.getElementById('btn-cursor-visibility');
  const btnCursorDemo = document.getElementById('btn-cursor-demo');
  const btnCursorClear = document.getElementById('btn-cursor-clear');
  const btnReplayLast = document.getElementById('btn-replay-last');
  const timelineList = document.getElementById('timeline-list');
  const traceList = document.getElementById('trace-list');
  const approvalSection = document.getElementById('approval-section');
  const approvalList = document.getElementById('approval-list');
  const diffPanel = document.getElementById('diff-panel');
  const branchSelect = document.getElementById('branch-select');
  const btnNewBranch = document.getElementById('btn-new-branch');
  const btnDiff = document.getElementById('btn-diff');
  const btnSnapshot = document.getElementById('btn-snapshot');
  const btnUpload = document.getElementById('btn-upload');
  const btnExportDoc = document.getElementById('btn-export-doc');
  const btnToggleRight = document.getElementById('btn-toggle-right');
  const btnOpenSettings = document.getElementById('btn-open-settings');
  const fileUploadInput = document.getElementById('file-upload-input');
  const docSelect = document.getElementById('doc-select');
  const canvasStageEl = document.getElementById('canvas-stage');
  const importTopBar = document.getElementById('import-top-bar');
  const importTopFill = document.getElementById('import-top-fill');
  const importLoadingOverlay = document.getElementById('import-loading-overlay');
  const importLoadingIcon = document.getElementById('import-loading-icon');
  const importLoadingTitle = document.getElementById('import-loading-title');
  const importLoadingMeta = document.getElementById('import-loading-meta');
  const importProgressFill = document.getElementById('import-progress-fill');
  const importStageText = document.getElementById('import-stage-text');
  const importPercentText = document.getElementById('import-percent-text');
  const studioToast = document.getElementById('studio-toast');
  let toastTimer = null;

  function formatFileSize(bytes) {
    if (!Number.isFinite(bytes) || bytes <= 0) return '';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  function showToast(text, tone = 'success') {
    if (!studioToast) return;
    clearTimeout(toastTimer);
    studioToast.textContent = text;
    studioToast.className = `studio-toast visible tone-${tone}`;
    toastTimer = setTimeout(() => {
      studioToast.classList.remove('visible');
    }, 3200);
  }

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
      // Markdown table detection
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

      // Unordered list
      if (/^\s*[-*•]\s+/.test(line)) {
        const items = [];
        while (i < lines.length && /^\s*[-*•]\s+/.test(lines[i])) {
          items.push(`<li>${formatInline(lines[i].replace(/^\s*[-*•]\s+/, ''))}</li>`);
          i++;
        }
        htmlParts.push(`<ul class="md-list">${items.join('')}</ul>`);
        continue;
      }

      // Heading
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

  const assistantContextPill = document.getElementById('assistant-context-pill');
  const btnModelBadge = document.getElementById('btn-model-badge');
  const btnClearChat = document.getElementById('btn-clear-chat');
  const chatMessagesEl = document.getElementById('chat-messages');
  const quickPromptsEl = document.getElementById('chat-quick-prompts');
  const chatInputEl = document.getElementById('chat-input');
  const btnSendChat = document.getElementById('btn-send-chat');

  const settingsModal = document.getElementById('settings-modal');
  const btnCloseSettings = document.getElementById('btn-close-settings');
  const btnCancelSettings = document.getElementById('btn-cancel-settings');
  const btnSaveSettings = document.getElementById('btn-save-settings');
  const cfgBaseUrl = document.getElementById('cfg-base-url');
  const cfgApiKey = document.getElementById('cfg-api-key');
  const cfgModel = document.getElementById('cfg-model');
  const cfgStatusMsg = document.getElementById('cfg-status-msg');

  const paneMap = {
    excel: document.getElementById('univer-app'),
    word: document.getElementById('word-app'),
    pdf: document.getElementById('pdf-app'),
    ppt: document.getElementById('ppt-app')
  };

  wsLabel.textContent = workspaceId;
  appIdIcon.textContent = meta.icon;
  appIdIcon.className = `app-id-icon ${meta.tone}`;
  appIdName.textContent = meta.name;
  fileUploadInput.accept = meta.accept;
  btnExportDoc.textContent = meta.exportLabel;
  dropSubHint.textContent = meta.dropHint;

  for (const [k, el] of Object.entries(paneMap)) {
    el.classList.toggle('visible', k === kind);
  }

  let activeSkillName = null;
  const skillsPanel = new SkillsPanelController({
    mountTarget: document.body,
    appKind: kind,
    getLocale,
    t,
    onSelectSkill: (name) => {
      activeSkillName = name || null;
      if (name && chatInputEl && !chatInputEl.value.trim().startsWith(`/${name}`)) {
        chatInputEl.value = `/${name} ${chatInputEl.value}`.trimStart();
        chatInputEl.focus();
      }
    }
  });
  btnToggleSkills?.addEventListener('click', () => skillsPanel.toggle());
  if (chatInputEl && typeof skillsPanel.attachSlashAutocomplete === 'function') {
    skillsPanel.attachSlashAutocomplete(chatInputEl, {
      onSelectSkill: (name) => {
        activeSkillName = name || null;
      }
    });
  }

  let followingCursorId = null;

  let univerAPI = null;
  let wordViewer = null;
  let pdfViewer = null;
  let pptViewer = null;

  const replayEngine = new AgentMotionReplayEngine({
    stageEl: canvasStageEl,
    pointerEl: document.getElementById('agent-ghost-pointer'),
    rippleEl: document.getElementById('agent-ripple'),
    replayBarEl: document.getElementById('replay-bar'),
    cursorsLayerEl: document.getElementById('agent-cursors-layer'),
    getWorkbookSnapshot: () => univerAPI?.getActiveWorkbook()?.save() ?? null,
    getActiveSheetName: () => univerAPI?.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
    onCursorsUpdated: (cursors, overlayVisible) => renderCursorPresencePanel(cursors, overlayVisible),
    appKind: kind
  });

  function jumpToCursor(cursor) {
    if (!cursor) return;
    if (kind === 'excel' && univerAPI) {
      const wb = univerAPI.getActiveWorkbook();
      if (wb) {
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
    }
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

    const activeSheet = univerAPI?.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null;
    for (const c of list) {
      const isFollowing = followingCursorId === c.cursorId;
      const isOtherSheet = Boolean(kind === 'excel' && c.sheetName && activeSheet && c.sheetName !== activeSheet);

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
      nameWrap.appendChild(dot);
      nameWrap.appendChild(nameEl);

      const phasePill = document.createElement('span');
      phasePill.className = 'cursor-phase-pill';
      phasePill.dataset.phase = c.phase || 'reading';
      phasePill.textContent = t(`cursors.phase.${c.phase || 'reading'}`);
      top.appendChild(nameWrap);
      top.appendChild(phasePill);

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

      foot.appendChild(anchor);
      foot.appendChild(followBtn);

      card.appendChild(top);
      if (status.textContent) card.appendChild(status);
      card.appendChild(foot);
      cursorPresenceList.appendChild(card);

      if (isFollowing) {
        jumpToCursor(c);
      }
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

  if (kind === 'excel') {
    const created = createUniver({
      locale: LocaleType.ZH_CN,
      locales: { [LocaleType.ZH_CN]: mergeLocales(UniverPresetSheetsCoreZhCN) },
      presets: [UniverSheetsCorePreset({ container: 'univer-app' })]
    });
    univerAPI = created.univerAPI;
    univerAPI.createWorkbook({
      id: currentDocId,
      name: 'Q4 财务销售汇总',
      sheetOrder: ['sheet-1'],
      sheets: {
        'sheet-1': {
          id: 'sheet-1',
          name: '销售统计',
          cellData: {
            0: { 0: { v: '区域' }, 1: { v: 'Q3 销售额' }, 2: { v: 'Q4 销售额' }, 3: { v: '环比增长' } },
            1: { 0: { v: '华北区' }, 1: { v: 1200 }, 2: { v: 1560 }, 3: { f: '=(C2-B2)/B2' } },
            2: { 0: { v: '华南区' }, 1: { v: 980 }, 2: { v: 1120 }, 3: { f: '=(C3-B3)/B3' } }
          }
        }
      }
    });
  } else if (kind === 'word') {
    wordViewer = new WordRevisionViewer({
      container: paneMap.word,
      workspaceId,
      branchId,
      documentId: currentDocId,
      onTrace: appendTrace,
      onMutated: () => refreshTimeline()
    });
  } else if (kind === 'pdf') {
    pdfViewer = new PdfCanvasViewer({
      container: paneMap.pdf,
      workspaceId,
      branchId,
      documentId: currentDocId,
      onTrace: appendTrace,
      onMutated: () => refreshTimeline()
    });
  } else if (kind === 'ppt') {
    pptViewer = new PptDeckViewer({
      container: paneMap.ppt,
      workspaceId,
      branchId,
      documentId: currentDocId,
      onTrace: appendTrace,
      onMutated: () => refreshTimeline()
    });
  }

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
    cfgBaseUrl.value = cfg.baseUrl;
    cfgApiKey.value = cfg.apiKey;
    cfgModel.value = cfg.model;
    cfgStatusMsg.textContent = '配置仅保存在当前浏览器本地';
    settingsModal.classList.add('open');
  }

  function closeSettingsModal() {
    settingsModal.classList.remove('open');
  }

  function escapeHtml(text) {
    return String(text ?? '')
      .replaceAll('&', '&amp;')
      .replaceAll('<', '&lt;')
      .replaceAll('>', '&gt;')
      .replaceAll('"', '&quot;')
      .replaceAll("'", '&#39;');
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
    pre.style.marginTop = '3px';
    pre.style.whiteSpace = 'pre-wrap';
    pre.style.fontSize = '10px';
    pre.textContent = typeof detail === 'string' ? detail : JSON.stringify(detail);

    item.append(header, pre);
    traceList.prepend(item);
    while (traceList.children.length > 30) {
      traceList.lastElementChild.remove();
    }
  }

  function indexToColLetters(colIndex) {
    let n = colIndex + 1;
    let out = '';
    while (n > 0) {
      const rem = (n - 1) % 26;
      out = String.fromCharCode(65 + rem) + out;
      n = Math.floor((n - 1) / 26);
    }
    return out;
  }

  function describeSemanticDiffOp(op) {
    const path = String(op.path ?? '');
    const cellMatch = /^\/sheets\/([^/]+)\/cellData\/(\d+)\/(\d+)(?:\/(v|f))?/.exec(path);
    if (cellMatch) {
      const a1 = `${indexToColLetters(Number(cellMatch[3]))}${Number(cellMatch[2]) + 1}`;
      const prop = cellMatch[4] === 'f' ? '公式' : cellMatch[4] === 'v' ? '数值' : '单元格';
      return { target: `单元格 ${a1}（${prop}）`, value: op.value };
    }
    const slideMatch = /^\/slides\/(\d+)\/shapes\/(\d+)\/(.+)/.exec(path);
    if (slideMatch) return { target: `第 ${Number(slideMatch[1]) + 1} 页幻灯片`, value: op.value };
    const wordMatch = /^\/blocks\/(\d+)\/(.+)/.exec(path);
    if (wordMatch) return { target: `文档第 ${Number(wordMatch[1]) + 1} 段`, value: op.value };
    const hlMatch = /^\/highlights\/(\d+)/.exec(path);
    if (hlMatch) return { target: `PDF 批注 #${Number(hlMatch[1]) + 1}`, value: op.value };
    return { target: '内容变更', value: op.value };
  }

  function updateAssistantContext() {
    const selectedOpt = docSelect.options[docSelect.selectedIndex];
    const docLabel = selectedOpt ? selectedOpt.textContent : currentDocId;
    assistantContextPill.textContent = t('chat.focus', { doc: docLabel });
    renderQuickPrompts();
  }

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
    if (kind === 'excel' && bridge) {
      await bridge.applySnapshotFlickerFree(snapshotJson, { focusSheetName });
    } else if (kind === 'word' && wordViewer) {
      try { wordViewer.render(JSON.parse(snapshotJson)); } catch { /* ignore */ }
    } else if (kind === 'pdf' && pdfViewer) {
      try { await pdfViewer.applyOverlayUpdate({ documentId: currentDocId, overlay: JSON.parse(snapshotJson) }); } catch { /* ignore */ }
    } else if (kind === 'ppt' && pptViewer) {
      try { pptViewer.applyDeckProjection({ documentId: currentDocId, projection: JSON.parse(snapshotJson) }); } catch { /* ignore */ }
    }
  }

  async function playRealSessionReplay({ title, beforeCommitId, steps }) {
    if (!Array.isArray(steps) || steps.length === 0) return;

    // Capture current final visual state so stopping/finishing always restores cleanly
    let finalExcelSnapshot = null;
    if (kind === 'excel' && univerAPI) {
      const wb = univerAPI.getActiveWorkbook();
      if (wb) finalExcelSnapshot = JSON.stringify(wb.save());
    }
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
        if (kind === 'excel' && step.sheetName && univerAPI) {
          const wb = univerAPI.getActiveWorkbook();
          const targetSheet = wb?.getSheetByName(step.sheetName);
          if (targetSheet) wb.setActiveSheet(targetSheet);
        }
      },
      onEnd: async () => {
        if (finalExcelSnapshot && kind === 'excel') {
          await applyVisualPreviewSnapshot(finalExcelSnapshot);
        } else if (lastStepCommitId) {
          const endJson = await fetchSnapshotByCommitId(lastStepCommitId);
          if (endJson) await applyVisualPreviewSnapshot(endJson);
        }
      }
    });
  }

  function renderQuickPrompts() {
    quickPromptsEl.innerHTML = '';
    if (chatHistory.length > 0) return;

    for (const text of meta.quickPrompts) {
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
        <div class="chat-welcome-icon">${meta.icon}</div>
        <div class="chat-welcome-title">${escapeHtml(t('chat.welcomeTitle', { app: meta.name }))}</div>
        <div class="chat-welcome-sub">${escapeHtml(t('chat.welcomeSub'))}</div>
      `;
      const demoBtn = document.createElement('button');
      demoBtn.type = 'button';
      demoBtn.className = 'chat-replay-btn';
      demoBtn.style.marginTop = '12px';
      demoBtn.textContent = t('replay.demoBtn');
      demoBtn.addEventListener('click', () => {
        replayEngine.play(replayEngine.buildDemoFrames(), { title: t('replay.demoTitle', { app: meta.name }) });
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
          activeKinds: [kind],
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
        chatHistory[placeholderIdx] = { role: 'assistant', content: data.error || '执行失败', isError: true };
      } else {
        chatHistory[placeholderIdx] = { role: 'assistant', content: data.reply, steps: data.steps ?? [] };
        await refreshTimeline();
        await refreshApprovals();
        if (data.steps?.length) replayEngine.play(data.steps, { title: '刚刚完成的操作回放' });
      }
    } catch (err) {
      chatHistory[placeholderIdx] = {
        role: 'assistant',
        content: `执行时网络异常：${err instanceof Error ? err.message : String(err)}`,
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
      openSettingsModal();
      cfgStatusMsg.textContent = t('chat.noModelHint');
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
          activeKinds: [kind],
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
          content: data.error || '请求模型失败，请检查模型设置。',
          isError: true
        };
      } else {
        const steps = data.steps ?? [];
        const beforeCommitId = data.beforeCommitId ?? null;
        if (steps.length > 0) {
          lastReplaySession = {
            title: `重播：${text.slice(0, 18)}${text.length > 18 ? '…' : ''}`,
            beforeCommitId,
            steps
          };
        }
        chatHistory[thinkingIdx] = {
          role: 'assistant',
          content: data.reply || '已完成。',
          steps,
          beforeCommitId,
          replayTitle: `重播：${text.slice(0, 18)}${text.length > 18 ? '…' : ''}`,
          pendingApproval: data.pendingApproval ?? null
        };
        await refreshTimeline();
        await refreshApprovals();
      }
    } catch (err) {
      chatHistory[thinkingIdx] = {
        role: 'assistant',
        content: `连接助手服务失败：${err instanceof Error ? err.message : String(err)}`,
        isError: true
      };
    } finally {
      isChatBusy = false;
      btnSendChat.disabled = false;
      renderChatMessages();
    }
  }

  async function syncActiveKind() {
    try {
      await fetch('/api/workspace/active-kinds', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ workspaceId, documentKinds: [kind] })
      });
    } catch { /* ignore */ }
  }

  async function refreshDocumentCatalog() {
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
        const lockBadge = d.readOnlyLocked ? ' · 只读保护' : '';
        opt.textContent = `${d.displayName || d.documentId}${lockBadge}`;
        if (d.documentId === currentDocId) opt.selected = true;
        docSelect.appendChild(opt);
      }
      updateAssistantContext();
    } catch { /* ignore */ }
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
        <div><strong>需要您的确认（${tickets.length}）</strong>：${escapeHtml(top.summary)}</div>
        <div style="display:flex;gap:6px;flex-shrink:0;">
          <button class="btn-rev-accept" data-banner-apr="yes" type="button">允许执行</button>
          <button class="btn-rev-reject" data-banner-apr="no" type="button">取消</button>
        </div>
      `;
      approvalBanner.querySelector('[data-banner-apr="yes"]').addEventListener('click', () => decideApproval(top.approvalId, true));
      approvalBanner.querySelector('[data-banner-apr="no"]').addEventListener('click', () => decideApproval(top.approvalId, false));

      approvalSection.classList.add('visible');
      approvalList.innerHTML = '';
      for (const t of tickets) {
        const card = document.createElement('div');
        card.className = 'approval-card';
        card.innerHTML = `
          <div>${escapeHtml(t.summary)}</div>
          <div class="approval-actions">
            <button class="btn-rev-accept" data-apr="yes" type="button">允许执行</button>
            <button class="btn-rev-reject" data-apr="no" type="button">取消</button>
          </div>
        `;
        card.querySelector('[data-apr="yes"]').addEventListener('click', () => decideApproval(t.approvalId, true));
        card.querySelector('[data-apr="no"]').addEventListener('click', () => decideApproval(t.approvalId, false));
        approvalList.appendChild(card);
      }
    } catch (err) {
      appendTrace('approval.err', { error: err instanceof Error ? err.message : String(err) });
    }
  }

  async function decideApproval(approvalId, approve) {
    await fetch(`/api/approvals/${encodeURIComponent(approvalId)}/decide`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ approve, note: approve ? '用户在工作台允许' : '用户在工作台取消' })
    });
    await refreshApprovals();
  }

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
        if (!window.confirm(`确定将当前文档恢复到「${titleLabel}」（${timeLabel}）吗？`)) return;
        const rbRes = await fetch('/api/git/rollback', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ workspaceId, branchId, targetCommitId: commit.commitId })
        });
        appendTrace('layer.restore', { ok: rbRes.ok });
        await refreshTimeline();
      },
      onForkFromCommit: async (commit) => {
        const name = window.prompt('从该层分叉新轨道，请输入方案名称（例如 方案-B）：');
        if (!name || !name.trim()) return;
        const brRes = await fetch('/api/git/branch', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId,
            newBranchId: name.trim(),
            fromCommitId: commit.commitId
          })
        });
        if (brRes.ok) {
          branchId = name.trim();
          if (wordViewer) wordViewer.branchId = branchId;
          if (pdfViewer) pdfViewer.branchId = branchId;
          if (pptViewer) pptViewer.branchId = branchId;
          await refreshTimeline();
        } else {
          const err = await brRes.json();
          window.alert(err.error || '创建分叉轨道失败');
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
              const cellMatch = /单元格 ([A-Z]+\d+)/.exec(desc.target);
              frames.push({
                friendlyLabel: `${op.op === 'add' ? '新增' : op.op === 'remove' ? '删除' : '更新'} ${desc.target}`,
                phase: 'executing',
                targetAnchor: cellMatch ? cellMatch[1] : desc.target
              });
            }
          }
        }
        const toPlay = frames.length > 0 ? frames : replayEngine.buildDemoFrames();
        toggleHistoryDrawer(false);
        await replayEngine.play(toPlay, { title: `重播版本层「${titleLabel}」` });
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
      diffPanel.innerHTML = '<div class="drawer-sub">这两个版本层之间没有内容差异。</div>';
      return;
    }

    const rows = diff.ops.slice(0, 30).map((op) => {
      const desc = describeSemanticDiffOp(op);
      const cls = op.op === 'add' ? 'diff-add' : op.op === 'remove' ? 'diff-remove' : 'diff-replace';
      const opLabel = op.op === 'add' ? '新增' : op.op === 'remove' ? '删除' : '修改';
      const valStr = op.value === undefined ? '' : typeof op.value === 'object' ? JSON.stringify(op.value) : String(op.value);
      return `
        <div class="diff-item">
          <div><span class="diff-badge ${cls}">${opLabel}</span><strong>${escapeHtml(desc.target)}</strong></div>
          ${valStr ? `<div class="diff-val">${escapeHtml(valStr.slice(0, 140))}</div>` : ''}
        </div>
      `;
    }).join('');

    diffPanel.innerHTML = `
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
        <strong>层间差异（共 ${diff.changeCount} 处）</strong>
        <button id="btn-close-diff" class="icon-close" type="button">✕</button>
      </div>
      ${rows}
    `;
    diffPanel.querySelector('#btn-close-diff')?.addEventListener('click', () => diffPanel.classList.remove('visible'));
  }

  async function saveManualCheckpoint(message, forceKeyframe = true) {
    if (kind === 'excel' && univerAPI) {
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
      return;
    }
    window.alert('当前文档的每次修改已自动生成版本层。');
  }

  function uploadFormWithProgress(url, formData, onProgress) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', url, true);
      xhr.upload.addEventListener('progress', (e) => {
        if (e.lengthComputable && e.total > 0) {
          onProgress(e.loaded / e.total);
        }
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
        percent: 82
      });

      currentDocId = payload.document.documentId;
      if (kind === 'excel' && payload.univerSnapshotJson && bridge) {
        await bridge.applySnapshotFlickerFree(payload.univerSnapshotJson);
      } else if (kind === 'word' && wordViewer) {
        wordViewer.setDocument(currentDocId);
        await wordViewer.load();
      } else if (kind === 'pdf' && pdfViewer) {
        pdfViewer.setDocument(currentDocId);
        await pdfViewer.load(true);
      } else if (kind === 'ppt' && pptViewer) {
        pptViewer.setDocument(currentDocId);
        await pptViewer.load();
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
      await new Promise((r) => setTimeout(r, 340));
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
    if (kind === 'word') {
      window.open(`/api/word/export?documentId=${encodeURIComponent(currentDocId)}`, '_blank');
      return;
    }
    if (kind === 'pdf') {
      window.open(`/api/pdf/file?documentId=${encodeURIComponent(currentDocId)}`, '_blank');
      return;
    }
    if (kind === 'ppt') {
      window.open(`/api/ppt/export?documentId=${encodeURIComponent(currentDocId)}`, '_blank');
      return;
    }
    if (!univerAPI) return;
    const wb = univerAPI.getActiveWorkbook();
    if (!wb) return;
    const res = await fetch('/api/excel/export', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        documentId: currentDocId,
        univerJson: JSON.stringify(wb.save()),
        message: `导出表格 ${currentDocId}`
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      window.alert(payload.error || '导出表格失败');
      return;
    }
    window.open(payload.downloadUrl, '_blank');
  }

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
    onCursorChange: (cursorEvt) => {
      replayEngine.animateLivePointer(cursorEvt);
    },
    onCursorsSync: (payload) => {
      replayEngine.syncCursors(payload?.cursors ?? []);
    },
    onSnapshotCommitted: async () => { await refreshTimeline(); },
    onWordProjection: async ({ documentId, projection }) => {
      if (kind !== 'word' || !wordViewer) return;
      if (documentId) {
        currentDocId = documentId;
        wordViewer.setDocument(documentId);
      }
      if (projection) wordViewer.render(projection);
      replayEngine.animateLivePointer({ visible: true, phase: 'executing', label: '已更新文档修订内容' });
      setTimeout(() => replayEngine.animateLivePointer({ visible: false }), 1200);
      await refreshTimeline();
    },
    onPdfFocus: async (payload) => {
      if (kind !== 'pdf' || !pdfViewer) return;
      if (payload?.documentId) currentDocId = payload.documentId;
      await pdfViewer.applyFocusHighlight(payload);
      replayEngine.animateLivePointer({ visible: true, phase: 'reading', label: payload.statusLabel || '正在阅读 PDF 页面' });
    },
    onPdfOverlay: async (payload) => {
      if (kind !== 'pdf' || !pdfViewer) return;
      if (payload?.documentId) currentDocId = payload.documentId;
      await pdfViewer.applyOverlayUpdate(payload);
      replayEngine.animateLivePointer({ visible: true, phase: 'executing', label: '已添加高亮批注' });
      setTimeout(() => replayEngine.animateLivePointer({ visible: false }), 1200);
      await refreshTimeline();
    },
    onPptRender: async (payload) => {
      if (kind !== 'ppt' || !pptViewer) return;
      if (payload?.documentId) currentDocId = payload.documentId;
      pptViewer.applyDeckProjection(payload);
      replayEngine.animateLivePointer({ visible: true, phase: 'executing', label: '已更新幻灯片内容', anchor: payload.focusShapeId || '' });
      setTimeout(() => replayEngine.animateLivePointer({ visible: false }), 1200);
      await refreshTimeline();
    },
    onPptFocus: async (payload) => {
      if (kind !== 'ppt' || !pptViewer) return;
      if (payload?.documentId) currentDocId = payload.documentId;
      pptViewer.applyFocusShape(payload);
      replayEngine.animateLivePointer({ visible: true, phase: 'reading', label: payload.statusLabel || '正在阅读幻灯片', anchor: payload.shapeId || '' });
    },
    onPdfRenderPageImage: async (payload) => {
      if (kind !== 'pdf' || !pdfViewer || typeof pdfViewer.renderPageImageForRpc !== 'function') {
        return {
          status: 'canvas_unavailable',
          page_number: payload?.page_number ?? 1,
          fallback_hint: 'Open the PDF document in the Studio browser tab to capture a page image.'
        };
      }
      return await pdfViewer.renderPageImageForRpc(payload);
    },
    onApprovalRequested: async () => { await refreshApprovals(); }
  });

  function toggleCursorPanel(forceState) {
    if (!cursorPanel) return;
    const next = typeof forceState === 'boolean' ? forceState : !cursorPanel.classList.contains('open');
    cursorPanel.classList.toggle('open', next);
    btnToggleCursors?.classList.toggle('active', next);
    if (next) {
      historyDrawer?.classList.remove('open');
      btnToggleHistory?.classList.remove('active');
      renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    }
  }

  function toggleHistoryDrawer(forceState) {
    const next = typeof forceState === 'boolean' ? forceState : !historyDrawer.classList.contains('open');
    historyDrawer.classList.toggle('open', next);
    btnToggleHistory.classList.toggle('active', next);
    if (next) {
      toggleCursorPanel(false);
      refreshTimeline();
    }
  }

  window.addEventListener('oas:locale-change', () => {
    meta = getAppMeta(kind);
    document.title = t('site.title.app', { appName: meta.name });
    appIdName.textContent = meta.name;
    btnExportDoc.textContent = meta.exportLabel;
    dropSubHint.textContent = meta.dropHint;
    wsStatus.textContent = wsDot.classList.contains('online') ? t('topbar.sync.online') : t('topbar.sync.connecting');
    updateModelBadge();
    updateAssistantContext();
    renderChatMessages();
    refreshTimeline();
    renderCursorPresencePanel(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
    if (pptViewer?.projection) pptViewer.render(pptViewer.projection);
    if (wordViewer?.projection) wordViewer.render(wordViewer.projection);
    if (pdfViewer) pdfViewer.renderOverlay?.();
  });

  btnToggleHistory.addEventListener('click', () => toggleHistoryDrawer());
  btnCloseHistory.addEventListener('click', () => toggleHistoryDrawer(false));

  btnToggleCursors?.addEventListener('click', () => toggleCursorPanel());
  btnCloseCursors?.addEventListener('click', () => toggleCursorPanel(false));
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

  btnReplayLast.addEventListener('click', () => {
    if (lastReplaySession && lastReplaySession.steps.length > 0) {
      playRealSessionReplay(lastReplaySession);
    } else {
      replayEngine.play(replayEngine.buildDemoFrames(), { title: `${meta.name} 操作动画演示` });
    }
  });

  btnToggleRight.addEventListener('click', () => {
    const collapsed = layoutEl.classList.toggle('right-collapsed');
    btnToggleRight.classList.toggle('active', !collapsed);
    setTimeout(() => window.dispatchEvent(new Event('resize')), 60);
  });

  const resizerRight = document.getElementById('resizer-right');
  resizerRight?.addEventListener('mousedown', (e) => {
    e.preventDefault();
    resizerRight.classList.add('dragging');
    const onMove = (ev) => {
      const width = window.innerWidth - ev.clientX - 14;
      const clamped = Math.max(280, Math.min(540, Math.round(width)));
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

  btnOpenSettings.addEventListener('click', openSettingsModal);
  btnModelBadge.addEventListener('click', openSettingsModal);
  btnCloseSettings.addEventListener('click', closeSettingsModal);
  btnCancelSettings.addEventListener('click', closeSettingsModal);
  settingsModal.addEventListener('click', (e) => { if (e.target === settingsModal) closeSettingsModal(); });
  settingsModal.querySelectorAll('.preset-chip').forEach((chip) => {
    chip.addEventListener('click', () => {
      const preset = MODEL_PRESETS[chip.dataset.preset];
      if (!preset) return;
      cfgBaseUrl.value = preset.baseUrl;
      cfgModel.value = preset.model;
      cfgStatusMsg.textContent = t('settings.presetFilled', { name: chip.textContent });
    });
  });
  btnSaveSettings.addEventListener('click', () => {
    saveModelConfig({
      baseUrl: cfgBaseUrl.value.trim(),
      apiKey: cfgApiKey.value.trim(),
      model: cfgModel.value.trim()
    });
    closeSettingsModal();
  });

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
    if (wordViewer) { wordViewer.branchId = branchId; await wordViewer.load(); }
    if (pdfViewer) { pdfViewer.branchId = branchId; await pdfViewer.load(true); }
    if (pptViewer) { pptViewer.branchId = branchId; await pptViewer.load(); }
    await refreshTimeline();
  });

  btnNewBranch.addEventListener('click', async () => {
    const name = window.prompt('输入新分叉轨道名称（例如 备选方案-A）：');
    if (!name || !name.trim()) return;
    const res = await fetch('/api/git/branch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, newBranchId: name.trim(), sourceBranchId: branchId })
    });
    if (res.ok) {
      branchId = name.trim();
      if (wordViewer) wordViewer.branchId = branchId;
      if (pdfViewer) pdfViewer.branchId = branchId;
      if (pptViewer) pptViewer.branchId = branchId;
      await refreshTimeline();
    } else {
      const payload = await res.json();
      window.alert(payload.error || '创建分叉失败');
    }
  });

  btnSnapshot.addEventListener('click', () => {
    const note = window.prompt('为这个版本层写一句简短总结（可留空）：', '手动保存当前进度');
    if (note === null) return;
    saveManualCheckpoint(note.trim() || '手动保存版本层', true);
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
    if (kind === 'excel') {
      try {
        const res = await fetch(`/api/excel/snapshot?documentId=${encodeURIComponent(currentDocId)}`);
        if (res.ok) {
          const data = await res.json();
          await bridge.applySnapshotFlickerFree(data.snapshotJson);
        }
      } catch { /* ignore */ }
    } else if (kind === 'word' && wordViewer) {
      wordViewer.setDocument(currentDocId);
      await wordViewer.load();
    } else if (kind === 'pdf' && pdfViewer) {
      pdfViewer.setDocument(currentDocId);
      await pdfViewer.load(true);
    } else if (kind === 'ppt' && pptViewer) {
      pptViewer.setDocument(currentDocId);
      await pptViewer.load();
    }
    updateAssistantContext();
    await refreshTimeline();
  });

  updateModelBadge();
  renderChatMessages();
  renderCursorPresencePanel([], true);
  bridge.connect();
  refreshApprovals();
  syncActiveKind();
  loadInitialCursors();

  (async () => {
    if (kind === 'word' && wordViewer) await wordViewer.load();
    else if (kind === 'pdf' && pdfViewer) await pdfViewer.load();
    else if (kind === 'ppt' && pptViewer) await pptViewer.load();

    await refreshDocumentCatalog();
    const graph = await refreshTimeline();
    if (kind === 'excel' && (!graph || graph.commits.length === 0)) {
      await saveManualCheckpoint('Initial workbook', true);
    }
  })();
}
