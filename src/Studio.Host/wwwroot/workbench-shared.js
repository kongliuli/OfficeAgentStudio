// src/Studio.Host/wwwroot/workbench-shared.js
// Shared zero-build ES Module controllers for standalone ExcelAgent & WordAgent workbenches.
// Zero cross-product imports (no Univer, no Word/PDF/PPT viewers).

import { t, getLocale } from './i18n.js?v=2.1.1';
import { renderLayerFsGitGraph } from './git-layer-graph.js?v=2.1.1';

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

export function formatFileSize(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function renderSafeMarkdown(rawText) {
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

export function describeSemanticDiffOp(op) {
  const path = String(op.path ?? '');
  const cellMatch = /^\/sheets\/([^/]+)\/cellData\/(\d+)\/(\d+)(?:\/(v|f))?/.exec(path);
  if (cellMatch) {
    const a1 = `${indexToColLetters(Number(cellMatch[3]))}${Number(cellMatch[2]) + 1}`;
    const prop = cellMatch[4] === 'f'
      ? t('history.diffTarget.formula')
      : cellMatch[4] === 'v'
        ? t('history.diffTarget.value')
        : t('history.diffTarget.cellProp');
    return { target: t('history.diffTarget.cell', { a1, prop }), anchor: a1, value: op.value };
  }
  const wordMatch = /^\/blocks\/(\d+)\/(.+)/.exec(path);
  if (wordMatch) {
    return { target: t('history.diffTarget.wordBlock', { n: Number(wordMatch[1]) + 1 }), anchor: `p_${String(Number(wordMatch[1]) + 1).padStart(3, '0')}`, value: op.value };
  }
  return { target: t('history.diffTarget.generic'), anchor: '', value: op.value };
}

export function createTraceAppender(traceListEl) {
  return function appendTrace(tag, detail) {
    if (!traceListEl) return;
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
    traceListEl.prepend(item);
    while (traceListEl.children.length > 30) {
      traceListEl.lastElementChild.remove();
    }
  };
}

export function createToastController(toastEl) {
  let timer = null;
  return function showToast(text, tone = 'success') {
    if (!toastEl) return;
    clearTimeout(timer);
    toastEl.textContent = text;
    toastEl.className = `studio-toast visible tone-${tone}`;
    timer = setTimeout(() => {
      toastEl.classList.remove('visible');
    }, 3200);
  };
}

export function createImportLoadingController({
  overlayEl,
  topBarEl,
  topFillEl,
  iconEl,
  titleEl,
  metaEl,
  progressFillEl,
  stageTextEl,
  percentTextEl,
  appIcon
}) {
  return function setImportLoading({ visible, fileName, fileSize, stage, percent, done = false }) {
    if (!overlayEl) return;
    if (!visible) {
      overlayEl.classList.remove('visible', 'is-done');
      topBarEl?.classList.remove('visible');
      return;
    }
    overlayEl.classList.add('visible');
    overlayEl.classList.toggle('is-done', done);
    topBarEl?.classList.add('visible');
    if (iconEl) iconEl.textContent = done ? '✓' : appIcon;
    if (titleEl) titleEl.textContent = done ? t('import.done.title') : t('import.title');
    if (metaEl && fileName) {
      const sizeStr = formatFileSize(fileSize);
      metaEl.textContent = sizeStr ? `${fileName} · ${sizeStr}` : fileName;
    }
    if (stageTextEl && stage) stageTextEl.textContent = stage;
    const pct = Math.max(0, Math.min(100, Math.round(percent ?? 0)));
    if (percentTextEl) percentTextEl.textContent = `${pct}%`;
    if (progressFillEl) progressFillEl.style.width = `${pct}%`;
    if (topFillEl) topFillEl.style.width = `${pct}%`;
  };
}

export function uploadFormWithProgress(url, formData, onProgress) {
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

export function initModelSettingsModal({
  modalEl,
  btnOpen,
  btnModelBadge,
  btnClose,
  btnCancel,
  btnSave,
  cfgBaseUrl,
  cfgApiKey,
  cfgModel,
  cfgStatusMsg
}) {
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

  function saveModelConfig(cfg) {
    localStorage.setItem(MODEL_CFG_KEY, JSON.stringify(cfg));
    updateModelBadge();
  }

  function openModal(customStatus = null) {
    const cfg = loadModelConfig();
    cfgBaseUrl.value = cfg.baseUrl;
    cfgApiKey.value = cfg.apiKey;
    cfgModel.value = cfg.model;
    cfgStatusMsg.textContent = customStatus || t('settings.localNote');
    modalEl.classList.add('open');
  }

  function closeModal() {
    modalEl.classList.remove('open');
  }

  btnOpen?.addEventListener('click', () => openModal());
  btnModelBadge?.addEventListener('click', () => openModal());
  btnClose?.addEventListener('click', closeModal);
  btnCancel?.addEventListener('click', closeModal);
  modalEl?.addEventListener('click', (e) => {
    if (e.target === modalEl) closeModal();
  });
  modalEl?.querySelectorAll('.preset-chip').forEach((chip) => {
    chip.addEventListener('click', () => {
      const preset = MODEL_PRESETS[chip.dataset.preset];
      if (!preset) return;
      cfgBaseUrl.value = preset.baseUrl;
      cfgModel.value = preset.model;
      cfgStatusMsg.textContent = t('settings.presetFilled', { name: chip.textContent });
    });
  });
  btnSave?.addEventListener('click', () => {
    saveModelConfig({
      baseUrl: cfgBaseUrl.value.trim(),
      apiKey: cfgApiKey.value.trim(),
      model: cfgModel.value.trim()
    });
    closeModal();
  });

  updateModelBadge();
  return { loadModelConfig, updateModelBadge, openModal, closeModal };
}

export function createContextTabs({ tabsRoot, panelsRoot, defaultTab = 'chat', onTabChange = null }) {
  let activeTab = defaultTab;

  function setTab(tabId) {
    activeTab = tabId;
    tabsRoot.querySelectorAll('[data-tab]').forEach((btn) => {
      const isMatch = btn.dataset.tab === tabId;
      btn.classList.toggle('active', isMatch);
      btn.setAttribute('aria-selected', isMatch ? 'true' : 'false');
    });
    panelsRoot.querySelectorAll('[data-tab-panel]').forEach((panel) => {
      panel.classList.toggle('active', panel.dataset.tabPanel === tabId);
    });
    onTabChange?.(tabId);
  }

  tabsRoot.addEventListener('click', (ev) => {
    const btn = ev.target.closest('[data-tab]');
    if (!btn) return;
    setTab(btn.dataset.tab);
  });

  setTab(defaultTab);
  return { setTab, getTab: () => activeTab };
}

export function initRightPanelResizer(resizerEl) {
  resizerEl?.addEventListener('mousedown', (e) => {
    e.preventDefault();
    resizerEl.classList.add('dragging');
    const onMove = (ev) => {
      const width = window.innerWidth - ev.clientX - 12;
      const clamped = Math.max(280, Math.min(540, Math.round(width)));
      document.documentElement.style.setProperty('--right-w', `${clamped}px`);
    };
    const onUp = () => {
      resizerEl.classList.remove('dragging');
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      window.removeEventListener('blur', onUp);
      window.dispatchEvent(new Event('resize'));
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
    window.addEventListener('blur', onUp);
  });
}

export function createHistoryController({
  workspaceId,
  getDocumentId,
  getBranchId,
  setBranchId,
  timelineListEl,
  branchSelectEl,
  btnNewBranchEl,
  btnSnapshotEl,
  btnDiffEl,
  diffPanelEl,
  getCurrentSnapshotJson,
  onBranchSwitched,
  onRestored,
  onReplayCommit,
  onTrace,
  showToast
}) {
  const selectedDiffCommits = [];
  let timelineSeq = 0;

  async function refreshTimeline() {
    const mySeq = ++timelineSeq;
    const docId = getDocumentId();
    const qs = new URLSearchParams({ workspaceId, documentId: docId, limit: '60' });
    const res = await fetch(`/api/git/graph?${qs}`);
    if (!res.ok || mySeq !== timelineSeq) return null;
    const graph = await res.json();
    if (mySeq !== timelineSeq) return null;

    const currentBranch = getBranchId();
    const branches = graph.branches ?? [];
    const branchIds = branches.length > 0 ? branches.map((b) => b.branchId) : [currentBranch];
    if (!branchIds.includes(currentBranch)) branchIds.unshift(currentBranch);
    branchSelectEl.innerHTML = branchIds
      .map((b) => `<option value="${escapeHtml(b)}"${b === currentBranch ? ' selected' : ''}>${escapeHtml(b === 'main' ? t('history.mainBranch') : b)}</option>`)
      .join('');

    selectedDiffCommits.length = 0;
    if (btnDiffEl) btnDiffEl.disabled = true;

    renderLayerFsGitGraph({
      container: timelineListEl,
      graph,
      activeBranchId: currentBranch,
      selectedDiffCommits,
      onSelectionChange: (count) => {
        if (btnDiffEl) btnDiffEl.disabled = count !== 2;
      },
      onRestore: async (commit, titleLabel, timeLabel) => {
        if (!window.confirm(t('history.confirmRestore', { title: titleLabel, time: timeLabel }))) return;
        const rbRes = await fetch('/api/git/rollback', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId,
            branchId: getBranchId(),
            targetCommitId: commit.commitId
          })
        });
        onTrace?.('layer.restore', { ok: rbRes.ok, commitId: commit.commitId });
        if (rbRes.ok) {
          showToast?.(t('history.restored'), 'success');
          await onRestored?.(commit.commitId);
          await refreshTimeline();
        } else {
          showToast?.(t('history.restoreFailed'), 'error');
        }
      },
      onForkFromCommit: async (commit) => {
        const name = window.prompt(t('history.promptFork'));
        if (!name || !name.trim()) return;
        const brRes = await fetch('/api/git/branch', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId,
            documentId: getDocumentId(),
            newBranchId: name.trim(),
            fromCommitId: commit.commitId
          })
        });
        if (brRes.ok) {
          setBranchId(name.trim());
          await onBranchSwitched?.(name.trim());
          await refreshTimeline();
          showToast?.(t('history.branchSwitched', { branch: name.trim() }), 'success');
        } else {
          const err = await brRes.json().catch(() => ({}));
          showToast?.(err.error || t('history.branchCreateFailed'), 'error');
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
              const opVerb = op.op === 'add'
                ? t('history.replayOp.add')
                : op.op === 'remove'
                  ? t('history.replayOp.remove')
                  : t('history.replayOp.update');
              frames.push({
                friendlyLabel: `${opVerb} ${desc.target}`,
                phase: 'executing',
                targetAnchor: desc.anchor || desc.target
              });
            }
          }
        }
        await onReplayCommit?.(frames, titleLabel);
      }
    });

    return graph;
  }

  async function saveManualCheckpoint(message, forceKeyframe = true) {
    const snapshotJson = await getCurrentSnapshotJson();
    if (!snapshotJson) {
      showToast?.(t('history.checkpointFailed'), 'error');
      return false;
    }
    const res = await fetch('/api/git/checkpoint', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        branchId: getBranchId(),
        documentId: getDocumentId(),
        snapshotJson,
        message: message || t('history.manualLayer'),
        forceKeyframe
      })
    });
    if (res.ok) {
      await refreshTimeline();
      return true;
    }
    showToast?.(t('history.checkpointFailed'), 'error');
    return false;
  }

  async function runCommitDiff() {
    if (selectedDiffCommits.length !== 2) return;
    const [c1, c2] = selectedDiffCommits;
    const qs = new URLSearchParams({ workspaceId, baseCommitId: c2, targetCommitId: c1 });
    const res = await fetch(`/api/git/diff?${qs}`);
    if (!res.ok) return;
    const diff = await res.json();

    diffPanelEl.classList.add('visible');
    if (!diff.ops || diff.ops.length === 0) {
      diffPanelEl.innerHTML = `<div class="dock-sub">${escapeHtml(t('history.noDiff'))}</div>`;
      return;
    }

    const rows = diff.ops.slice(0, 30).map((op) => {
      const desc = describeSemanticDiffOp(op);
      const cls = op.op === 'add' ? 'diff-add' : op.op === 'remove' ? 'diff-remove' : 'diff-replace';
      const opLabel = op.op === 'add'
        ? t('history.diffAdd')
        : op.op === 'remove'
          ? t('history.diffRemove')
          : t('history.diffReplace');
      const valStr = op.value === undefined ? '' : typeof op.value === 'object' ? JSON.stringify(op.value) : String(op.value);
      return `
        <div class="diff-item">
          <div><span class="diff-badge ${cls}">${escapeHtml(opLabel)}</span><strong>${escapeHtml(desc.target)}</strong></div>
          ${valStr ? `<div class="diff-val">${escapeHtml(valStr.slice(0, 140))}</div>` : ''}
        </div>
      `;
    }).join('');

    diffPanelEl.innerHTML = `
      <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
        <strong>${escapeHtml(t('history.diffTitle', { count: diff.changeCount }))}</strong>
        <button id="btn-close-diff" class="icon-close" type="button" title="${escapeHtml(t('common.close'))}">✕</button>
      </div>
      ${rows}
    `;
    diffPanelEl.querySelector('#btn-close-diff')?.addEventListener('click', () => diffPanelEl.classList.remove('visible'));
  }

  branchSelectEl?.addEventListener('change', async () => {
    const nextBranch = branchSelectEl.value || 'main';
    setBranchId(nextBranch);
    await onBranchSwitched?.(nextBranch);
    await refreshTimeline();
    showToast?.(t('history.branchSwitched', { branch: nextBranch }), 'success');
  });

  btnNewBranchEl?.addEventListener('click', async () => {
    const name = window.prompt(t('history.promptNewBranch'));
    if (!name || !name.trim()) return;
    const res = await fetch('/api/git/branch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId,
        documentId: getDocumentId(),
        newBranchId: name.trim(),
        sourceBranchId: getBranchId()
      })
    });
    if (res.ok) {
      setBranchId(name.trim());
      await onBranchSwitched?.(name.trim());
      await refreshTimeline();
      showToast?.(t('history.branchSwitched', { branch: name.trim() }), 'success');
    } else {
      const payload = await res.json().catch(() => ({}));
      showToast?.(payload.error || t('history.branchCreateFailed'), 'error');
    }
  });

  btnSnapshotEl?.addEventListener('click', async () => {
    const note = window.prompt(t('history.promptCheckpoint'), t('history.defaultCheckpoint'));
    if (note === null) return;
    const ok = await saveManualCheckpoint(note.trim() || t('history.manualLayer'), true);
    if (ok) showToast?.(t('history.checkpointSaved'), 'success');
  });

  btnDiffEl?.addEventListener('click', () => runCommitDiff());

  return { refreshTimeline, saveManualCheckpoint };
}

export function createCursorPresenceController({
  workspaceId,
  appKind,
  getDocumentId,
  getActiveSheetName,
  replayEngine,
  countBadgeEl,
  listEl,
  btnVisibilityEl,
  btnDemoEl,
  btnClearEl,
  onJumpToCursor
}) {
  let followingCursorId = null;

  function render(cursors, overlayVisible = true) {
    const list = Array.isArray(cursors) ? cursors : [];
    if (countBadgeEl) {
      countBadgeEl.textContent = String(list.length);
      countBadgeEl.classList.toggle('has-active', list.length > 0);
    }
    if (btnVisibilityEl) {
      btnVisibilityEl.textContent = overlayVisible ? t('cursors.hide') : t('cursors.show');
    }
    if (!listEl) return;

    listEl.innerHTML = '';
    if (list.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'cursor-empty';
      empty.textContent = appKind === 'word' ? t('cursors.emptyWord') : t('cursors.empty');
      listEl.appendChild(empty);
      return;
    }

    const activeSheet = getActiveSheetName?.() ?? null;
    for (const c of list) {
      const isFollowing = followingCursorId === c.cursorId;
      const isOtherSheet = Boolean(appKind === 'excel' && c.sheetName && activeSheet && c.sheetName !== activeSheet);

      const card = document.createElement('div');
      card.className = `cursor-card${isFollowing ? ' is-following' : ''}`;
      card.style.setProperty('--cursor-color', c.color || '#4F46E5');
      card.addEventListener('click', () => onJumpToCursor?.(c));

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
      const locText = c.sheetName ? `${c.sheetName}!${c.anchor}` : (c.anchor || (appKind === 'word' ? 'p_001' : 'A1'));
      anchor.textContent = isOtherSheet ? `${locText} · ${t('cursors.otherSheet')}` : locText;

      const followBtn = document.createElement('button');
      followBtn.type = 'button';
      followBtn.className = `cursor-follow-btn${isFollowing ? ' active' : ''}`;
      followBtn.textContent = isFollowing ? t('cursors.following') : t('cursors.follow');
      followBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        followingCursorId = isFollowing ? null : c.cursorId;
        if (followingCursorId) onJumpToCursor?.(c);
        render(replayEngine.getActiveCursors(), replayEngine.overlayVisible);
      });

      foot.append(anchor, followBtn);
      card.append(top);
      if (status.textContent) card.append(status);
      card.append(foot);
      listEl.appendChild(card);

      if (isFollowing) onJumpToCursor?.(c);
    }
  }

  btnVisibilityEl?.addEventListener('click', () => {
    replayEngine.setOverlayVisible(!replayEngine.overlayVisible);
  });

  btnClearEl?.addEventListener('click', async () => {
    followingCursorId = null;
    replayEngine.clearAllCursors();
    try {
      await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`, { method: 'DELETE' });
    } catch { /* ignore */ }
  });

  btnDemoEl?.addEventListener('click', () => {
    replayEngine.setOverlayVisible(true);
    replayEngine.playMultiCursorDemo(async (round) => {
      await fetch('/api/canvas/cursors', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId,
          cursors: round.map((c) => ({
            cursorId: c.cursorId,
            documentId: getDocumentId(),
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

  async function loadInitial() {
    try {
      const res = await fetch(`/api/canvas/cursors?workspaceId=${encodeURIComponent(workspaceId)}`);
      if (!res.ok) return;
      const data = await res.json();
      replayEngine.syncCursors(data?.cursors ?? []);
    } catch { /* ignore */ }
  }

  return { render, loadInitial };
}

export function createDockedSkillsController({
  appKind,
  listEl,
  previewEl,
  btnRefreshEl,
  chatInputEl,
  onUseSkill
}) {
  let skills = [];
  let selectedName = '';

  function getMeta(entry) {
    return entry?.metadata || entry?.Metadata || {};
  }

  function sourceLabel(src) {
    if (src === 'workspace') return t('panel.skills.workspace');
    if (src === 'external') return t('panel.skills.external');
    return t('panel.skills.builtin');
  }

  function render() {
    if (!listEl) return;
    listEl.innerHTML = '';
    if (skills.length === 0) {
      listEl.innerHTML = `<div class="cursor-empty">${escapeHtml(t('panel.skills.empty'))}</div>`;
      if (previewEl) previewEl.textContent = t('panel.skills.selectHint');
      return;
    }

    for (const entry of skills) {
      const meta = getMeta(entry);
      const name = meta.name || entry.name || '';
      const desc = meta.description || entry.description || '';
      const enabled = entry.enabled !== false;

      const card = document.createElement('div');
      card.className = `docked-skill-card${name === selectedName ? ' is-selected' : ''}${enabled ? '' : ' is-disabled'}`;

      const top = document.createElement('div');
      top.className = 'docked-skill-top';

      const nameBtn = document.createElement('button');
      nameBtn.type = 'button';
      nameBtn.className = 'docked-skill-name';
      nameBtn.textContent = `/${name}`;
      nameBtn.addEventListener('click', () => previewSkill(name));

      const toggle = document.createElement('input');
      toggle.type = 'checkbox';
      toggle.checked = enabled;
      toggle.title = enabled ? t('panel.skills.enabled') : t('panel.skills.disabled');
      toggle.addEventListener('change', () => toggleSkill(name, toggle.checked));

      top.append(nameBtn, toggle);

      const descEl = document.createElement('div');
      descEl.className = 'docked-skill-desc';
      descEl.textContent = desc;

      const foot = document.createElement('div');
      foot.className = 'docked-skill-foot';

      const badge = document.createElement('span');
      badge.className = 'docked-skill-badge';
      badge.textContent = sourceLabel(entry.source || 'builtin');

      const useBtn = document.createElement('button');
      useBtn.type = 'button';
      useBtn.className = 'soft-btn';
      useBtn.textContent = t('panel.skills.use');
      useBtn.addEventListener('click', () => {
        onUseSkill?.(name);
      });

      foot.append(badge, useBtn);
      card.append(top, descEl, foot);
      listEl.appendChild(card);
    }
  }

  async function load() {
    const qs = new URLSearchParams({ includeDisabled: 'true', appKind });
    const res = await fetch(`/api/skills?${qs}`);
    if (!res.ok) return;
    const data = await res.json();
    skills = Array.isArray(data?.skills) ? data.skills : [];
    render();
  }

  async function previewSkill(name) {
    selectedName = name;
    render();
    if (!previewEl) return;
    const res = await fetch(`/api/skills/${encodeURIComponent(name)}`);
    if (!res.ok) return;
    const data = await res.json();
    previewEl.textContent = data.content || '';
  }

  async function toggleSkill(name, enabled) {
    const res = await fetch(`/api/skills/${encodeURIComponent(name)}/toggle`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: Boolean(enabled) })
    });
    if (res.ok) {
      await load();
    }
  }

  // Lightweight /skill slash autocomplete for chatInputEl
  if (chatInputEl) {
    const popup = document.createElement('div');
    popup.className = 'skills-slash-popup';
    popup.hidden = true;
    document.body.appendChild(popup);

    let matches = [];
    let activeIdx = 0;

    const hide = () => {
      popup.hidden = true;
      matches = [];
      activeIdx = 0;
    };

    const apply = (name) => {
      const cur = chatInputEl.value || '';
      const sp = cur.search(/\s/);
      const tail = sp >= 0 ? cur.slice(sp) : ' ';
      chatInputEl.value = `/${name}${tail}`;
      onUseSkill?.(name, { focusOnly: true });
      hide();
      chatInputEl.focus();
    };

    const renderPopup = () => {
      popup.innerHTML = '';
      if (matches.length === 0) {
        const empty = document.createElement('div');
        empty.className = 'skills-slash-empty';
        empty.textContent = t('panel.skills.empty');
        popup.appendChild(empty);
      } else {
        matches.forEach((entry, idx) => {
          const meta = getMeta(entry);
          const name = meta.name || entry.name || '';
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = `skills-slash-item${idx === activeIdx ? ' is-active' : ''}`;
          btn.innerHTML = `<span class="skills-slash-name">/${escapeHtml(name)}</span><span class="skills-slash-desc">${escapeHtml(meta.description || '')}</span>`;
          btn.addEventListener('mousedown', (ev) => {
            ev.preventDefault();
            apply(name);
          });
          popup.appendChild(btn);
        });
      }
      const rect = chatInputEl.getBoundingClientRect();
      popup.style.left = `${Math.max(8, Math.min(rect.left, window.innerWidth - 320))}px`;
      popup.style.bottom = `${Math.max(8, window.innerHeight - rect.top + 6)}px`;
      popup.style.width = `${Math.min(340, Math.max(220, rect.width))}px`;
      popup.hidden = false;
    };

    chatInputEl.addEventListener('input', async () => {
      const raw = chatInputEl.value || '';
      if (!raw.startsWith('/') || /\s/.test(raw)) {
        hide();
        return;
      }
      if (skills.length === 0) await load();
      const q = raw.slice(1).toLowerCase();
      matches = skills
        .filter((s) => s.enabled !== false)
        .filter((s) => {
          const m = getMeta(s);
          return !q || (m.name || '').toLowerCase().includes(q) || (m.description || '').toLowerCase().includes(q);
        })
        .slice(0, 6);
      activeIdx = 0;
      renderPopup();
    });

    chatInputEl.addEventListener('blur', () => setTimeout(hide, 120));
    chatInputEl.addEventListener('keydown', (ev) => {
      if (popup.hidden || matches.length === 0) return;
      if (ev.key === 'ArrowDown') { ev.preventDefault(); activeIdx = (activeIdx + 1) % matches.length; renderPopup(); }
      else if (ev.key === 'ArrowUp') { ev.preventDefault(); activeIdx = (activeIdx - 1 + matches.length) % matches.length; renderPopup(); }
      else if (ev.key === 'Tab' || ev.key === 'Enter') {
        ev.preventDefault();
        const m = getMeta(matches[activeIdx]);
        apply(m.name || matches[activeIdx].name || '');
      } else if (ev.key === 'Escape') { ev.preventDefault(); hide(); }
    });
  }

  btnRefreshEl?.addEventListener('click', () => load());

  return { load, render };
}

export function createChatController({
  workspaceId,
  appKind,
  getAppMeta,
  getDocumentId,
  getBranchId,
  loadModelConfig,
  openSettingsModal,
  chatMessagesEl,
  quickPromptsEl,
  chatInputEl,
  btnSendEl,
  btnClearEl,
  approvalSectionEl,
  approvalListEl,
  approvalBannerEl,
  replayEngine,
  playRealSessionReplay,
  onAfterTurn,
  onTrace
}) {
  let chatHistory = [];
  let isBusy = false;
  let activeSkillName = null;
  let lastReplaySession = null;

  function setActiveSkill(name, { insertInInput = false } = {}) {
    activeSkillName = name || null;
    if (insertInInput && name && chatInputEl && !chatInputEl.value.trim().startsWith(`/${name}`)) {
      chatInputEl.value = `/${name} ${chatInputEl.value}`.trimStart();
      chatInputEl.focus();
    }
  }

  async function decideApproval(approvalId, approve) {
    await fetch(`/api/approvals/${encodeURIComponent(approvalId)}/decide`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ approve, note: approve ? t('chat.approveNote') : t('chat.rejectNote') })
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
        approvalSectionEl?.classList.remove('visible');
        if (approvalListEl) approvalListEl.innerHTML = '';
        approvalBannerEl?.classList.remove('visible');
        if (approvalBannerEl) approvalBannerEl.innerHTML = '';
        return;
      }

      const top = tickets[0];
      if (approvalBannerEl) {
        approvalBannerEl.classList.add('visible');
        approvalBannerEl.innerHTML = `
          <div><strong>${escapeHtml(t('chat.needConfirmCount', { count: tickets.length }))}</strong>：${escapeHtml(top.summary)}</div>
          <div style="display:flex;gap:6px;flex-shrink:0;">
            <button class="btn-rev-accept" data-banner-apr="yes" type="button">${escapeHtml(t('chat.allow'))}</button>
            <button class="btn-rev-reject" data-banner-apr="no" type="button">${escapeHtml(t('common.cancel'))}</button>
          </div>
        `;
        approvalBannerEl.querySelector('[data-banner-apr="yes"]')?.addEventListener('click', () => decideApproval(top.approvalId, true));
        approvalBannerEl.querySelector('[data-banner-apr="no"]')?.addEventListener('click', () => decideApproval(top.approvalId, false));
      }

      if (approvalSectionEl && approvalListEl) {
        approvalSectionEl.classList.add('visible');
        approvalListEl.innerHTML = '';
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
          approvalListEl.appendChild(card);
        }
      }
    } catch (err) {
      onTrace?.('approval.err', { error: err instanceof Error ? err.message : String(err) });
    }
  }

  function renderQuickPrompts() {
    if (!quickPromptsEl) return;
    quickPromptsEl.innerHTML = '';
    if (chatHistory.length > 0) return;
    const meta = getAppMeta();
    for (const text of meta.quickPrompts) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'quick-chip';
      btn.textContent = text;
      btn.addEventListener('click', () => {
        chatInputEl.value = text;
        send();
      });
      quickPromptsEl.appendChild(btn);
    }
  }

  async function handleInlineApproval(msg, approve) {
    if (!msg.pendingApproval || isBusy) return;
    const pending = msg.pendingApproval;
    msg.approvalResolved = true;
    renderMessages();

    await decideApproval(pending.approvalId, approve);
    if (!approve) {
      chatHistory.push({ role: 'assistant', content: t('chat.cancelled') });
      renderMessages();
      return;
    }

    isBusy = true;
    if (btnSendEl) btnSendEl.disabled = true;
    chatHistory.push({ role: 'assistant', content: t('chat.executingApproved') });
    const idx = chatHistory.length - 1;
    renderMessages();

    try {
      const res = await fetch('/api/chat', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId,
          branchId: getBranchId(),
          documentId: getDocumentId(),
          activeKinds: [appKind],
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
        chatHistory[idx] = { role: 'assistant', content: data.error || t('chat.execFailed'), isError: true };
      } else {
        chatHistory[idx] = { role: 'assistant', content: data.reply || t('chat.doneFallback'), steps: data.steps ?? [] };
        await onAfterTurn?.();
        await refreshApprovals();
        if (data.steps?.length) replayEngine.play(data.steps, { title: t('chat.replayRecent') });
      }
    } catch (err) {
      chatHistory[idx] = {
        role: 'assistant',
        content: t('chat.networkErr', { msg: err instanceof Error ? err.message : String(err) }),
        isError: true
      };
    } finally {
      isBusy = false;
      if (btnSendEl) btnSendEl.disabled = false;
      renderMessages();
    }
  }

  function renderMessages() {
    if (!chatMessagesEl) return;
    const meta = getAppMeta();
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
      demoBtn.style.marginTop = '10px';
      demoBtn.textContent = t('replay.demoBtn');
      demoBtn.addEventListener('click', () => {
        replayEngine.play(replayEngine.buildDemoFrames(), { title: t('replay.demoTitle', { app: meta.name }) });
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
        card.innerHTML = `
          <div class="inline-confirm-title">${escapeHtml(t('chat.needConfirm'))}</div>
          <div>${escapeHtml(msg.pendingApproval.summary)}</div>
          <div class="inline-confirm-actions">
            <button type="button" class="btn-rev-accept" data-ok="1">${escapeHtml(t('chat.allow'))}</button>
            <button type="button" class="btn-rev-reject" data-no="1">${escapeHtml(t('common.cancel'))}</button>
          </div>
        `;
        card.querySelector('[data-ok="1"]')?.addEventListener('click', () => handleInlineApproval(msg, true));
        card.querySelector('[data-no="1"]')?.addEventListener('click', () => handleInlineApproval(msg, false));
        row.appendChild(card);
      }

      chatMessagesEl.appendChild(row);
    }

    chatMessagesEl.scrollTop = chatMessagesEl.scrollHeight;
  }

  async function send() {
    if (isBusy) return;
    const text = chatInputEl.value.trim();
    if (!text) return;

    const cfg = loadModelConfig();
    if (!cfg.baseUrl || !cfg.model) {
      openSettingsModal(t('chat.noModelHint'));
      return;
    }

    chatInputEl.value = '';
    chatHistory.push({ role: 'user', content: text });
    chatHistory.push({ role: 'assistant', content: t('chat.thinking') });
    const thinkingIdx = chatHistory.length - 1;
    isBusy = true;
    if (btnSendEl) btnSendEl.disabled = true;
    renderMessages();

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
          branchId: getBranchId(),
          documentId: getDocumentId(),
          activeKinds: [appKind],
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
          content: data.error || t('chat.requestFailed'),
          isError: true
        };
      } else {
        const steps = data.steps ?? [];
        const beforeCommitId = data.beforeCommitId ?? null;
        const replayTitle = t('chat.replayPrefix', { text: `${text.slice(0, 18)}${text.length > 18 ? '…' : ''}` });
        if (steps.length > 0) {
          lastReplaySession = { title: replayTitle, beforeCommitId, steps };
        }
        chatHistory[thinkingIdx] = {
          role: 'assistant',
          content: data.reply || t('chat.doneFallback'),
          steps,
          beforeCommitId,
          replayTitle,
          pendingApproval: data.pendingApproval ?? null
        };
        await onAfterTurn?.();
        await refreshApprovals();
      }
    } catch (err) {
      chatHistory[thinkingIdx] = {
        role: 'assistant',
        content: t('chat.networkErr', { msg: err instanceof Error ? err.message : String(err) }),
        isError: true
      };
    } finally {
      isBusy = false;
      if (btnSendEl) btnSendEl.disabled = false;
      renderMessages();
    }
  }

  btnSendEl?.addEventListener('click', send);
  chatInputEl?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      send();
    }
  });
  btnClearEl?.addEventListener('click', () => {
    chatHistory = [];
    renderMessages();
  });

  renderMessages();
  return {
    renderMessages,
    renderQuickPrompts,
    refreshApprovals,
    setActiveSkill,
    getLastReplaySession: () => lastReplaySession
  };
}

/**
 * Lightweight WebSocket client for non-Univer workbenches (WordAgent)
 * so Word never imports univer-bridge.js or Univer bundle.
 */
export class CanvasWsClient {
  constructor({ workspaceId, onStatusChange, onTrace, onWordProjection, onCursorsSync, onApprovalRequested }) {
    this.workspaceId = workspaceId;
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
    if (this.reconnectTimer) { clearTimeout(this.reconnectTimer); this.reconnectTimer = null; }
    if (this.ws) { try { this.ws.close(); } catch { /* ignore */ } this.ws = null; }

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

    socket.addEventListener('message', async (ev) => {
      if (this.ws !== socket) return;
      let msg;
      try { msg = JSON.parse(ev.data); } catch { return; }
      const { method, params } = msg;
      if (method === 'word_render_projection') {
        await Promise.resolve(this.onWordProjection(params ?? {}));
      } else if (method === 'canvas_cursors_sync') {
        await Promise.resolve(this.onCursorsSync(params ?? {}));
      } else if (method === 'approval_requested') {
        await Promise.resolve(this.onApprovalRequested(params ?? {}));
      }
    });

    socket.addEventListener('close', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Reconnecting...');
      if (!this.closedManually) {
        const delay = this.reconnectDelayMs + Math.floor(Math.random() * 250);
        this.reconnectDelayMs = Math.min(this.reconnectDelayMs * 2, 10000);
        this.reconnectTimer = setTimeout(() => { this.reconnectTimer = null; this.connect(); }, delay);
      }
    });

    socket.addEventListener('error', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Socket Error');
    });
  }
}
