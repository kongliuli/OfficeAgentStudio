// src/Studio.Web.Core/components/skills-panel.js
// Tab 3: Agent Skills Library (docked inside the 4-tab contextual panel, supporting 13+ SKILL.md workflows & live i18n)

import { el, clear } from '../core/dom.js';
import { t } from '../core/i18n.js';

function getMeta(entry) {
  return entry?.metadata || entry?.Metadata || {};
}

function getSkillName(entry) {
  return getMeta(entry).name || entry?.name || '';
}

function getSkillDesc(entry) {
  return getMeta(entry).description || entry?.description || '';
}

function getSkillApps(entry) {
  return Array.isArray(getMeta(entry).apps) ? getMeta(entry).apps : [];
}

function getSkillMaxRounds(entry) {
  const val = getMeta(entry).maxRounds ?? getMeta(entry).max_rounds;
  return Number.isFinite(val) ? val : 8;
}

function getSkillRefs(entry) {
  return Array.isArray(entry?.references) ? entry.references : [];
}

export class SkillsTabController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container
   * @param {string} [options.appKind]
   * @param {object} options.apiClient
   * @param {(name: string) => void} [options.onUseSkill]
   */
  constructor(options) {
    this.container = options.container;
    this.appKind = options.appKind || '';
    this.apiClient = options.apiClient;
    this.onUseSkill = options.onUseSkill || null;

    this.filterByApp = Boolean(this.appKind);
    this.skills = [];
    this.selectedSkillName = '';
    this.selectedRefPath = '';
    this._loadedPreview = null;
    this._importVisible = false;

    this._build();
  }

  _build() {
    this._btnImportToggle = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      'data-i18n': 'skills.importToggle',
      text: t('skills.importToggle'),
      on: {
        click: () => {
          this._importVisible = !this._importVisible;
          this._importPanel.hidden = !this._importVisible;
        }
      }
    });

    this._btnRefresh = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      'data-i18n': 'skills.refresh',
      text: t('skills.refresh'),
      on: {
        click: () => {
          this._setStatus('');
          void this.loadSkills();
        }
      }
    });

    const header = el('div', { className: 'oas-panel-header' },
      el('div', { className: 'oas-panel-title-group' },
        el('div', { className: 'oas-panel-title', 'data-i18n': 'skills.title', text: t('skills.title') }),
        el('div', { className: 'oas-panel-sub', 'data-i18n': 'skills.subtitle', text: t('skills.subtitle') })
      ),
      el('div', { className: 'oas-panel-actions' }, this._btnImportToggle, this._btnRefresh)
    );

    this._filterCurrentBtn = el('button', {
      type: 'button',
      className: `oas-skills-chip${this.filterByApp ? ' is-active' : ''}`,
      'data-i18n': 'skills.filterCurrent',
      text: t('skills.filterCurrent'),
      hidden: !this.appKind,
      on: {
        click: () => {
          this.filterByApp = true;
          this._syncFilterChips();
          void this.loadSkills();
        }
      }
    });

    this._filterAllBtn = el('button', {
      type: 'button',
      className: `oas-skills-chip${!this.filterByApp ? ' is-active' : ''}`,
      'data-i18n': 'skills.filterAll',
      text: t('skills.filterAll'),
      on: {
        click: () => {
          this.filterByApp = false;
          this._syncFilterChips();
          void this.loadSkills();
        }
      }
    });

    this._statusEl = el('span', { className: 'oas-skills-status', role: 'status', 'aria-live': 'polite' });

    const toolbar = el('div', { className: 'oas-panel-toolbar' },
      el('div', { className: 'oas-panel-row' }, this._filterCurrentBtn, this._filterAllBtn, this._statusEl)
    );

    // Import form
    this._importName = el('input', {
      type: 'text',
      className: 'oas-input oas-flex-1',
      maxLength: 64,
      'data-i18n-placeholder': 'skills.importNamePlaceholder',
      placeholder: t('skills.importNamePlaceholder')
    });
    this._importFileInput = el('input', {
      type: 'file',
      accept: '.md,text/markdown,text/plain',
      hidden: true,
      on: {
        change: async () => {
          const file = this._importFileInput.files?.[0];
          if (!file) return;
          this._importContent.value = await file.text();
          if (!this._importName.value.trim()) {
            this._importName.value = file.name.replace(/\.md$/i, '').replace(/[^a-zA-Z0-9_-]/g, '-').slice(0, 64);
          }
          this._importFileInput.value = '';
        }
      }
    });
    this._importContent = el('textarea', {
      className: 'oas-textarea',
      rows: 4,
      'data-i18n-placeholder': 'skills.importContentPlaceholder',
      placeholder: t('skills.importContentPlaceholder')
    });
    this._importPanel = el('section', { className: 'oas-skills-import', hidden: true },
      el('div', { className: 'oas-panel-row' },
        this._importName,
        this._importFileInput,
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-btn-sm',
          'data-i18n': 'skills.importFileBtn',
          text: t('skills.importFileBtn'),
          on: { click: () => this._importFileInput.click() }
        })
      ),
      this._importContent,
      el('div', { className: 'oas-panel-row' },
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-primary oas-btn-sm',
          'data-i18n': 'skills.importSubmit',
          text: t('skills.importSubmit'),
          on: { click: () => void this._submitImport() }
        })
      )
    );

    this._listEl = el('div', { className: 'oas-skills-list', role: 'list' });

    // Preview footer inside docked panel
    this._previewName = el('strong', { className: 'oas-panel-title' });
    this._previewMeta = el('div', { className: 'oas-panel-sub' });
    this._btnUseSkill = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-primary oas-btn-sm',
      'data-i18n': 'skills.useInChat',
      text: t('skills.useInChat'),
      hidden: !this.onUseSkill,
      on: {
        click: () => {
          if (this.selectedSkillName && this.onUseSkill) {
            this.onUseSkill(this.selectedSkillName);
          }
        }
      }
    });
    this._previewHead = el('div', { className: 'oas-skills-preview-head', hidden: true },
      el('div', { className: 'oas-panel-title-group' }, this._previewName, this._previewMeta),
      this._btnUseSkill
    );
    this._previewRefs = el('div', { className: 'oas-skills-preview-refs', hidden: true });
    this._previewBody = el('pre', { className: 'oas-skills-preview-body', text: t('skills.previewPlaceholder') });
    this._previewSection = el('div', { className: 'oas-skills-preview' },
      this._previewHead,
      this._previewRefs,
      this._previewBody
    );

    clear(this.container);
    this.container.append(header, toolbar, this._importPanel, this._listEl, this._previewSection);
  }

  _syncFilterChips() {
    this._filterCurrentBtn.classList.toggle('is-active', this.filterByApp && Boolean(this.appKind));
    this._filterAllBtn.classList.toggle('is-active', !this.filterByApp || !this.appKind);
  }

  _setStatus(message, kind = '') {
    this._statusEl.textContent = message || '';
    this._statusEl.className = kind ? `oas-skills-status is-${kind}` : 'oas-skills-status';
  }

  _sourceLabel(source) {
    if (source === 'workspace') return t('skills.sourceWorkspace');
    if (source === 'external') return t('skills.sourceExternal');
    return t('skills.sourceBuiltin');
  }

  async loadSkills() {
    try {
      const data = await this.apiClient.listSkills({
        appKind: this.filterByApp ? this.appKind : '',
        includeDisabled: true
      });
      this.skills = Array.isArray(data?.skills) ? data.skills : [];
      this._renderList();
      if (this.selectedSkillName) {
        const exists = this.skills.some((s) => getSkillName(s) === this.selectedSkillName);
        if (exists) {
          await this.previewSkill(this.selectedSkillName, this.selectedRefPath);
        } else {
          this._clearPreview();
        }
      }
      return this.skills;
    } catch (err) {
      this._setStatus(t('skills.loadError', { error: err instanceof Error ? err.message : String(err) }), 'error');
      return [];
    }
  }

  _renderList() {
    clear(this._listEl);
    if (this.skills.length === 0) {
      this._listEl.appendChild(el('div', { className: 'oas-empty-state', text: t('skills.empty') }));
      return;
    }

    for (const entry of this.skills) {
      const name = getSkillName(entry);
      const desc = getSkillDesc(entry);
      const apps = getSkillApps(entry);
      const refs = getSkillRefs(entry);
      const enabled = entry.enabled !== false;
      const source = entry.source || 'builtin';

      const checkbox = el('input', {
        type: 'checkbox',
        checked: enabled,
        'aria-label': `${name} ${enabled ? t('skills.enabled') : t('skills.disabled')}`,
        on: {
          change: () => void this._toggleSkill(name, checkbox.checked)
        }
      });

      const metaBadges = [
        el('span', { className: `oas-skill-badge is-${source}`, text: this._sourceLabel(source) }),
        ...apps.map((a) => el('span', { className: 'oas-skill-badge', text: a }))
      ];
      if (refs.length > 0) {
        metaBadges.push(el('span', { className: 'oas-skill-badge', text: `${t('skills.refs')}: ${refs.length}` }));
      }

      const card = el('div', {
        className: `oas-skill-card${name === this.selectedSkillName ? ' is-selected' : ''}${!enabled ? ' is-disabled' : ''}`,
        role: 'listitem',
        dataset: { skillName: name }
      },
        el('div', { className: 'oas-skill-card-top' },
          el('button', {
            type: 'button',
            className: 'oas-skill-title-btn',
            text: name,
            on: { click: () => void this.previewSkill(name, '') }
          }),
          checkbox
        ),
        el('p', { className: 'oas-skill-desc', text: desc }),
        el('div', { className: 'oas-skill-meta' }, ...metaBadges)
      );

      this._listEl.appendChild(card);
    }
  }

  _clearPreview() {
    this.selectedSkillName = '';
    this.selectedRefPath = '';
    this._loadedPreview = null;
    this._previewHead.hidden = true;
    this._previewRefs.hidden = true;
    this._previewBody.textContent = t('skills.previewPlaceholder');
  }

  async previewSkill(name, refPath = '') {
    this.selectedSkillName = name;
    this.selectedRefPath = refPath || '';
    this._renderList();

    try {
      const loaded = await this.apiClient.loadSkill(name, this.selectedRefPath);
      this._loadedPreview = loaded;
      this._renderPreview();
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      this._setStatus(t('skills.loadError', { error: msg }), 'error');
      this._previewBody.textContent = msg;
    }
  }

  _renderPreview() {
    const loaded = this._loadedPreview;
    if (!loaded || !this.selectedSkillName) {
      this._clearPreview();
      return;
    }
    const entry = this.skills.find((s) => getSkillName(s) === this.selectedSkillName);
    const refs = getSkillRefs(entry);

    this._previewHead.hidden = false;
    this._previewName.textContent = loaded.name || this.selectedSkillName;
    const rounds = loaded?.metadata?.maxRounds ?? getSkillMaxRounds(entry);
    this._previewMeta.textContent = `${this._sourceLabel(loaded.source || 'builtin')} · ${t('skills.rounds')}: ${rounds}`;

    clear(this._previewRefs);
    if (refs.length > 0) {
      this._previewRefs.hidden = false;
      this._previewRefs.appendChild(el('button', {
        type: 'button',
        className: `oas-skills-chip${!this.selectedRefPath ? ' is-active' : ''}`,
        text: t('skills.backToMain'),
        on: { click: () => void this.previewSkill(this.selectedSkillName, '') }
      }));
      for (const rp of refs) {
        this._previewRefs.appendChild(el('button', {
          type: 'button',
          className: `oas-skills-chip${this.selectedRefPath === rp ? ' is-active' : ''}`,
          text: rp.replace(/^references\//, ''),
          on: { click: () => void this.previewSkill(this.selectedSkillName, rp) }
        }));
      }
    } else {
      this._previewRefs.hidden = true;
    }

    const bodyText = loaded.truncated
      ? `${loaded.content || ''}\n\n[${t('skills.truncated')}]`
      : (loaded.content || '');
    this._previewBody.textContent = bodyText;
  }

  async _toggleSkill(name, enabled) {
    try {
      const updated = await this.apiClient.toggleSkill(name, enabled);
      this.skills = this.skills.map((s) => (getSkillName(s) === name ? updated : s));
      this._renderList();
      this._setStatus(`${name} · ${updated.enabled !== false ? t('skills.enabled') : t('skills.disabled')}`, 'ok');
    } catch (err) {
      this._setStatus(t('skills.toggleError', { error: err instanceof Error ? err.message : String(err) }), 'error');
      await this.loadSkills();
    }
  }

  async _submitImport() {
    const name = this._importName.value.trim();
    const markdownContent = this._importContent.value;
    if (!name || !markdownContent.trim()) {
      this._setStatus(t('skills.importError', { error: t('skills.importValidation') }), 'error');
      return;
    }
    try {
      const imported = await this.apiClient.importSkill({ name, markdownContent });
      const importedName = getSkillName(imported) || name;
      this._importName.value = '';
      this._importContent.value = '';
      this._importVisible = false;
      this._importPanel.hidden = true;
      this._setStatus(t('skills.importSuccess', { name: importedName }), 'ok');
      this.selectedSkillName = importedName;
      this.selectedRefPath = '';
      await this.loadSkills();
    } catch (err) {
      this._setStatus(t('skills.importError', { error: err instanceof Error ? err.message : String(err) }), 'error');
    }
  }

  refreshLocale() {
    this._renderList();
    if (this._loadedPreview) {
      this._renderPreview();
    } else {
      this._previewBody.textContent = t('skills.previewPlaceholder');
    }
  }
}
