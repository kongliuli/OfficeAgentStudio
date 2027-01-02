// src/Studio.Web.Core/components/skills-panel.js
// Tab 3: Agent Skills Library (docked inside the 4-tab contextual panel)
// Supports browsing builtin/local/external skills, visual Create/Edit/Delete of local .officegit/skills/<name>/SKILL.md,
// and one-click Quick Trigger & MCP Exposure toggles with live i18n and strict CSP.

import { el, clear } from '../core/dom.js';
import { t } from '../core/i18n.js';

const ALL_APP_KINDS = ['excel', 'word', 'pdf', 'ppt'];
const VALID_SLUG_RE = /^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$/;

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

function getSkillTriggers(entry) {
  return Array.isArray(getMeta(entry).triggers) ? getMeta(entry).triggers : [];
}

function getSkillTools(entry) {
  const meta = getMeta(entry);
  if (Array.isArray(meta.recommendedTools)) return meta.recommendedTools;
  if (Array.isArray(meta.recommended_tools)) return meta.recommended_tools;
  return [];
}

function getSkillMaxRounds(entry) {
  const val = getMeta(entry).maxRounds ?? getMeta(entry).max_rounds;
  return Number.isFinite(val) ? val : 8;
}

function getSkillRefs(entry) {
  return Array.isArray(entry?.references) ? entry.references : [];
}

function isSkillEditable(entry) {
  if (typeof entry?.editable === 'boolean') return entry.editable;
  return (entry?.source || 'builtin') === 'workspace';
}

function isSkillQuickTrigger(entry) {
  return Boolean(entry?.quickTrigger ?? entry?.quick_trigger ?? false);
}

function isSkillMcpExposed(entry) {
  if (typeof entry?.mcpExposed === 'boolean') return entry.mcpExposed;
  if (typeof entry?.mcp_exposed === 'boolean') return entry.mcp_exposed;
  return true;
}

function splitCsv(raw) {
  return String(raw || '')
    .split(/[,，\n]/)
    .map((s) => s.trim())
    .filter(Boolean);
}

export class SkillsTabController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container
   * @param {string} [options.appKind]
   * @param {object} options.apiClient
   * @param {(name: string) => void} [options.onUseSkill]
   * @param {(skills: Array<object>) => void} [options.onSkillsChanged]
   */
  constructor(options) {
    this.container = options.container;
    this.appKind = options.appKind || '';
    this.apiClient = options.apiClient;
    this.onUseSkill = options.onUseSkill || null;
    this.onSkillsChanged = options.onSkillsChanged || null;

    this.filterByApp = Boolean(this.appKind);
    this.skills = [];
    this.selectedSkillName = '';
    this.selectedRefPath = '';
    this._loadedPreview = null;
    this._importVisible = false;
    this._editorVisible = false;
    this._editorMode = 'create'; // 'create' | 'edit'
    this._editingName = '';

    this._build();
  }

  _build() {
    this._btnNewSkill = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-primary oas-btn-sm',
      'data-i18n': 'skills.newSkill',
      text: t('skills.newSkill'),
      on: { click: () => this.openCreateEditor() }
    });

    this._btnImportToggle = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      'data-i18n': 'skills.importToggle',
      text: t('skills.importToggle'),
      on: {
        click: () => {
          this._importVisible = !this._importVisible;
          if (this._importVisible) {
            this._closeEditor();
          }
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
      el('div', { className: 'oas-panel-actions' }, this._btnNewSkill, this._btnImportToggle, this._btnRefresh)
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

    // Visual Local Skill Create/Edit Form
    this._editorTitle = el('span', { className: 'oas-skill-editor-title', text: t('skills.editorCreateTitle') });
    this._editorName = el('input', {
      type: 'text',
      className: 'oas-input',
      maxLength: 64,
      'data-i18n-placeholder': 'skills.fieldNamePh',
      placeholder: t('skills.fieldNamePh')
    });
    this._editorDesc = el('input', {
      type: 'text',
      className: 'oas-input',
      'data-i18n-placeholder': 'skills.fieldDescPh',
      placeholder: t('skills.fieldDescPh')
    });
    this._editorAppChecks = {};
    const appCheckEls = ALL_APP_KINDS.map((kind) => {
      const chk = el('input', { type: 'checkbox', value: kind });
      this._editorAppChecks[kind] = chk;
      return el('label', { className: 'oas-skill-editor-check' }, chk, document.createTextNode(kind));
    });
    this._editorMaxRounds = el('input', {
      type: 'number',
      className: 'oas-input',
      min: 1,
      max: 20,
      value: '8'
    });
    this._editorTriggers = el('input', {
      type: 'text',
      className: 'oas-input',
      'data-i18n-placeholder': 'skills.fieldTriggersPh',
      placeholder: t('skills.fieldTriggersPh')
    });
    this._editorTools = el('input', {
      type: 'text',
      className: 'oas-input',
      'data-i18n-placeholder': 'skills.fieldToolsPh',
      placeholder: t('skills.fieldToolsPh')
    });
    this._editorQuickTrigger = el('input', { type: 'checkbox' });
    this._editorMcpExposed = el('input', { type: 'checkbox', checked: true });
    this._editorBody = el('textarea', {
      className: 'oas-textarea',
      rows: 5,
      'data-i18n-placeholder': 'skills.fieldBodyPh',
      placeholder: t('skills.fieldBodyPh')
    });
    this._editorDeleteBtn = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-sm oas-btn-reject',
      'data-i18n': 'skills.deleteSkill',
      text: t('skills.deleteSkill'),
      hidden: true,
      on: { click: () => void this._submitDelete() }
    });

    this._editorPanel = el('section', { className: 'oas-skill-editor', hidden: true },
      el('div', { className: 'oas-skill-editor-head' },
        this._editorTitle,
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-btn-sm',
          'data-i18n': 'common.close',
          text: t('common.close'),
          on: { click: () => this._closeEditor() }
        })
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldName', text: t('skills.fieldName') }),
        this._editorName
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldDesc', text: t('skills.fieldDesc') }),
        this._editorDesc
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('span', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldApps', text: t('skills.fieldApps') }),
        el('div', { className: 'oas-skill-editor-row' }, ...appCheckEls)
      ),
      el('div', { className: 'oas-skill-editor-row' },
        el('div', { className: 'oas-skill-editor-field oas-flex-1' },
          el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldMaxRounds', text: t('skills.fieldMaxRounds') }),
          this._editorMaxRounds
        ),
        el('label', { className: 'oas-skill-editor-check' },
          this._editorQuickTrigger,
          el('span', { 'data-i18n': 'skills.quickTrigger', text: t('skills.quickTrigger') })
        ),
        el('label', { className: 'oas-skill-editor-check' },
          this._editorMcpExposed,
          el('span', { 'data-i18n': 'skills.mcpExpose', text: t('skills.mcpExpose') })
        )
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldTriggers', text: t('skills.fieldTriggers') }),
        this._editorTriggers
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldTools', text: t('skills.fieldTools') }),
        this._editorTools
      ),
      el('div', { className: 'oas-skill-editor-field' },
        el('label', { className: 'oas-skill-editor-label', 'data-i18n': 'skills.fieldBody', text: t('skills.fieldBody') }),
        this._editorBody
      ),
      el('div', { className: 'oas-skill-editor-actions' },
        this._editorDeleteBtn,
        el('div', { className: 'oas-skill-editor-actions-right' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft oas-btn-sm',
            'data-i18n': 'common.cancel',
            text: t('common.cancel'),
            on: { click: () => this._closeEditor() }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-primary oas-btn-sm',
            'data-i18n': 'common.save',
            text: t('common.save'),
            on: { click: () => void this._submitEditor() }
          })
        )
      )
    );

    // Import raw SKILL.md form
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
    this._btnEditPreview = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      'data-i18n': 'skills.editSkill',
      text: t('skills.editSkill'),
      hidden: true,
      on: {
        click: () => {
          if (this.selectedSkillName) {
            void this.openEditEditor(this.selectedSkillName);
          }
        }
      }
    });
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
      el('div', { className: 'oas-panel-actions' }, this._btnEditPreview, this._btnUseSkill)
    );
    this._previewRefs = el('div', { className: 'oas-skills-preview-refs', hidden: true });
    this._previewBody = el('pre', { className: 'oas-skills-preview-body', text: t('skills.previewPlaceholder') });
    this._previewSection = el('div', { className: 'oas-skills-preview' },
      this._previewHead,
      this._previewRefs,
      this._previewBody
    );

    clear(this.container);
    this.container.append(
      header,
      toolbar,
      this._editorPanel,
      this._importPanel,
      this._listEl,
      this._previewSection
    );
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

  _notifySkillsChanged() {
    this.onSkillsChanged?.(this.skills);
  }

  openCreateEditor() {
    this._editorMode = 'create';
    this._editingName = '';
    this._importVisible = false;
    this._importPanel.hidden = true;

    this._editorTitle.textContent = t('skills.editorCreateTitle');
    this._editorName.value = '';
    this._editorName.readOnly = false;
    this._editorDesc.value = '';
    for (const kind of ALL_APP_KINDS) {
      this._editorAppChecks[kind].checked = this.appKind ? kind === this.appKind : true;
    }
    this._editorMaxRounds.value = '8';
    this._editorTriggers.value = '';
    this._editorTools.value = '';
    this._editorQuickTrigger.checked = true;
    this._editorMcpExposed.checked = true;
    this._editorBody.value = '';
    this._editorDeleteBtn.hidden = true;

    this._editorVisible = true;
    this._editorPanel.hidden = false;
    this._editorName.focus();
  }

  async openEditEditor(name) {
    const entry = this.skills.find((s) => getSkillName(s) === name);
    if (!entry || !isSkillEditable(entry)) {
      this._setStatus(t('skills.readonlyHint'), 'error');
      return;
    }

    try {
      const loaded = await this.apiClient.loadSkill(name);
      this._editorMode = 'edit';
      this._editingName = name;
      this._importVisible = false;
      this._importPanel.hidden = true;

      this._editorTitle.textContent = t('skills.editorEditTitle', { name });
      this._editorName.value = name;
      this._editorName.readOnly = true;
      this._editorDesc.value = loaded?.metadata?.description || getSkillDesc(entry);

      const apps = new Set((loaded?.metadata?.apps || getSkillApps(entry)).map((a) => String(a).toLowerCase()));
      for (const kind of ALL_APP_KINDS) {
        this._editorAppChecks[kind].checked = apps.size === 0 || apps.has(kind);
      }

      this._editorMaxRounds.value = String(loaded?.metadata?.maxRounds ?? getSkillMaxRounds(entry));
      this._editorTriggers.value = (loaded?.metadata?.triggers || getSkillTriggers(entry)).join(', ');
      this._editorTools.value = (loaded?.metadata?.recommendedTools || getSkillTools(entry)).join(', ');
      this._editorQuickTrigger.checked = isSkillQuickTrigger(loaded ?? entry);
      this._editorMcpExposed.checked = isSkillMcpExposed(loaded ?? entry);
      this._editorBody.value = typeof loaded?.body === 'string' ? loaded.body : (loaded?.content || '');
      this._editorDeleteBtn.hidden = false;

      this._editorVisible = true;
      this._editorPanel.hidden = false;
      this._editorDesc.focus();
    } catch (err) {
      this._setStatus(t('skills.loadError', { error: err instanceof Error ? err.message : String(err) }), 'error');
    }
  }

  _closeEditor() {
    this._editorVisible = false;
    this._editorPanel.hidden = true;
    this._editingName = '';
  }

  async loadSkills() {
    try {
      const data = await this.apiClient.listSkills({
        appKind: this.filterByApp ? this.appKind : '',
        includeDisabled: true
      });
      this.skills = Array.isArray(data?.skills) ? data.skills : [];
      this._renderList();
      this._notifySkillsChanged();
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
      const editable = isSkillEditable(entry);
      const quickTrigger = isSkillQuickTrigger(entry);
      const mcpExposed = isSkillMcpExposed(entry);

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
        el('span', {
          className: `oas-skill-badge${editable ? ' is-editable' : ''}`,
          text: editable ? t('skills.editableBadge') : t('skills.readonlyBadge')
        }),
        ...apps.map((a) => el('span', { className: 'oas-skill-badge', text: a }))
      ];
      if (refs.length > 0) {
        metaBadges.push(el('span', { className: 'oas-skill-badge', text: `${t('skills.refs')}: ${refs.length}` }));
      }

      const controls = [
        el('button', {
          type: 'button',
          className: `oas-skill-toggle-pill is-quick${quickTrigger ? ' is-on' : ''}`,
          'aria-pressed': quickTrigger ? 'true' : 'false',
          title: quickTrigger ? t('skills.quickTriggerOn') : t('skills.quickTriggerOff'),
          text: `⚡ ${t('skills.quickTrigger')}`,
          on: { click: () => void this._updateSkillConfig(name, { quickTrigger: !quickTrigger }) }
        }),
        el('button', {
          type: 'button',
          className: `oas-skill-toggle-pill is-mcp${mcpExposed ? ' is-on' : ''}`,
          'aria-pressed': mcpExposed ? 'true' : 'false',
          title: mcpExposed ? t('skills.mcpExposed') : t('skills.mcpHidden'),
          text: mcpExposed ? t('skills.mcpExposed') : t('skills.mcpHidden'),
          on: { click: () => void this._updateSkillConfig(name, { mcpExposed: !mcpExposed }) }
        })
      ];

      if (enabled && this.onUseSkill) {
        controls.push(el('button', {
          type: 'button',
          className: 'oas-skill-toggle-pill is-action',
          title: t('skills.useInChat'),
          text: `▶ ${t('skills.quickRun')}`,
          on: { click: () => this.onUseSkill(name) }
        }));
      }

      if (editable) {
        controls.push(el('button', {
          type: 'button',
          className: 'oas-skill-toggle-pill',
          title: t('skills.editSkill'),
          text: `✎ ${t('skills.editSkill')}`,
          on: { click: () => void this.openEditEditor(name) }
        }));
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
        el('div', { className: 'oas-skill-meta' }, ...metaBadges),
        el('div', { className: 'oas-skill-controls' }, ...controls)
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
    this._btnEditPreview.hidden = true;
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
    const editable = isSkillEditable(loaded ?? entry);

    this._previewHead.hidden = false;
    this._btnEditPreview.hidden = !editable;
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
      this._notifySkillsChanged();
      this._setStatus(`${name} · ${updated.enabled !== false ? t('skills.enabled') : t('skills.disabled')}`, 'ok');
    } catch (err) {
      this._setStatus(t('skills.toggleError', { error: err instanceof Error ? err.message : String(err) }), 'error');
      await this.loadSkills();
    }
  }

  async _updateSkillConfig(name, config) {
    try {
      const updated = await this.apiClient.updateSkillConfig(name, config);
      this.skills = this.skills.map((s) => (getSkillName(s) === name ? updated : s));
      this._renderList();
      this._notifySkillsChanged();
      const parts = [name];
      if (typeof config.quickTrigger === 'boolean') {
        parts.push(isSkillQuickTrigger(updated) ? t('skills.quickTriggerOn') : t('skills.quickTriggerOff'));
      }
      if (typeof config.mcpExposed === 'boolean') {
        parts.push(isSkillMcpExposed(updated) ? t('skills.mcpExposed') : t('skills.mcpHidden'));
      }
      this._setStatus(parts.join(' · '), 'ok');
    } catch (err) {
      this._setStatus(t('skills.configError', { error: err instanceof Error ? err.message : String(err) }), 'error');
      await this.loadSkills();
    }
  }

  async _submitEditor() {
    const name = this._editorName.value.trim();
    const body = this._editorBody.value.trim();
    if (!VALID_SLUG_RE.test(name) || !body) {
      this._setStatus(t('skills.saveError', { error: t('skills.saveValidation') }), 'error');
      return;
    }

    const apps = ALL_APP_KINDS.filter((kind) => this._editorAppChecks[kind].checked);
    const parsedRounds = Number.parseInt(this._editorMaxRounds.value, 10);
    const maxRounds = Number.isFinite(parsedRounds) ? Math.min(20, Math.max(1, parsedRounds)) : 8;

    const payload = {
      name,
      description: this._editorDesc.value.trim(),
      apps,
      triggers: splitCsv(this._editorTriggers.value),
      recommendedTools: splitCsv(this._editorTools.value),
      maxRounds,
      body,
      quickTrigger: this._editorQuickTrigger.checked,
      mcpExposed: this._editorMcpExposed.checked
    };

    try {
      const saved = this._editorMode === 'edit'
        ? await this.apiClient.updateSkill(this._editingName, payload)
        : await this.apiClient.createSkill(payload);
      const savedName = getSkillName(saved) || name;
      this._closeEditor();
      this._setStatus(t('skills.saveSuccess', { name: savedName }), 'ok');
      this.selectedSkillName = savedName;
      this.selectedRefPath = '';
      await this.loadSkills();
    } catch (err) {
      this._setStatus(t('skills.saveError', { error: err instanceof Error ? err.message : String(err) }), 'error');
    }
  }

  async _submitDelete() {
    const name = this._editingName;
    if (!name) return;
    const confirmed = typeof window.confirm === 'function'
      ? window.confirm(t('skills.confirmDelete', { name }))
      : true;
    if (!confirmed) return;

    try {
      await this.apiClient.deleteSkill(name);
      this._closeEditor();
      if (this.selectedSkillName === name) {
        this._clearPreview();
      }
      this._setStatus(t('skills.deleteSuccess', { name }), 'ok');
      await this.loadSkills();
    } catch (err) {
      this._setStatus(t('skills.deleteError', { error: err instanceof Error ? err.message : String(err) }), 'error');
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
    if (this._editorVisible) {
      this._editorTitle.textContent = this._editorMode === 'edit'
        ? t('skills.editorEditTitle', { name: this._editingName })
        : t('skills.editorCreateTitle');
    }
    this._renderList();
    if (this._loadedPreview) {
      this._renderPreview();
    } else {
      this._previewBody.textContent = t('skills.previewPlaceholder');
    }
  }
}
