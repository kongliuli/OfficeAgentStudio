// src/Studio.Web.Core/components/contextual-panel.js
// Unified Right-Side 4-Tab Contextual Panel:
//   1. assistant — AI Assistant (AI 助手)
//   2. versions  — Version Graph / LayerFS (版本线)
//   3. skills    — Agent Skills (技能)
//   4. cursors   — Live Cursors / Multi-Cursor Presence (动态光标)
// Full WAI-ARIA tablist keyboard navigation, strict CSP, and live bilingual i18n.

import { createElement, clearElement } from '../dom.js';
import { t, applyI18nToDom, onLocaleChange } from '../i18n.js';
import { renderLayerFsGraph } from './version-graph.js';

export const CONTEXTUAL_TABS = Object.freeze([
  { id: 'assistant', labelKey: 'panel.tab.assistant' },
  { id: 'versions', labelKey: 'panel.tab.versions' },
  { id: 'skills', labelKey: 'panel.tab.skills' },
  { id: 'cursors', labelKey: 'panel.tab.cursors' }
]);

const TAB_IDS = CONTEXTUAL_TABS.map((tab) => tab.id);

export class ContextualPanelController {
  /**
   * @param {object} [options]
   * @param {{ id?: string, name?: string, nameKey?: string }} [options.product]
   * @param {'assistant'|'versions'|'skills'|'cursors'} [options.initialTab]
   * @param {boolean} [options.open]
   * @param {(tabId: string) => void} [options.onTabChange]
   * @param {(isOpen: boolean) => void} [options.onOpenChange]
   * @param {object} [options.assistant]
   * @param {object} [options.versions]
   * @param {object} [options.skills]
   * @param {object} [options.cursors]
   */
  constructor(options = {}) {
    this.product = {
      id: options.product?.id || 'studio',
      name: options.product?.name || '',
      nameKey: options.product?.nameKey || ''
    };
    this.activeTab = TAB_IDS.includes(options.initialTab) ? options.initialTab : 'assistant';
    this.isOpen = options.open !== false;

    this.callbacks = {
      onTabChange: options.onTabChange || null,
      onOpenChange: options.onOpenChange || null,
      // Assistant hooks
      onSendMessage: options.assistant?.onSendMessage || null,
      onClearChat: options.assistant?.onClearChat || null,
      onOpenSettings: options.assistant?.onOpenSettings || null,
      onApproveAction: options.assistant?.onApproveAction || null,
      onRejectAction: options.assistant?.onRejectAction || null,
      // Version Graph hooks
      onBranchChange: options.versions?.onBranchChange || null,
      onNewBranch: options.versions?.onNewBranch || null,
      onSaveSnapshot: options.versions?.onSaveSnapshot || null,
      onDiff: options.versions?.onDiff || null,
      onRestore: options.versions?.onRestore || null,
      onForkFromCommit: options.versions?.onForkFromCommit || null,
      onReplayCommit: options.versions?.onReplayCommit || null,
      // Skills hooks
      onRefreshSkills: options.skills?.onRefreshSkills || null,
      onFilterSkills: options.skills?.onFilterSkills || null,
      onToggleSkill: options.skills?.onToggleSkill || null,
      onPreviewSkill: options.skills?.onPreviewSkill || null,
      onImportSkill: options.skills?.onImportSkill || null,
      onUseSkill: options.skills?.onUseSkill || null,
      // Cursors hooks
      onToggleCursorVisibility: options.cursors?.onToggleCursorVisibility || null,
      onCursorDemo: options.cursors?.onCursorDemo || null,
      onClearCursors: options.cursors?.onClearCursors || null,
      onFollowCursor: options.cursors?.onFollowCursor || null
    };

    // Internal view state for live i18n re-renders
    this._state = {
      contextDoc: '',
      modelName: '',
      modelReady: false,
      messages: [],
      quickPrompts: [],
      approvals: [],
      graph: { commits: [], branches: [] },
      activeBranchId: 'main',
      selectedDiffCommits: [],
      diffText: '',
      skills: [],
      skillFilter: 'current',
      selectedSkillName: '',
      skillPreview: null,
      skillImportOpen: false,
      cursors: [],
      cursorOverlayVisible: true,
      followingCursorId: ''
    };

    this._els = {
      tabs: new Map(),
      panels: new Map()
    };

    this.element = this._buildDom();
    this._unsubLocale = onLocaleChange(() => this._refreshLocale());

    this._syncTabs();
    this._renderAssistant();
    this._renderVersions();
    this._renderSkills();
    this._renderCursors();
    applyI18nToDom(this.element);
  }

  _getProductDisplayName() {
    if (this.product.nameKey) return t(this.product.nameKey);
    return this.product.name || t('topbar.defaultProduct');
  }

  _buildDom() {
    // Tab bar (4 tabs)
    const tablist = createElement('div', {
      className: 'studio-panel-tabs',
      attrs: {
        role: 'tablist',
        'data-i18n-aria': 'panel.tabs.ariaLabel'
      },
      listeners: {
        keydown: (ev) => this._handleTablistKeydown(ev)
      }
    });

    for (const tab of CONTEXTUAL_TABS) {
      const labelSpan = createElement('span', { attrs: { 'data-i18n': tab.labelKey } });
      const children = [labelSpan];
      let badgeEl = null;
      if (tab.id === 'cursors') {
        badgeEl = createElement('span', {
          className: 'studio-tab-badge',
          textContent: '0',
          hidden: true
        });
        children.push(badgeEl);
      }

      const tabBtn = createElement('button', {
        type: 'button',
        id: `studio-tab-${tab.id}`,
        className: 'studio-panel-tab',
        dataset: { tabId: tab.id },
        attrs: {
          role: 'tab',
          'aria-controls': `studio-tabpanel-${tab.id}`,
          'aria-selected': String(tab.id === this.activeTab),
          tabindex: tab.id === this.activeTab ? '0' : '-1'
        },
        listeners: {
          click: () => this.setActiveTab(tab.id)
        }
      }, children);

      this._els.tabs.set(tab.id, { button: tabBtn, badge: badgeEl });
      tablist.appendChild(tabBtn);
    }

    const panelBody = createElement('div', { className: 'studio-panel-body' }, [
      this._buildAssistantPanel(),
      this._buildVersionsPanel(),
      this._buildSkillsPanel(),
      this._buildCursorsPanel()
    ]);

    return createElement('aside', {
      className: 'studio-context-panel',
      attrs: { 'data-i18n-aria': 'panel.ariaLabel' }
    }, [tablist, panelBody]);
  }

  _buildTabPanelShell(tabId, children) {
    const panel = createElement('section', {
      id: `studio-tabpanel-${tabId}`,
      className: 'studio-tabpanel',
      dataset: { tabPanel: tabId },
      hidden: tabId !== this.activeTab,
      attrs: {
        role: 'tabpanel',
        'aria-labelledby': `studio-tab-${tabId}`,
        tabindex: '0'
      }
    }, children);
    this._els.panels.set(tabId, panel);
    return panel;
  }

  _buildAssistantPanel() {
    const contextSub = createElement('div', { className: 'studio-tabpanel-sub' });
    const modelPill = createElement('button', {
      type: 'button',
      className: 'studio-model-pill',
      attrs: { 'data-i18n-title': 'assistant.configModel.title' },
      listeners: { click: () => this.callbacks.onOpenSettings?.() }
    });
    const clearBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-icon',
      attrs: { 'data-i18n-title': 'assistant.clear.title', 'data-i18n-aria': 'assistant.clear.title' },
      textContent: '↺',
      listeners: {
        click: () => {
          this._state.messages = [];
          this._renderAssistantMessages();
          this.callbacks.onClearChat?.();
        }
      }
    });

    const header = createElement('div', { className: 'studio-tabpanel-header' }, [
      createElement('div', { className: 'studio-tabpanel-title-wrap' }, [
        createElement('div', { className: 'studio-tabpanel-title', attrs: { 'data-i18n': 'assistant.title' } }),
        contextSub
      ]),
      createElement('div', { className: 'studio-tabpanel-actions' }, [modelPill, clearBtn])
    ]);

    const approvalsBox = createElement('div', { className: 'studio-approvals', hidden: true });
    const messagesScroll = createElement('div', { className: 'studio-tabpanel-scroll' });
    const quickPromptsEl = createElement('div', { className: 'studio-quick-prompts', hidden: true });

    const chatInput = createElement('textarea', {
      className: 'studio-composer-input',
      rows: 2,
      attrs: { 'data-i18n-placeholder': 'assistant.inputPlaceholder' },
      listeners: {
        keydown: (ev) => {
          if (ev.key === 'Enter' && !ev.shiftKey) {
            ev.preventDefault();
            this._submitChatInput();
          }
        }
      }
    });
    const sendBtn = createElement('button', {
      type: 'button',
      className: 'studio-send-btn',
      attrs: { 'data-i18n-title': 'assistant.send.title', 'data-i18n-aria': 'assistant.send.title' },
      textContent: '↑',
      listeners: { click: () => this._submitChatInput() }
    });

    const composerWrap = createElement('div', { className: 'studio-chat-composer-wrap' }, [
      quickPromptsEl,
      createElement('div', { className: 'studio-composer' }, [chatInput, sendBtn]),
      createElement('div', { className: 'studio-composer-hint', attrs: { 'data-i18n': 'assistant.hint' } })
    ]);

    this._els.assistant = {
      contextSub,
      modelPill,
      approvalsBox,
      messagesScroll,
      quickPromptsEl,
      chatInput,
      sendBtn
    };

    return this._buildTabPanelShell('assistant', [header, approvalsBox, messagesScroll, composerWrap]);
  }

  _buildVersionsPanel() {
    const header = createElement('div', { className: 'studio-tabpanel-header' }, [
      createElement('div', { className: 'studio-tabpanel-title-wrap' }, [
        createElement('div', { className: 'studio-tabpanel-title', attrs: { 'data-i18n': 'versions.title' } }),
        createElement('div', { className: 'studio-tabpanel-sub', attrs: { 'data-i18n': 'versions.sub' } })
      ])
    ]);

    const branchSelect = createElement('select', {
      className: 'studio-select',
      attrs: { 'data-i18n-title': 'versions.branchTitle', 'data-i18n-aria': 'versions.branchTitle' },
      listeners: {
        change: () => {
          this._state.activeBranchId = branchSelect.value;
          this.callbacks.onBranchChange?.(branchSelect.value);
          this._renderVersionGraphOnly();
        }
      }
    });

    const newBranchBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'versions.newBranch', 'data-i18n-title': 'versions.newBranch.title' },
      listeners: { click: () => this.callbacks.onNewBranch?.(this._state.activeBranchId) }
    });

    const saveBaseBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'versions.saveBase' },
      listeners: { click: () => this.callbacks.onSaveSnapshot?.() }
    });

    const diffBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      disabled: true,
      attrs: { 'data-i18n': 'versions.diff', 'data-i18n-title': 'versions.diff.title' },
      listeners: { click: () => this.callbacks.onDiff?.([...this._state.selectedDiffCommits]) }
    });

    const controls = createElement('div', { className: 'studio-version-controls' }, [
      createElement('div', { className: 'studio-version-row' }, [
        createElement('span', { className: 'studio-field-label', attrs: { 'data-i18n': 'versions.branchLabel' } }),
        branchSelect,
        newBranchBtn
      ]),
      createElement('div', { className: 'studio-version-row' }, [saveBaseBtn, diffBtn])
    ]);

    const diffBox = createElement('div', { className: 'studio-diff-box', hidden: true });
    const graphHost = createElement('div', { className: 'studio-tabpanel-scroll' });

    this._els.versions = { branchSelect, diffBtn, diffBox, graphHost };

    return this._buildTabPanelShell('versions', [header, controls, diffBox, graphHost]);
  }

  _buildSkillsPanel() {
    const toggleImportBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'skills.importToggle' },
      listeners: {
        click: () => {
          this._state.skillImportOpen = !this._state.skillImportOpen;
          this._els.skills.importPanel.hidden = !this._state.skillImportOpen;
        }
      }
    });
    const refreshBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'common.refresh' },
      listeners: { click: () => this.callbacks.onRefreshSkills?.() }
    });

    const header = createElement('div', { className: 'studio-tabpanel-header' }, [
      createElement('div', { className: 'studio-tabpanel-title-wrap' }, [
        createElement('div', { className: 'studio-tabpanel-title', attrs: { 'data-i18n': 'skills.title' } }),
        createElement('div', { className: 'studio-tabpanel-sub', attrs: { 'data-i18n': 'skills.sub' } })
      ]),
      createElement('div', { className: 'studio-tabpanel-actions' }, [toggleImportBtn, refreshBtn])
    ]);

    const filterCurrentBtn = createElement('button', {
      type: 'button',
      className: 'studio-chip is-active',
      dataset: { skillFilter: 'current' },
      attrs: { 'data-i18n': 'skills.filterCurrent' },
      listeners: { click: () => this._setSkillFilter('current') }
    });
    const filterAllBtn = createElement('button', {
      type: 'button',
      className: 'studio-chip',
      dataset: { skillFilter: 'all' },
      attrs: { 'data-i18n': 'skills.filterAll' },
      listeners: { click: () => this._setSkillFilter('all') }
    });

    const toolbar = createElement('div', { className: 'studio-skills-toolbar' }, [
      createElement('div', { className: 'studio-chip-group' }, [filterCurrentBtn, filterAllBtn])
    ]);

    const importNameInput = createElement('input', {
      type: 'text',
      className: 'studio-input',
      attrs: { 'data-i18n-placeholder': 'skills.importNamePlaceholder' }
    });
    const importContentInput = createElement('textarea', {
      className: 'studio-textarea',
      rows: 4,
      attrs: { 'data-i18n-placeholder': 'skills.importContentPlaceholder' }
    });
    const importSubmitBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-primary studio-btn-sm',
      attrs: { 'data-i18n': 'skills.importSubmit' },
      listeners: {
        click: () => {
          const name = importNameInput.value.trim();
          const markdownContent = importContentInput.value.trim();
          if (!name || !markdownContent) return;
          this.callbacks.onImportSkill?.({ name, markdownContent });
          importNameInput.value = '';
          importContentInput.value = '';
          this._state.skillImportOpen = false;
          importPanel.hidden = true;
        }
      }
    });

    const importPanel = createElement('div', { className: 'studio-skills-import', hidden: true }, [
      importNameInput,
      importContentInput,
      importSubmitBtn
    ]);

    const listScroll = createElement('div', { className: 'studio-tabpanel-scroll', attrs: { role: 'list' } });

    const previewName = createElement('strong', { className: 'studio-tabpanel-title' });
    const useSkillBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-primary studio-btn-sm',
      attrs: { 'data-i18n': 'skills.useInChat' },
      listeners: {
        click: () => {
          if (!this._state.selectedSkillName) return;
          this.callbacks.onUseSkill?.(this._state.selectedSkillName);
          this.insertAssistantPrompt(`/${this._state.selectedSkillName} `);
          this.setActiveTab('assistant');
        }
      }
    });
    const previewBody = createElement('pre', { className: 'studio-skill-preview-body' });
    const previewWrap = createElement('div', { className: 'studio-skill-preview', hidden: true }, [
      createElement('div', { className: 'studio-skill-preview-head' }, [previewName, useSkillBtn]),
      previewBody
    ]);

    this._els.skills = {
      filterCurrentBtn,
      filterAllBtn,
      importPanel,
      listScroll,
      previewWrap,
      previewName,
      previewBody
    };

    return this._buildTabPanelShell('skills', [header, toolbar, importPanel, listScroll, previewWrap]);
  }

  _buildCursorsPanel() {
    const toggleVisBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      listeners: {
        click: () => {
          this._state.cursorOverlayVisible = !this._state.cursorOverlayVisible;
          this._renderCursors();
          this.callbacks.onToggleCursorVisibility?.(this._state.cursorOverlayVisible);
        }
      }
    });

    const header = createElement('div', { className: 'studio-tabpanel-header' }, [
      createElement('div', { className: 'studio-tabpanel-title-wrap' }, [
        createElement('div', { className: 'studio-tabpanel-title', attrs: { 'data-i18n': 'cursors.title' } }),
        createElement('div', { className: 'studio-tabpanel-sub', attrs: { 'data-i18n': 'cursors.sub' } })
      ]),
      createElement('div', { className: 'studio-tabpanel-actions' }, [toggleVisBtn])
    ]);

    const demoBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'cursors.demo' },
      listeners: { click: () => this.callbacks.onCursorDemo?.() }
    });
    const clearBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft studio-btn-sm',
      attrs: { 'data-i18n': 'cursors.clear' },
      listeners: {
        click: () => {
          this._state.cursors = [];
          this._state.followingCursorId = '';
          this._renderCursors();
          this.callbacks.onClearCursors?.();
        }
      }
    });

    const toolbar = createElement('div', { className: 'studio-cursor-toolbar' }, [demoBtn, clearBtn]);
    const listScroll = createElement('div', { className: 'studio-tabpanel-scroll', attrs: { role: 'list' } });

    this._els.cursors = { toggleVisBtn, listScroll };

    return this._buildTabPanelShell('cursors', [header, toolbar, listScroll]);
  }

  _handleTablistKeydown(ev) {
    const currentIdx = TAB_IDS.indexOf(this.activeTab);
    let nextIdx = -1;
    if (ev.key === 'ArrowRight') {
      nextIdx = (currentIdx + 1) % TAB_IDS.length;
    } else if (ev.key === 'ArrowLeft') {
      nextIdx = (currentIdx - 1 + TAB_IDS.length) % TAB_IDS.length;
    } else if (ev.key === 'Home') {
      nextIdx = 0;
    } else if (ev.key === 'End') {
      nextIdx = TAB_IDS.length - 1;
    } else {
      return;
    }

    ev.preventDefault();
    const nextTabId = TAB_IDS[nextIdx];
    this.setActiveTab(nextTabId);
    this._els.tabs.get(nextTabId)?.button.focus();
  }

  _syncTabs() {
    for (const tabId of TAB_IDS) {
      const selected = tabId === this.activeTab;
      const tabEntry = this._els.tabs.get(tabId);
      const panelEl = this._els.panels.get(tabId);
      if (tabEntry) {
        tabEntry.button.setAttribute('aria-selected', String(selected));
        tabEntry.button.setAttribute('tabindex', selected ? '0' : '-1');
      }
      if (panelEl) {
        panelEl.hidden = !selected;
      }
    }
  }

  _submitChatInput() {
    const input = this._els.assistant.chatInput;
    const text = input.value.trim();
    if (!text) return;
    input.value = '';
    this.appendMessage({ role: 'user', content: text });
    this.callbacks.onSendMessage?.(text);
  }

  _setSkillFilter(filter) {
    this._state.skillFilter = filter === 'all' ? 'all' : 'current';
    this._els.skills.filterCurrentBtn.classList.toggle('is-active', this._state.skillFilter === 'current');
    this._els.skills.filterAllBtn.classList.toggle('is-active', this._state.skillFilter === 'all');
    this.callbacks.onFilterSkills?.(this._state.skillFilter);
    this._renderSkills();
  }

  _renderAssistant() {
    const { contextSub, modelPill } = this._els.assistant;
    contextSub.textContent = this._state.contextDoc
      ? t('assistant.focus', { doc: this._state.contextDoc })
      : t('assistant.ready');
    modelPill.textContent = this._state.modelName || t('assistant.configModel');
    modelPill.classList.toggle('is-ready', Boolean(this._state.modelReady));
    this._renderApprovals();
    this._renderAssistantMessages();
    this._renderQuickPrompts();
  }

  _renderApprovals() {
    const { approvalsBox } = this._els.assistant;
    clearElement(approvalsBox);
    if (this._state.approvals.length === 0) {
      approvalsBox.hidden = true;
      return;
    }
    approvalsBox.hidden = false;
    approvalsBox.appendChild(createElement('div', {
      className: 'studio-approvals-title',
      textContent: t('assistant.pendingTitle')
    }));
    for (const item of this._state.approvals) {
      approvalsBox.appendChild(createElement('div', { className: 'studio-approval-card' }, [
        createElement('div', { textContent: item.summary || item.toolName || '' }),
        createElement('div', { className: 'studio-approval-actions' }, [
          createElement('button', {
            type: 'button',
            className: 'studio-btn studio-btn-primary studio-btn-sm',
            textContent: t('assistant.allow'),
            listeners: { click: () => this.callbacks.onApproveAction?.(item) }
          }),
          createElement('button', {
            type: 'button',
            className: 'studio-btn studio-btn-soft studio-btn-sm',
            textContent: t('assistant.reject'),
            listeners: { click: () => this.callbacks.onRejectAction?.(item) }
          })
        ])
      ]));
    }
  }

  _renderAssistantMessages() {
    const { messagesScroll } = this._els.assistant;
    clearElement(messagesScroll);

    if (this._state.messages.length === 0) {
      messagesScroll.appendChild(createElement('div', { className: 'studio-chat-welcome' }, [
        createElement('div', { className: 'studio-chat-welcome-icon', textContent: '✦' }),
        createElement('div', {
          className: 'studio-chat-welcome-title',
          textContent: t('assistant.welcomeTitle', { product: this._getProductDisplayName() })
        }),
        createElement('div', {
          className: 'studio-chat-welcome-sub',
          textContent: t('assistant.welcomeSub')
        })
      ]));
      return;
    }

    for (const msg of this._state.messages) {
      const roleClass = msg.role === 'user' ? 'is-user' : 'is-assistant';
      messagesScroll.appendChild(createElement('div', { className: `studio-chat-msg ${roleClass}` }, [
        createElement('div', { className: 'studio-chat-bubble', textContent: msg.content || '' })
      ]));
    }
    messagesScroll.scrollTop = messagesScroll.scrollHeight;
  }

  _renderQuickPrompts() {
    const { quickPromptsEl } = this._els.assistant;
    clearElement(quickPromptsEl);
    if (this._state.quickPrompts.length === 0) {
      quickPromptsEl.hidden = true;
      return;
    }
    quickPromptsEl.hidden = false;
    for (const prompt of this._state.quickPrompts) {
      const label = typeof prompt === 'string' ? prompt : (prompt.labelKey ? t(prompt.labelKey) : prompt.label);
      quickPromptsEl.appendChild(createElement('button', {
        type: 'button',
        className: 'studio-quick-chip',
        textContent: label,
        listeners: {
          click: () => {
            this._els.assistant.chatInput.value = label;
            this._submitChatInput();
          }
        }
      }));
    }
  }

  _renderVersions() {
    const { branchSelect, diffBtn, diffBox } = this._els.versions;
    const branches = Array.isArray(this._state.graph?.branches) ? this._state.graph.branches : [];
    clearElement(branchSelect);
    if (branches.length === 0) {
      branchSelect.appendChild(createElement('option', { value: 'main', textContent: t('versions.mainBadge') }));
    } else {
      for (const br of branches) {
        const opt = createElement('option', {
          value: br.branchId,
          textContent: br.branchId === 'main' ? t('versions.mainBadge') : br.branchId
        });
        if (br.branchId === this._state.activeBranchId) opt.selected = true;
        branchSelect.appendChild(opt);
      }
      branchSelect.value = this._state.activeBranchId;
    }

    diffBtn.disabled = this._state.selectedDiffCommits.length !== 2;
    if (this._state.diffText) {
      diffBox.hidden = false;
      diffBox.textContent = this._state.diffText;
    } else {
      diffBox.hidden = true;
    }

    this._renderVersionGraphOnly();
  }

  _renderVersionGraphOnly() {
    renderLayerFsGraph({
      container: this._els.versions.graphHost,
      graph: this._state.graph,
      activeBranchId: this._state.activeBranchId,
      selectedDiffCommits: this._state.selectedDiffCommits,
      onSelectionChange: (count) => {
        this._els.versions.diffBtn.disabled = count !== 2;
      },
      onRestore: (commit, title, time) => this.callbacks.onRestore?.(commit, title, time),
      onForkFromCommit: (commit) => this.callbacks.onForkFromCommit?.(commit),
      onReplayCommit: (commit, title) => this.callbacks.onReplayCommit?.(commit, title)
    });
  }

  _renderSkills() {
    const { listScroll, previewWrap, previewName, previewBody } = this._els.skills;
    clearElement(listScroll);

    const visibleSkills = this._state.skills.filter((s) => {
      if (this._state.skillFilter === 'all' || !this.product.id) return true;
      const apps = Array.isArray(s.apps) ? s.apps : [];
      return apps.length === 0 || apps.includes('all') || apps.includes(this.product.id);
    });

    if (visibleSkills.length === 0) {
      listScroll.appendChild(createElement('div', {
        className: 'studio-empty-state',
        textContent: t('skills.empty')
      }));
    } else {
      for (const skill of visibleSkills) {
        const enabled = skill.enabled !== false;
        const selected = skill.name === this._state.selectedSkillName;
        const sourceKey = skill.source === 'workspace'
          ? 'skills.sourceWorkspace'
          : (skill.source === 'external' ? 'skills.sourceExternal' : 'skills.sourceBuiltin');

        const toggleCheckbox = createElement('input', {
          type: 'checkbox',
          checked: enabled,
          attrs: { 'aria-label': `${skill.name} ${enabled ? t('skills.enabled') : t('skills.disabled')}` },
          listeners: {
            change: () => {
              skill.enabled = toggleCheckbox.checked;
              this._renderSkills();
              this.callbacks.onToggleSkill?.(skill.name, skill.enabled);
            }
          }
        });

        const card = createElement('div', {
          className: `studio-skill-card${selected ? ' is-selected' : ''}${enabled ? '' : ' is-disabled'}`,
          dataset: { skillName: skill.name },
          attrs: { role: 'listitem' }
        }, [
          createElement('div', { className: 'studio-skill-top' }, [
            createElement('button', {
              type: 'button',
              className: 'studio-skill-name-btn',
              textContent: skill.name,
              listeners: {
                click: () => {
                  this._state.selectedSkillName = skill.name;
                  if (skill.content) {
                    this._state.skillPreview = { name: skill.name, content: skill.content };
                  }
                  this._renderSkills();
                  this.callbacks.onPreviewSkill?.(skill);
                }
              }
            }),
            toggleCheckbox
          ]),
          createElement('p', { className: 'studio-skill-desc', textContent: skill.description || '' }),
          createElement('div', { className: 'studio-skill-meta' }, [
            createElement('div', { className: 'studio-skill-badges' }, [
              createElement('span', { className: 'studio-badge is-accent', textContent: t(sourceKey) }),
              ...(Number.isFinite(skill.maxRounds)
                ? [createElement('span', { className: 'studio-badge', textContent: t('skills.rounds', { count: skill.maxRounds }) })]
                : [])
            ])
          ])
        ]);
        listScroll.appendChild(card);
      }
    }

    if (this._state.skillPreview) {
      previewWrap.hidden = false;
      previewName.textContent = this._state.skillPreview.name || t('skills.previewTitle');
      previewBody.textContent = this._state.skillPreview.content || t('skills.previewPlaceholder');
    } else {
      previewWrap.hidden = true;
    }
  }

  _renderCursors() {
    const { toggleVisBtn, listScroll } = this._els.cursors;
    toggleVisBtn.textContent = this._state.cursorOverlayVisible ? t('cursors.hide') : t('cursors.show');

    const cursorTab = this._els.tabs.get('cursors');
    if (cursorTab?.badge) {
      const count = this._state.cursors.length;
      cursorTab.badge.textContent = String(count);
      cursorTab.badge.hidden = count === 0;
    }

    clearElement(listScroll);
    if (this._state.cursors.length === 0) {
      listScroll.appendChild(createElement('div', {
        className: 'studio-empty-state',
        textContent: t('cursors.empty')
      }));
      return;
    }

    this._state.cursors.forEach((cursor, idx) => {
      const isFollowing = cursor.cursorId === this._state.followingCursorId;
      const phaseKey = `cursors.phase.${cursor.phase || 'reading'}`;
      const laneIndex = Number.isInteger(cursor.laneIndex) ? (cursor.laneIndex % 6) : (idx % 6);
      const detailParts = [cursor.anchor, cursor.statusLabel].filter(Boolean);

      const followBtn = createElement('button', {
        type: 'button',
        className: `studio-btn studio-btn-sm ${isFollowing ? 'studio-btn-primary' : 'studio-btn-soft'}`,
        textContent: isFollowing ? t('cursors.following') : t('cursors.follow'),
        listeners: {
          click: () => {
            this._state.followingCursorId = isFollowing ? '' : cursor.cursorId;
            this._renderCursors();
            this.callbacks.onFollowCursor?.(this._state.followingCursorId ? cursor : null);
          }
        }
      });

      listScroll.appendChild(createElement('div', {
        className: `studio-cursor-card${isFollowing ? ' is-following' : ''}`,
        dataset: { cursorId: cursor.cursorId },
        attrs: { role: 'listitem' }
      }, [
        createElement('div', { className: 'studio-cursor-info' }, [
          createElement('span', { className: `studio-cursor-swatch lane-${laneIndex}`, attrs: { 'aria-hidden': 'true' } }),
          createElement('div', { className: 'studio-cursor-meta' }, [
            createElement('div', { className: 'studio-cursor-name-row' }, [
              createElement('span', { className: 'studio-cursor-name', textContent: cursor.agentName || cursor.cursorId }),
              createElement('span', { className: 'studio-badge', textContent: t(phaseKey) })
            ]),
            createElement('div', { className: 'studio-cursor-detail', textContent: detailParts.join(' · ') })
          ])
        ]),
        followBtn
      ]));
    });
  }

  _refreshLocale() {
    applyI18nToDom(this.element);
    this._renderAssistant();
    this._renderVersions();
    this._renderSkills();
    this._renderCursors();
  }

  // Public API
  getActiveTab() {
    return this.activeTab;
  }

  setActiveTab(tabId) {
    if (!TAB_IDS.includes(tabId)) return this.activeTab;
    this.activeTab = tabId;
    this._syncTabs();
    this.callbacks.onTabChange?.(tabId);
    return this.activeTab;
  }

  getTabPanelElement(tabId) {
    return this._els.panels.get(tabId) || null;
  }

  open(tabId = null) {
    this.isOpen = true;
    if (tabId) this.setActiveTab(tabId);
    this.callbacks.onOpenChange?.(true);
  }

  close() {
    this.isOpen = false;
    this.callbacks.onOpenChange?.(false);
  }

  toggle() {
    if (this.isOpen) {
      this.close();
    } else {
      this.open();
    }
    return this.isOpen;
  }

  // Assistant setters
  setContextDoc(docTitle) {
    this._state.contextDoc = docTitle || '';
    this._renderAssistant();
  }

  setModelStatus({ model = '', ready = false } = {}) {
    this._state.modelName = model;
    this._state.modelReady = Boolean(ready);
    this._renderAssistant();
  }

  setMessages(messages = []) {
    this._state.messages = Array.isArray(messages) ? [...messages] : [];
    this._renderAssistantMessages();
  }

  appendMessage(message) {
    if (!message) return;
    this._state.messages.push(message);
    this._renderAssistantMessages();
  }

  setQuickPrompts(prompts = []) {
    this._state.quickPrompts = Array.isArray(prompts) ? [...prompts] : [];
    this._renderQuickPrompts();
  }

  setApprovals(approvals = []) {
    this._state.approvals = Array.isArray(approvals) ? [...approvals] : [];
    this._renderApprovals();
  }

  insertAssistantPrompt(text) {
    this._els.assistant.chatInput.value = `${text}${this._els.assistant.chatInput.value}`;
    this._els.assistant.chatInput.focus();
  }

  // Versions setters
  setVersionGraph(graph, activeBranchId = null) {
    this._state.graph = graph || { commits: [], branches: [] };
    if (activeBranchId) this._state.activeBranchId = activeBranchId;
    this._state.selectedDiffCommits = [];
    this._renderVersions();
  }

  setVersionDiff(diffText = '') {
    this._state.diffText = diffText || '';
    this._renderVersions();
  }

  // Skills setters
  setSkills(skills = []) {
    this._state.skills = Array.isArray(skills) ? skills.map((s) => ({ ...s })) : [];
    this._renderSkills();
  }

  setSkillPreview(preview) {
    this._state.skillPreview = preview ? { ...preview } : null;
    if (preview?.name) this._state.selectedSkillName = preview.name;
    this._renderSkills();
  }

  // Cursors setters
  setCursors(cursors = [], { overlayVisible = null, followingCursorId = null } = {}) {
    this._state.cursors = Array.isArray(cursors) ? cursors.map((c) => ({ ...c })) : [];
    if (overlayVisible !== null) this._state.cursorOverlayVisible = Boolean(overlayVisible);
    if (followingCursorId !== null) this._state.followingCursorId = followingCursorId;
    this._renderCursors();
  }

  dispose() {
    this._unsubLocale?.();
  }
}

export function createContextualPanel(options = {}) {
  return new ContextualPanelController(options);
}
