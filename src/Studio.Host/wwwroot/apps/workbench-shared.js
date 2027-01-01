// src/Studio.Host/wwwroot/apps/workbench-shared.js
// Shared zero-build native ES Module utilities for standalone ExcelAgent & WordAgent workbenches
import { t, getLocale } from '../i18n.js?v=2.0.0';

export const MODEL_CFG_KEY = 'oas.modelConfig.v1';

export const MODEL_PRESETS = {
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

export function indexToColLetters(colIndex) {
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
      ? t('workbench.diff.propFormula')
      : cellMatch[4] === 'v'
        ? t('workbench.diff.propValue')
        : t('workbench.diff.propCell');
    return { target: t('workbench.diff.cell', { a1, prop }), anchor: a1, value: op.value };
  }
  const wordMatch = /^\/blocks\/(\d+)\/(.+)/.exec(path);
  if (wordMatch) {
    return {
      target: t('workbench.diff.wordBlock', { n: Number(wordMatch[1]) + 1 }),
      anchor: `p_${String(Number(wordMatch[1]) + 1).padStart(3, '0')}`,
      value: op.value
    };
  }
  return { target: t('workbench.diff.generic'), anchor: '', value: op.value };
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

export function loadModelConfig() {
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

export function saveModelConfig(cfg) {
  localStorage.setItem(MODEL_CFG_KEY, JSON.stringify(cfg));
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

export function createImportOverlayController({
  iconChar,
  importTopBar,
  importTopFill,
  importLoadingOverlay,
  importLoadingIcon,
  importLoadingTitle,
  importLoadingMeta,
  importProgressFill,
  importStageText,
  importPercentText
}) {
  return function setImportLoading({ visible, fileName, fileSize, stage, percent, done = false }) {
    if (!importLoadingOverlay) return;
    if (!visible) {
      importLoadingOverlay.classList.remove('visible', 'is-done');
      importTopBar?.classList.remove('visible');
      return;
    }
    importLoadingOverlay.classList.add('visible');
    importLoadingOverlay.classList.toggle('is-done', done);
    importTopBar?.classList.add('visible');
    if (importLoadingIcon) importLoadingIcon.textContent = done ? '✓' : iconChar;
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

export function appendTraceEntry(traceList, tag, detail) {
  if (!traceList) return;
  const item = document.createElement('div');
  item.className = 'trace-card';
  const time = new Date().toLocaleTimeString();
  const header = document.createElement('div');
  const strong = document.createElement('strong');
  strong.textContent = `${String(tag ?? '')} · ${time}`;
  header.appendChild(strong);

  const pre = document.createElement('pre');
  pre.className = 'trace-pre';
  pre.textContent = typeof detail === 'string' ? detail : JSON.stringify(detail);

  item.append(header, pre);
  traceList.prepend(item);
  while (traceList.children.length > 30) {
    traceList.lastElementChild.remove();
  }
}

export function bindSettingsModal({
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
  function updateBadge() {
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

  function open(customMessage = null) {
    const cfg = loadModelConfig();
    cfgBaseUrl.value = cfg.baseUrl;
    cfgApiKey.value = cfg.apiKey;
    cfgModel.value = cfg.model;
    cfgStatusMsg.textContent = customMessage || t('settings.localNote');
    modalEl.classList.add('open');
  }

  function close() {
    modalEl.classList.remove('open');
  }

  btnOpen?.addEventListener('click', () => open());
  btnModelBadge?.addEventListener('click', () => open());
  btnClose?.addEventListener('click', close);
  btnCancel?.addEventListener('click', close);
  modalEl?.addEventListener('click', (e) => { if (e.target === modalEl) close(); });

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
    updateBadge();
    close();
  });

  updateBadge();
  return { open, close, updateBadge };
}

export function bindRightResizer(resizerEl, { minWidth = 300, maxWidth = 540 } = {}) {
  resizerEl?.addEventListener('mousedown', (e) => {
    e.preventDefault();
    resizerEl.classList.add('dragging');
    const onMove = (ev) => {
      const width = window.innerWidth - ev.clientX - 14;
      const clamped = Math.max(minWidth, Math.min(maxWidth, Math.round(width)));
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

export function createInlineSkillsRail({
  listEl,
  appKind,
  skillsPanel,
  onUseSkill
}) {
  let cachedSkills = [];

  async function refresh() {
    if (!listEl) return [];
    try {
      const params = new URLSearchParams({ includeDisabled: 'true', appKind });
      const res = await fetch(`/api/skills?${params.toString()}`);
      if (!res.ok) {
        render([]);
        return [];
      }
      const data = await res.json();
      cachedSkills = Array.isArray(data?.skills) ? data.skills : [];
      render(cachedSkills);
      return cachedSkills;
    } catch {
      render([]);
      return [];
    }
  }

  function render(skills = cachedSkills) {
    if (!listEl) return;
    listEl.innerHTML = '';
    if (!skills || skills.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'rail-empty-card';
      empty.textContent = t('workbench.skills.emptyApp');
      listEl.appendChild(empty);
      return;
    }

    for (const entry of skills) {
      const meta = entry?.metadata || entry?.Metadata || {};
      const name = meta.name || entry?.name || '';
      const desc = meta.description || entry?.description || '';
      const enabled = entry?.enabled !== false;

      const card = document.createElement('div');
      card.className = `rail-skill-card${enabled ? '' : ' is-disabled'}`;

      const top = document.createElement('div');
      top.className = 'rail-skill-top';

      const title = document.createElement('strong');
      title.className = 'rail-skill-name';
      title.textContent = name;

      const toggleLabel = document.createElement('label');
      toggleLabel.className = 'skills-switch';
      const checkbox = document.createElement('input');
      checkbox.type = 'checkbox';
      checkbox.checked = enabled;
      checkbox.setAttribute('aria-label', name);
      checkbox.addEventListener('change', async () => {
        await skillsPanel.toggleSkill(name, checkbox.checked);
        await refresh();
      });
      const slider = document.createElement('span');
      slider.className = 'skills-switch-slider';
      toggleLabel.append(checkbox, slider);
      top.append(title, toggleLabel);

      const descEl = document.createElement('div');
      descEl.className = 'rail-skill-desc';
      descEl.textContent = desc;

      const actions = document.createElement('div');
      actions.className = 'rail-skill-actions';

      const btnUse = document.createElement('button');
      btnUse.type = 'button';
      btnUse.className = 'soft-btn mini-btn';
      btnUse.textContent = t('workbench.skills.use');
      btnUse.addEventListener('click', () => onUseSkill?.(name));

      const btnPreview = document.createElement('button');
      btnPreview.type = 'button';
      btnPreview.className = 'ghost-btn mini-btn';
      btnPreview.textContent = t('workbench.skills.preview');
      btnPreview.addEventListener('click', async () => {
        await skillsPanel.open();
        await skillsPanel.previewSkill(name, '');
      });

      actions.append(btnUse, btnPreview);
      card.append(top, descEl, actions);
      listEl.appendChild(card);
    }
  }

  return { refresh, render };
}

export function getLocaleLabel() {
  return getLocale();
}
