const FALLBACK_I18N = {
  zh: {
    'skills.title': 'Agent 技能库',
    'skills.subtitle': '按需加载 SKILL.md 流程与参考资料',
    'skills.close': '关闭',
    'skills.refresh': '刷新',
    'skills.importToggle': '导入技能',
    'skills.importNamePlaceholder': '技能标识，如 my-report-sop',
    'skills.importFileBtn': '选择 .md 文件',
    'skills.importContentPlaceholder': '粘贴包含 YAML Frontmatter 的 SKILL.md 内容...',
    'skills.importSubmit': '保存到工作区',
    'skills.importSuccess': '已导入技能：',
    'skills.importError': '导入失败：',
    'skills.filterAll': '全部',
    'skills.filterCurrent': '当前文档',
    'skills.empty': '暂无匹配技能',
    'skills.enabled': '已启用',
    'skills.disabled': '已禁用',
    'skills.sourceBuiltin': '内置',
    'skills.sourceWorkspace': '工作区',
    'skills.sourceExternal': '外部',
    'skills.rounds': '轮次上限',
    'skills.refs': '参考文档',
    'skills.previewPlaceholder': '点击左侧技能查看 SKILL.md 正文与参考文件。',
    'skills.truncated': '内容超过 64 KB 已截断显示。',
    'skills.loadError': '读取技能失败：',
    'skills.toggleError': '切换状态失败：',
    'skills.useInChat': '插入到对话',
    'skills.backToMain': 'SKILL.md',
    'skills.slashEmpty': '无匹配技能'
  },
  en: {
    'skills.title': 'Agent Skills',
    'skills.subtitle': 'Progressive SKILL.md workflows and references',
    'skills.close': 'Close',
    'skills.refresh': 'Refresh',
    'skills.importToggle': 'Import Skill',
    'skills.importNamePlaceholder': 'Skill id, e.g. my-report-sop',
    'skills.importFileBtn': 'Choose .md file',
    'skills.importContentPlaceholder': 'Paste SKILL.md content with YAML frontmatter...',
    'skills.importSubmit': 'Save to Workspace',
    'skills.importSuccess': 'Imported skill: ',
    'skills.importError': 'Import failed: ',
    'skills.filterAll': 'All',
    'skills.filterCurrent': 'Current App',
    'skills.empty': 'No matching skills found',
    'skills.enabled': 'Enabled',
    'skills.disabled': 'Disabled',
    'skills.sourceBuiltin': 'Built-in',
    'skills.sourceWorkspace': 'Workspace',
    'skills.sourceExternal': 'External',
    'skills.rounds': 'Max rounds',
    'skills.refs': 'References',
    'skills.previewPlaceholder': 'Select a skill to preview its SKILL.md instructions and references.',
    'skills.truncated': 'Content exceeded 64 KB and was truncated.',
    'skills.loadError': 'Failed to load skill: ',
    'skills.toggleError': 'Failed to toggle skill: ',
    'skills.useInChat': 'Use in Chat',
    'skills.backToMain': 'SKILL.md',
    'skills.slashEmpty': 'No matching skills'
  }
};

function escapeHtml(value) {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function getMetadata(entry) {
  return entry?.metadata || entry?.Metadata || {};
}

function getSkillName(entry) {
  return getMetadata(entry).name || entry?.name || '';
}

function getSkillDescription(entry) {
  return getMetadata(entry).description || entry?.description || '';
}

function getSkillApps(entry) {
  return Array.isArray(getMetadata(entry).apps) ? getMetadata(entry).apps : [];
}

function getSkillMaxRounds(entry) {
  const val = getMetadata(entry).maxRounds ?? getMetadata(entry).max_rounds;
  return Number.isFinite(val) ? val : 8;
}

function getSkillReferences(entry) {
  return Array.isArray(entry?.references) ? entry.references : [];
}

export class SkillsPanelController {
  /**
   * @param {object} [options]
   * @param {HTMLElement} [options.mountTarget]
   * @param {string} [options.appKind]
   * @param {() => string} [options.getLocale]
   * @param {(key: string, params?: Record<string, string>) => string} [options.t]
   * @param {(name: string) => void} [options.onSelectSkill]
   * @param {string} [options.apiBase]
   */
  constructor(options = {}) {
    this.mountTarget = options.mountTarget || document.body;
    this.appKind = options.appKind || '';
    this.filterByApp = Boolean(this.appKind);
    this.getLocale = typeof options.getLocale === 'function'
      ? options.getLocale
      : () => (document.documentElement.lang || 'zh');
    this.customT = typeof options.t === 'function' ? options.t : null;
    this.onSelectSkill = typeof options.onSelectSkill === 'function' ? options.onSelectSkill : null;
    this.apiBase = (options.apiBase || '').replace(/\/+$/, '');

    this.skills = [];
    this.selectedSkillName = '';
    this.selectedReferencePath = '';
    this.isOpen = false;
    this.importVisible = false;
    this.statusMessage = '';
    this.statusKind = '';

    this._autocompleteDisposers = [];
    this._root = null;
    this._els = {};
    this._onKeyDown = (ev) => {
      if (ev.key === 'Escape' && this.isOpen) {
        this.close();
      }
    };

    this._buildDom();
    document.addEventListener('keydown', this._onKeyDown);
  }

  t(key) {
    if (this.customT) {
      const result = this.customT(key);
      if (result && result !== key) return result;
    }
    const locale = String(this.getLocale() || 'zh').toLowerCase();
    const table = locale.startsWith('en') ? FALLBACK_I18N.en : FALLBACK_I18N.zh;
    return table[key] || FALLBACK_I18N.zh[key] || key;
  }

  _url(path) {
    return `${this.apiBase}${path}`;
  }

  _buildDom() {
    const backdrop = document.createElement('div');
    backdrop.className = 'skills-backdrop';
    backdrop.hidden = true;

    const drawer = document.createElement('aside');
    drawer.className = 'skills-drawer';
    drawer.setAttribute('role', 'dialog');
    drawer.setAttribute('aria-modal', 'true');
    drawer.setAttribute('aria-label', this.t('skills.title'));
    drawer.hidden = true;

    drawer.innerHTML = `
      <header class="skills-header">
        <div class="skills-header-titles">
          <h2 class="skills-title"></h2>
          <p class="skills-subtitle"></p>
        </div>
        <div class="skills-header-actions">
          <button type="button" class="skills-btn skills-btn-ghost" data-action="toggle-import"></button>
          <button type="button" class="skills-btn skills-btn-ghost" data-action="refresh"></button>
          <button type="button" class="skills-btn skills-btn-icon" data-action="close" aria-label="Close">×</button>
        </div>
      </header>
      <div class="skills-toolbar">
        <div class="skills-filter-group">
          <button type="button" class="skills-chip" data-filter="current"></button>
          <button type="button" class="skills-chip" data-filter="all"></button>
        </div>
        <span class="skills-status" role="status" aria-live="polite"></span>
      </div>
      <section class="skills-import-panel" hidden>
        <div class="skills-import-row">
          <input type="text" class="skills-input" data-field="import-name" maxlength="64" />
          <label class="skills-btn skills-btn-secondary skills-file-label">
            <span data-label="import-file"></span>
            <input type="file" accept=".md,text/markdown,text/plain" data-field="import-file" hidden />
          </label>
        </div>
        <textarea class="skills-textarea" data-field="import-content" rows="5"></textarea>
        <div class="skills-import-actions">
          <button type="button" class="skills-btn skills-btn-primary" data-action="submit-import"></button>
        </div>
      </section>
      <div class="skills-body">
        <div class="skills-list-pane" role="list"></div>
        <div class="skills-preview-pane">
          <div class="skills-preview-header" hidden>
            <div class="skills-preview-meta">
              <strong class="skills-preview-name"></strong>
              <span class="skills-preview-badges"></span>
            </div>
            <div class="skills-preview-actions">
              <button type="button" class="skills-btn skills-btn-primary skills-btn-sm" data-action="use-skill"></button>
            </div>
          </div>
          <div class="skills-preview-refs" hidden></div>
          <div class="skills-preview-note" hidden></div>
          <pre class="skills-preview-content"></pre>
        </div>
      </div>
    `;

    backdrop.addEventListener('click', () => this.close());
    drawer.addEventListener('click', (ev) => this._handleDrawerClick(ev));
    drawer.addEventListener('change', (ev) => this._handleDrawerChange(ev));

    this._root = document.createElement('div');
    this._root.className = 'skills-portal';
    this._root.appendChild(backdrop);
    this._root.appendChild(drawer);
    this.mountTarget.appendChild(this._root);

    this._els = {
      backdrop,
      drawer,
      title: drawer.querySelector('.skills-title'),
      subtitle: drawer.querySelector('.skills-subtitle'),
      toggleImportBtn: drawer.querySelector('[data-action="toggle-import"]'),
      refreshBtn: drawer.querySelector('[data-action="refresh"]'),
      closeBtn: drawer.querySelector('[data-action="close"]'),
      filterCurrentBtn: drawer.querySelector('[data-filter="current"]'),
      filterAllBtn: drawer.querySelector('[data-filter="all"]'),
      status: drawer.querySelector('.skills-status'),
      importPanel: drawer.querySelector('.skills-import-panel'),
      importName: drawer.querySelector('[data-field="import-name"]'),
      importFile: drawer.querySelector('[data-field="import-file"]'),
      importFileLabel: drawer.querySelector('[data-label="import-file"]'),
      importContent: drawer.querySelector('[data-field="import-content"]'),
      importSubmitBtn: drawer.querySelector('[data-action="submit-import"]'),
      listPane: drawer.querySelector('.skills-list-pane'),
      previewHeader: drawer.querySelector('.skills-preview-header'),
      previewName: drawer.querySelector('.skills-preview-name'),
      previewBadges: drawer.querySelector('.skills-preview-badges'),
      previewRefs: drawer.querySelector('.skills-preview-refs'),
      previewNote: drawer.querySelector('.skills-preview-note'),
      previewContent: drawer.querySelector('.skills-preview-content'),
      useSkillBtn: drawer.querySelector('[data-action="use-skill"]')
    };

    this._applyStaticLabels();
  }

  _applyStaticLabels() {
    this._els.drawer.setAttribute('aria-label', this.t('skills.title'));
    this._els.title.textContent = this.t('skills.title');
    this._els.subtitle.textContent = this.t('skills.subtitle');
    this._els.toggleImportBtn.textContent = this.t('skills.importToggle');
    this._els.refreshBtn.textContent = this.t('skills.refresh');
    this._els.closeBtn.setAttribute('aria-label', this.t('skills.close'));
    this._els.filterCurrentBtn.textContent = this.t('skills.filterCurrent');
    this._els.filterAllBtn.textContent = this.t('skills.filterAll');
    this._els.importName.placeholder = this.t('skills.importNamePlaceholder');
    this._els.importFileLabel.textContent = this.t('skills.importFileBtn');
    this._els.importContent.placeholder = this.t('skills.importContentPlaceholder');
    this._els.importSubmitBtn.textContent = this.t('skills.importSubmit');
    this._els.useSkillBtn.textContent = this.t('skills.useInChat');
    this._els.filterCurrentBtn.hidden = !this.appKind;
    this._els.filterCurrentBtn.classList.toggle('is-active', this.filterByApp && Boolean(this.appKind));
    this._els.filterAllBtn.classList.toggle('is-active', !this.filterByApp || !this.appKind);
    this._els.useSkillBtn.hidden = !this.onSelectSkill;
    if (!this.selectedSkillName) {
      this._els.previewContent.textContent = this.t('skills.previewPlaceholder');
    }
  }

  setAppKind(appKind) {
    this.appKind = appKind || '';
    this.filterByApp = Boolean(this.appKind);
    this._applyStaticLabels();
    if (this.isOpen) {
      return this.loadSkills();
    }
    return Promise.resolve(this.skills);
  }

  async open() {
    this._applyStaticLabels();
    this.isOpen = true;
    this._els.backdrop.hidden = false;
    this._els.drawer.hidden = false;
    await this.loadSkills();
  }

  close() {
    this.isOpen = false;
    this._els.backdrop.hidden = true;
    this._els.drawer.hidden = true;
  }

  async toggle() {
    if (this.isOpen) {
      this.close();
      return;
    }
    await this.open();
  }

  _setStatus(message, kind = '') {
    this.statusMessage = message || '';
    this.statusKind = kind;
    this._els.status.textContent = this.statusMessage;
    this._els.status.className = kind ? `skills-status is-${kind}` : 'skills-status';
  }

  async loadSkills({ appKindOverride } = {}) {
    const queryKind = appKindOverride !== undefined
      ? appKindOverride
      : (this.filterByApp ? this.appKind : '');
    const params = new URLSearchParams({ includeDisabled: 'true' });
    if (queryKind) {
      params.set('appKind', queryKind);
    }

    const res = await fetch(this._url(`/api/skills?${params.toString()}`));
    if (!res.ok) {
      const errText = await this._readErrorMessage(res);
      this._setStatus(`${this.t('skills.loadError')}${errText}`, 'error');
      return [];
    }

    const data = await res.json();
    this.skills = Array.isArray(data?.skills) ? data.skills : [];
    this._renderList();

    if (this.selectedSkillName) {
      const stillExists = this.skills.some((s) => getSkillName(s) === this.selectedSkillName);
      if (stillExists) {
        await this.previewSkill(this.selectedSkillName, this.selectedReferencePath);
      } else {
        this._clearPreview();
      }
    }
    return this.skills;
  }

  _sourceLabel(source) {
    if (source === 'workspace') return this.t('skills.sourceWorkspace');
    if (source === 'external') return this.t('skills.sourceExternal');
    return this.t('skills.sourceBuiltin');
  }

  _renderList() {
    const pane = this._els.listPane;
    pane.innerHTML = '';

    if (this.skills.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'skills-empty';
      empty.textContent = this.t('skills.empty');
      pane.appendChild(empty);
      return;
    }

    for (const entry of this.skills) {
      const name = getSkillName(entry);
      const description = getSkillDescription(entry);
      const apps = getSkillApps(entry);
      const refs = getSkillReferences(entry);
      const enabled = entry.enabled !== false;
      const source = entry.source || 'builtin';

      const card = document.createElement('div');
      card.className = 'skills-card';
      card.setAttribute('role', 'listitem');
      card.dataset.skillName = name;
      if (name === this.selectedSkillName) card.classList.add('is-selected');
      if (!enabled) card.classList.add('is-disabled');

      const topRow = document.createElement('div');
      topRow.className = 'skills-card-top';

      const titleBtn = document.createElement('button');
      titleBtn.type = 'button';
      titleBtn.className = 'skills-card-title';
      titleBtn.dataset.action = 'preview-skill';
      titleBtn.dataset.skillName = name;
      titleBtn.textContent = name;

      const switchLabel = document.createElement('label');
      switchLabel.className = 'skills-switch';
      switchLabel.title = enabled ? this.t('skills.enabled') : this.t('skills.disabled');

      const checkbox = document.createElement('input');
      checkbox.type = 'checkbox';
      checkbox.checked = enabled;
      checkbox.dataset.action = 'toggle-skill';
      checkbox.dataset.skillName = name;
      checkbox.setAttribute('aria-label', `${name} ${enabled ? this.t('skills.enabled') : this.t('skills.disabled')}`);

      const slider = document.createElement('span');
      slider.className = 'skills-switch-slider';
      switchLabel.appendChild(checkbox);
      switchLabel.appendChild(slider);

      topRow.appendChild(titleBtn);
      topRow.appendChild(switchLabel);

      const descEl = document.createElement('p');
      descEl.className = 'skills-card-desc';
      descEl.textContent = description;

      const metaRow = document.createElement('div');
      metaRow.className = 'skills-card-meta';

      const sourceBadge = document.createElement('span');
      sourceBadge.className = `skills-badge skills-badge-source is-${escapeHtml(source)}`;
      sourceBadge.textContent = this._sourceLabel(source);
      metaRow.appendChild(sourceBadge);

      for (const app of apps) {
        const appBadge = document.createElement('span');
        appBadge.className = 'skills-badge';
        appBadge.textContent = app;
        metaRow.appendChild(appBadge);
      }

      if (refs.length > 0) {
        const refBadge = document.createElement('span');
        refBadge.className = 'skills-badge';
        refBadge.textContent = `${this.t('skills.refs')}: ${refs.length}`;
        metaRow.appendChild(refBadge);
      }

      card.appendChild(topRow);
      card.appendChild(descEl);
      card.appendChild(metaRow);
      pane.appendChild(card);
    }
  }

  _clearPreview() {
    this.selectedSkillName = '';
    this.selectedReferencePath = '';
    this._els.previewHeader.hidden = true;
    this._els.previewRefs.hidden = true;
    this._els.previewNote.hidden = true;
    this._els.previewContent.textContent = this.t('skills.previewPlaceholder');
  }

  async previewSkill(name, referencePath = '') {
    this.selectedSkillName = name;
    this.selectedReferencePath = referencePath || '';
    this._renderList();

    const params = new URLSearchParams();
    if (this.selectedReferencePath) {
      params.set('referencePath', this.selectedReferencePath);
    }
    const qs = params.toString();
    const res = await fetch(this._url(`/api/skills/${encodeURIComponent(name)}${qs ? `?${qs}` : ''}`));
    if (!res.ok) {
      const errText = await this._readErrorMessage(res);
      this._setStatus(`${this.t('skills.loadError')}${errText}`, 'error');
      this._els.previewContent.textContent = errText;
      return;
    }

    const loaded = await res.json();
    const entry = this.skills.find((s) => getSkillName(s) === name);
    const refs = getSkillReferences(entry);

    this._els.previewHeader.hidden = false;
    this._els.previewName.textContent = loaded.name || name;
    this._els.previewBadges.textContent = `${this._sourceLabel(loaded.source || 'builtin')} · ${this.t('skills.rounds')}: ${loaded?.metadata?.maxRounds ?? getSkillMaxRounds(entry)}`;

    if (refs.length > 0) {
      this._els.previewRefs.hidden = false;
      this._els.previewRefs.innerHTML = '';
      const mainBtn = document.createElement('button');
      mainBtn.type = 'button';
      mainBtn.className = `skills-ref-pill${!this.selectedReferencePath ? ' is-active' : ''}`;
      mainBtn.dataset.action = 'load-ref';
      mainBtn.dataset.refPath = '';
      mainBtn.textContent = this.t('skills.backToMain');
      this._els.previewRefs.appendChild(mainBtn);

      for (const refPath of refs) {
        const refBtn = document.createElement('button');
        refBtn.type = 'button';
        refBtn.className = `skills-ref-pill${this.selectedReferencePath === refPath ? ' is-active' : ''}`;
        refBtn.dataset.action = 'load-ref';
        refBtn.dataset.refPath = refPath;
        refBtn.textContent = refPath.replace(/^references\//, '');
        this._els.previewRefs.appendChild(refBtn);
      }
    } else {
      this._els.previewRefs.hidden = true;
    }

    if (loaded.truncated) {
      this._els.previewNote.hidden = false;
      this._els.previewNote.textContent = this.t('skills.truncated');
    } else {
      this._els.previewNote.hidden = true;
    }

    this._els.previewContent.textContent = loaded.content || '';
  }

  async toggleSkill(name, enabled) {
    const res = await fetch(this._url(`/api/skills/${encodeURIComponent(name)}/toggle`), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: Boolean(enabled) })
    });

    if (!res.ok) {
      const errText = await this._readErrorMessage(res);
      this._setStatus(`${this.t('skills.toggleError')}${errText}`, 'error');
      await this.loadSkills();
      return;
    }

    const updated = await res.json();
    this.skills = this.skills.map((item) => (getSkillName(item) === name ? updated : item));
    this._renderList();
    this._setStatus(`${name} · ${updated.enabled ? this.t('skills.enabled') : this.t('skills.disabled')}`, 'ok');
  }

  async submitImport() {
    const name = this._els.importName.value.trim();
    const markdownContent = this._els.importContent.value;
    if (!name || !markdownContent.trim()) {
      this._setStatus(`${this.t('skills.importError')}name & content required`, 'error');
      return;
    }

    const res = await fetch(this._url('/api/skills/import'), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, markdownContent })
    });

    if (!res.ok) {
      const errText = await this._readErrorMessage(res);
      this._setStatus(`${this.t('skills.importError')}${errText}`, 'error');
      return;
    }

    const imported = await res.json();
    const importedName = getSkillName(imported) || name;
    this._els.importName.value = '';
    this._els.importContent.value = '';
    this.importVisible = false;
    this._els.importPanel.hidden = true;
    this._setStatus(`${this.t('skills.importSuccess')}${importedName}`, 'ok');
    this.selectedSkillName = importedName;
    this.selectedReferencePath = '';
    await this.loadSkills();
  }

  async _handleDrawerClick(ev) {
    const btn = ev.target.closest('button[data-action], button[data-filter]');
    if (!btn) return;

    if (btn.dataset.filter) {
      this.filterByApp = btn.dataset.filter === 'current';
      this._applyStaticLabels();
      await this.loadSkills();
      return;
    }

    const action = btn.dataset.action;
    if (action === 'close') {
      this.close();
    } else if (action === 'refresh') {
      this._setStatus('');
      await this.loadSkills();
    } else if (action === 'toggle-import') {
      this.importVisible = !this.importVisible;
      this._els.importPanel.hidden = !this.importVisible;
    } else if (action === 'submit-import') {
      await this.submitImport();
    } else if (action === 'preview-skill') {
      const name = btn.dataset.skillName;
      if (name) await this.previewSkill(name, '');
    } else if (action === 'load-ref') {
      if (this.selectedSkillName) {
        await this.previewSkill(this.selectedSkillName, btn.dataset.refPath || '');
      }
    } else if (action === 'use-skill') {
      if (this.selectedSkillName && this.onSelectSkill) {
        this.onSelectSkill(this.selectedSkillName);
        this.close();
      }
    }
  }

  async _handleDrawerChange(ev) {
    const target = ev.target;
    if (target.dataset?.action === 'toggle-skill') {
      const name = target.dataset.skillName;
      if (name) await this.toggleSkill(name, target.checked);
      return;
    }

    if (target.dataset?.field === 'import-file') {
      const file = target.files?.[0];
      if (!file) return;
      const text = await file.text();
      this._els.importContent.value = text;
      if (!this._els.importName.value.trim()) {
        const stem = file.name.replace(/\.md$/i, '').replace(/[^a-zA-Z0-9_-]/g, '-').slice(0, 64);
        this._els.importName.value = stem;
      }
      target.value = '';
    }
  }

  async _readErrorMessage(res) {
    try {
      const body = await res.json();
      return body?.error || `HTTP ${res.status}`;
    } catch {
      return `HTTP ${res.status}`;
    }
  }

  /**
   * Attach `/skill` autocomplete popover to a chat textarea or input element.
   * @param {HTMLTextAreaElement | HTMLInputElement} inputEl
   * @param {{ onSelectSkill?: (name: string) => void }} [opts]
   */
  attachSlashAutocomplete(inputEl, opts = {}) {
    if (!inputEl) return () => {};
    const onSelect = typeof opts.onSelectSkill === 'function' ? opts.onSelectSkill : this.onSelectSkill;

    const popup = document.createElement('div');
    popup.className = 'skills-slash-popup';
    popup.setAttribute('role', 'listbox');
    popup.hidden = true;
    document.body.appendChild(popup);

    let matches = [];
    let activeIndex = 0;
    let loadedOnce = false;

    const hide = () => {
      popup.hidden = true;
      matches = [];
      activeIndex = 0;
    };

    const positionPopup = () => {
      const rect = inputEl.getBoundingClientRect();
      popup.style.left = `${Math.max(8, Math.min(rect.left, window.innerWidth - 320))}px`;
      popup.style.bottom = `${Math.max(8, window.innerHeight - rect.top + 6)}px`;
      popup.style.width = `${Math.min(360, Math.max(240, rect.width))}px`;
    };

    const applySelection = (name) => {
      const current = inputEl.value || '';
      const spaceIdx = current.search(/\s/);
      const tail = spaceIdx >= 0 ? current.slice(spaceIdx) : ' ';
      inputEl.value = `/${name}${tail}`;
      inputEl.dispatchEvent(new Event('input', { bubbles: true }));
      if (onSelect) onSelect(name);
      hide();
      inputEl.focus();
    };

    const render = () => {
      popup.innerHTML = '';
      if (matches.length === 0) {
        const empty = document.createElement('div');
        empty.className = 'skills-slash-empty';
        empty.textContent = this.t('skills.slashEmpty');
        popup.appendChild(empty);
      } else {
        matches.forEach((entry, idx) => {
          const name = getSkillName(entry);
          const item = document.createElement('button');
          item.type = 'button';
          item.className = `skills-slash-item${idx === activeIndex ? ' is-active' : ''}`;
          item.setAttribute('role', 'option');
          item.setAttribute('aria-selected', idx === activeIndex ? 'true' : 'false');
          item.dataset.skillName = name;

          const nameSpan = document.createElement('span');
          nameSpan.className = 'skills-slash-name';
          nameSpan.textContent = `/${name}`;

          const descSpan = document.createElement('span');
          descSpan.className = 'skills-slash-desc';
          descSpan.textContent = getSkillDescription(entry);

          item.appendChild(nameSpan);
          item.appendChild(descSpan);
          item.addEventListener('mousedown', (ev) => {
            ev.preventDefault();
            applySelection(name);
          });
          popup.appendChild(item);
        });
      }
      positionPopup();
      popup.hidden = false;
    };

    const refreshMatches = async () => {
      const raw = inputEl.value || '';
      if (!raw.startsWith('/') || /\s/.test(raw)) {
        hide();
        return;
      }

      if (!loadedOnce && this.skills.length === 0) {
        loadedOnce = true;
        try {
          const params = new URLSearchParams({ includeDisabled: 'false' });
          if (this.appKind) params.set('appKind', this.appKind);
          const res = await fetch(this._url(`/api/skills?${params.toString()}`));
          if (res.ok) {
            const data = await res.json();
            this.skills = Array.isArray(data?.skills) ? data.skills : [];
          }
        } catch {
          hide();
          return;
        }
      }

      const query = raw.slice(1).toLowerCase();
      matches = this.skills
        .filter((s) => s.enabled !== false)
        .filter((s) => {
          const name = getSkillName(s).toLowerCase();
          const desc = getSkillDescription(s).toLowerCase();
          return !query || name.includes(query) || desc.includes(query);
        })
        .slice(0, 8);
      activeIndex = 0;
      render();
    };

    const onInput = () => { void refreshMatches(); };
    const onBlur = () => { setTimeout(hide, 120); };
    const onKeyDown = (ev) => {
      if (popup.hidden || matches.length === 0) return;
      if (ev.key === 'ArrowDown') {
        ev.preventDefault();
        activeIndex = (activeIndex + 1) % matches.length;
        render();
      } else if (ev.key === 'ArrowUp') {
        ev.preventDefault();
        activeIndex = (activeIndex - 1 + matches.length) % matches.length;
        render();
      } else if (ev.key === 'Tab' || ev.key === 'Enter') {
        ev.preventDefault();
        applySelection(getSkillName(matches[activeIndex]));
      } else if (ev.key === 'Escape') {
        ev.preventDefault();
        hide();
      }
    };

    inputEl.addEventListener('input', onInput);
    inputEl.addEventListener('blur', onBlur);
    inputEl.addEventListener('keydown', onKeyDown);

    const dispose = () => {
      inputEl.removeEventListener('input', onInput);
      inputEl.removeEventListener('blur', onBlur);
      inputEl.removeEventListener('keydown', onKeyDown);
      popup.remove();
    };
    this._autocompleteDisposers.push(dispose);
    return dispose;
  }

  dispose() {
    document.removeEventListener('keydown', this._onKeyDown);
    for (const dispose of this._autocompleteDisposers) {
      dispose();
    }
    this._autocompleteDisposers = [];
    this._root?.remove();
    this._root = null;
  }
}
