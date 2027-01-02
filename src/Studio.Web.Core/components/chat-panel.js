// src/Studio.Web.Core/components/chat-panel.js
// Tab 1: AI Assistant Panel (Markdown chat, step chips, replay triggers, inline approvals, /skill slash autocomplete)

import { el, clear, renderSafeMarkdown } from '../core/dom.js';
import { t } from '../core/i18n.js';
import { loadModelConfig } from './settings-modal.js';

export class ChatPanelController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container
   * @param {object} options.adapter
   * @param {(text: string, activeSkill: string | null) => Promise<void>} options.onSend
   * @param {() => void} options.onOpenSettings
   * @param {(approvalId: string, approve: boolean, msg?: object) => Promise<void>} options.onDecideApproval
   * @param {(session: object) => void} options.onReplaySession
   * @param {() => void} options.onReplayDemo
   * @param {() => Array<object>} [options.getAvailableSkills]
   */
  constructor(options) {
    this.container = options.container;
    this.adapter = options.adapter;
    this.options = options;

    this.messages = [];
    this.pendingTickets = [];
    this.activeSkillName = null;
    this.isBusy = false;
    this._docLabel = '';

    this._slashMatches = [];
    this._slashIndex = 0;

    this._build();
  }

  _build() {
    this._contextPill = el('div', {
      className: 'oas-panel-sub',
      text: t('chat.ready')
    });

    this._btnModelBadge = el('button', {
      type: 'button',
      className: 'oas-model-pill',
      'data-i18n-title': 'chat.configModel.title',
      title: t('chat.configModel.title'),
      text: t('chat.configModel'),
      on: { click: () => this.options.onOpenSettings?.() }
    });

    this._btnClear = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-icon',
      'data-i18n-title': 'chat.clear.title',
      'data-i18n-aria': 'chat.clear.title',
      title: t('chat.clear.title'),
      'aria-label': t('chat.clear.title'),
      text: '↺',
      on: {
        click: () => {
          this.messages = [];
          this.renderMessages();
        }
      }
    });

    const header = el('div', { className: 'oas-panel-header' },
      el('div', { className: 'oas-panel-title-group' },
        el('div', { className: 'oas-panel-title', 'data-i18n': 'chat.title', text: t('chat.title') }),
        this._contextPill
      ),
      el('div', { className: 'oas-panel-actions' }, this._btnModelBadge, this._btnClear)
    );

    this._approvalList = el('div', { className: 'oas-approval-list' });
    this._approvalSection = el('div', { className: 'oas-approval-section', hidden: true },
      el('div', { className: 'oas-approval-section-title', 'data-i18n': 'chat.pendingTitle', text: t('chat.pendingTitle') }),
      this._approvalList
    );

    this._messagesEl = el('div', { className: 'oas-chat-messages' });
    this._quickPromptsEl = el('div', { className: 'oas-quick-prompts' });

    this._slashPopup = el('div', {
      className: 'oas-slash-popup',
      role: 'listbox',
      hidden: true
    });

    this._inputEl = el('textarea', {
      className: 'oas-chat-input',
      rows: 2,
      'data-i18n-placeholder': 'chat.inputPlaceholder',
      placeholder: t('chat.inputPlaceholder'),
      on: {
        input: () => this._refreshSlashPopup(),
        blur: () => setTimeout(() => this._hideSlashPopup(), 120),
        keydown: (ev) => this._handleInputKeyDown(ev)
      }
    });

    this._btnSend = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-primary oas-btn-icon',
      'data-i18n-title': 'chat.send.title',
      'data-i18n-aria': 'chat.send.title',
      title: t('chat.send.title'),
      'aria-label': t('chat.send.title'),
      text: '↑',
      on: { click: () => this._triggerSend() }
    });

    const composerWrap = el('div', { className: 'oas-chat-composer-wrap' },
      this._slashPopup,
      this._quickPromptsEl,
      el('div', { className: 'oas-chat-composer' }, this._inputEl, this._btnSend),
      el('div', { className: 'oas-composer-hint', 'data-i18n': 'chat.hint', text: t('chat.hint') })
    );

    clear(this.container);
    this.container.append(header, this._approvalSection, this._messagesEl, composerWrap);

    this.updateModelBadge();
    this.renderMessages();
  }

  _handleInputKeyDown(ev) {
    if (!this._slashPopup.hidden && this._slashMatches.length > 0) {
      if (ev.key === 'ArrowDown') {
        ev.preventDefault();
        this._slashIndex = (this._slashIndex + 1) % this._slashMatches.length;
        this._renderSlashPopup();
        return;
      }
      if (ev.key === 'ArrowUp') {
        ev.preventDefault();
        this._slashIndex = (this._slashIndex - 1 + this._slashMatches.length) % this._slashMatches.length;
        this._renderSlashPopup();
        return;
      }
      if (ev.key === 'Tab' || ev.key === 'Enter') {
        ev.preventDefault();
        const item = this._slashMatches[this._slashIndex];
        if (item) this.insertSkillCommand(item.name);
        return;
      }
      if (ev.key === 'Escape') {
        ev.preventDefault();
        this._hideSlashPopup();
        return;
      }
    }

    if (ev.key === 'Enter' && !ev.shiftKey) {
      ev.preventDefault();
      this._triggerSend();
    }
  }

  _refreshSlashPopup() {
    const raw = this._inputEl.value || '';
    if (!raw.startsWith('/') || /\s/.test(raw)) {
      this._hideSlashPopup();
      return;
    }
    const query = raw.slice(1).toLowerCase();
    const allSkills = this.options.getAvailableSkills?.() || [];
    this._slashMatches = allSkills
      .filter((s) => s.enabled !== false)
      .map((s) => ({
        name: s?.metadata?.name || s?.name || '',
        description: s?.metadata?.description || s?.description || ''
      }))
      .filter((s) => s.name && (!query || s.name.toLowerCase().includes(query) || s.description.toLowerCase().includes(query)))
      .slice(0, 8);
    this._slashIndex = 0;
    this._renderSlashPopup();
  }

  _renderSlashPopup() {
    clear(this._slashPopup);
    if (this._slashMatches.length === 0) {
      this._slashPopup.appendChild(el('div', { className: 'oas-empty-state', text: t('skills.slashEmpty') }));
    } else {
      this._slashMatches.forEach((item, idx) => {
        const btn = el('button', {
          type: 'button',
          className: `oas-slash-item${idx === this._slashIndex ? ' is-active' : ''}`,
          role: 'option',
          'aria-selected': idx === this._slashIndex ? 'true' : 'false',
          on: {
            mousedown: (ev) => {
              ev.preventDefault();
              this.insertSkillCommand(item.name);
            }
          }
        },
          el('span', { className: 'oas-slash-name', text: `/${item.name}` }),
          el('span', { className: 'oas-slash-desc', text: item.description })
        );
        this._slashPopup.appendChild(btn);
      });
    }
    this._slashPopup.hidden = false;
  }

  _hideSlashPopup() {
    this._slashPopup.hidden = true;
    this._slashMatches = [];
    this._slashIndex = 0;
  }

  insertSkillCommand(name) {
    if (!name) return;
    this.activeSkillName = name;
    const current = this._inputEl.value || '';
    const spaceIdx = current.search(/\s/);
    const tail = current.startsWith('/') && spaceIdx >= 0 ? current.slice(spaceIdx) : ` ${current.replace(/^\/\S*\s*/, '')}`;
    this._inputEl.value = `/${name}${tail.endsWith(' ') ? tail : `${tail} `}`.replace(/\s+$/, ' ');
    this._hideSlashPopup();
    this._inputEl.focus();
  }

  dispatchPrompt(promptText) {
    const text = String(promptText || '').trim();
    if (!text) return;
    this._inputEl.value = text;
    this._triggerSend();
  }

  _triggerSend() {
    if (this.isBusy) return;
    const text = this._inputEl.value.trim();
    if (!text) return;
    this._inputEl.value = '';
    const skill = this.activeSkillName;
    this.activeSkillName = null;
    this._hideSlashPopup();
    this.options.onSend?.(text, skill);
  }

  setBusy(busy) {
    this.isBusy = Boolean(busy);
    this._btnSend.disabled = this.isBusy;
  }

  setDocumentContext(docLabel) {
    this._docLabel = docLabel || '';
    this._contextPill.textContent = this._docLabel
      ? t('chat.focus', { doc: this._docLabel })
      : t('chat.ready');
    this._renderQuickPrompts();
  }

  updateModelBadge() {
    const cfg = loadModelConfig();
    if (cfg.baseUrl && cfg.model) {
      this._btnModelBadge.textContent = cfg.model;
      this._btnModelBadge.classList.add('is-ready');
    } else {
      this._btnModelBadge.textContent = t('chat.configModel');
      this._btnModelBadge.classList.remove('is-ready');
    }
  }

  setApprovals(tickets) {
    this.pendingTickets = Array.isArray(tickets) ? tickets : [];
    clear(this._approvalList);
    if (this.pendingTickets.length === 0) {
      this._approvalSection.hidden = true;
      return;
    }

    for (const ticket of this.pendingTickets) {
      const card = el('div', { className: 'oas-approval-card' },
        el('div', { text: ticket.summary || '' }),
        el('div', { className: 'oas-approval-actions' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-sm oas-btn-accept',
            text: t('chat.allow'),
            on: { click: () => this.options.onDecideApproval?.(ticket.approvalId, true) }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-sm oas-btn-reject',
            text: t('common.cancel'),
            on: { click: () => this.options.onDecideApproval?.(ticket.approvalId, false) }
          })
        )
      );
      this._approvalList.appendChild(card);
    }
    this._approvalSection.hidden = false;
  }

  _renderQuickPrompts() {
    clear(this._quickPromptsEl);
    if (this.messages.length > 0) return;
    const prompts = this.adapter.getQuickPrompts?.() || [];
    for (const promptText of prompts) {
      const btn = el('button', {
        type: 'button',
        className: 'oas-quick-chip',
        text: promptText,
        on: {
          click: () => {
            this._inputEl.value = promptText;
            this._triggerSend();
          }
        }
      });
      this._quickPromptsEl.appendChild(btn);
    }
  }

  renderMessages() {
    clear(this._messagesEl);
    if (this.messages.length === 0) {
      const welcome = el('div', { className: 'oas-chat-welcome' },
        el('div', { className: 'oas-chat-welcome-icon', 'aria-hidden': 'true', text: this.adapter.icon }),
        el('div', { className: 'oas-chat-welcome-title', text: t('chat.welcomeTitle', { product: this.adapter.getProductName() }) }),
        el('div', { className: 'oas-chat-welcome-sub', text: t('chat.welcomeSub') }),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-chat-demo-btn',
          text: t('replay.demoBtn'),
          on: { click: () => this.options.onReplayDemo?.() }
        })
      );
      this._messagesEl.appendChild(welcome);
      this._renderQuickPrompts();
      return;
    }

    clear(this._quickPromptsEl);
    for (const msg of this.messages) {
      const row = el('div', { className: `oas-chat-msg ${msg.role === 'user' ? 'is-user' : 'is-assistant'}` });

      if (msg.role === 'assistant' && Array.isArray(msg.steps) && msg.steps.length > 0) {
        const stepsWrap = el('div', { className: 'oas-chat-steps' });
        for (const s of msg.steps) {
          const statusCls = s.status === 'error' ? 'is-error' : s.status === 'pending_approval' ? 'is-pending' : '';
          const glyph = s.status === 'error' ? '!' : s.status === 'pending_approval' ? '⏳' : '✓';
          stepsWrap.appendChild(el('span', {
            className: `oas-step-chip ${statusCls}`.trim(),
            text: `${glyph} ${s.friendlyLabel || t('chat.stepDone')}`
          }));
        }
        row.appendChild(stepsWrap);
      }

      const bubble = el('div', { className: `oas-chat-bubble${msg.isError ? ' is-error' : ''}` });
      if (msg.role === 'assistant' && !msg.isError) {
        bubble.innerHTML = renderSafeMarkdown(msg.content);
      } else {
        bubble.textContent = msg.content || '';
      }
      row.appendChild(bubble);

      if (msg.role === 'assistant' && Array.isArray(msg.steps) && msg.steps.length > 0) {
        row.appendChild(el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-btn-sm',
          text: t('replay.sessionBtn', { count: msg.steps.length }),
          on: {
            click: () => this.options.onReplaySession?.({
              title: msg.replayTitle || t('replay.sessionTitle'),
              beforeCommitId: msg.beforeCommitId || null,
              steps: msg.steps
            })
          }
        }));
      }

      if (msg.pendingApproval && !msg.approvalResolved) {
        const card = el('div', { className: 'oas-approval-card' },
          el('div', { className: 'oas-approval-section-title', text: t('chat.needConfirm') }),
          el('div', { text: msg.pendingApproval.summary || '' }),
          el('div', { className: 'oas-approval-actions' },
            el('button', {
              type: 'button',
              className: 'oas-btn oas-btn-sm oas-btn-accept',
              text: t('chat.allow'),
              on: { click: () => this.options.onDecideApproval?.(msg.pendingApproval.approvalId, true, msg) }
            }),
            el('button', {
              type: 'button',
              className: 'oas-btn oas-btn-sm oas-btn-reject',
              text: t('common.cancel'),
              on: { click: () => this.options.onDecideApproval?.(msg.pendingApproval.approvalId, false, msg) }
            })
          )
        );
        row.appendChild(card);
      }

      this._messagesEl.appendChild(row);
    }

    this._messagesEl.scrollTop = this._messagesEl.scrollHeight;
  }

  refreshLocale() {
    this.updateModelBadge();
    this.setDocumentContext(this._docLabel);
    this.setApprovals(this.pendingTickets);
    this.renderMessages();
  }
}
