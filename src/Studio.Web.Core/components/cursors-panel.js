// src/Studio.Web.Core/components/cursors-panel.js
// Tab 4: Live Multi-Cursors Presence Panel (concurrent agents, overlay toggle, demo, clear, jump & follow)

import { el, clear, setCssVar } from '../core/dom.js';
import { t } from '../core/i18n.js';

export class CursorsTabController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container
   * @param {object} options.adapter
   * @param {(cursor: object) => void} options.onJumpToCursor
   * @param {() => void} options.onToggleOverlay
   * @param {() => void} options.onRunDemo
   * @param {() => void} options.onClearAll
   */
  constructor(options) {
    this.container = options.container;
    this.adapter = options.adapter;
    this.options = options;

    this._cursors = [];
    this._overlayVisible = true;
    this.followingCursorId = null;

    this._build();
  }

  _build() {
    this._btnToggleOverlay = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      text: t('cursors.hide'),
      on: { click: () => this.options.onToggleOverlay?.() }
    });

    const header = el('div', { className: 'oas-panel-header' },
      el('div', { className: 'oas-panel-title-group' },
        el('div', { className: 'oas-panel-title', 'data-i18n': 'cursors.panelTitle', text: t('cursors.panelTitle') }),
        el('div', { className: 'oas-panel-sub', 'data-i18n': 'cursors.panelSub', text: t('cursors.panelSub') })
      ),
      el('div', { className: 'oas-panel-actions' }, this._btnToggleOverlay)
    );

    const toolbar = el('div', { className: 'oas-panel-toolbar' },
      el('div', { className: 'oas-panel-row' },
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-btn-sm oas-flex-1',
          'data-i18n': 'cursors.demo',
          text: t('cursors.demo'),
          on: { click: () => this.options.onRunDemo?.() }
        }),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft oas-btn-sm',
          'data-i18n': 'cursors.clear',
          text: t('cursors.clear'),
          on: {
            click: () => {
              this.followingCursorId = null;
              this.options.onClearAll?.();
            }
          }
        })
      )
    );

    this._listEl = el('div', { className: 'oas-cursors-list' });

    clear(this.container);
    this.container.append(header, toolbar, this._listEl);
    this.render([], true);
  }

  render(cursors, overlayVisible = true) {
    this._cursors = Array.isArray(cursors) ? cursors : [];
    this._overlayVisible = Boolean(overlayVisible);
    this._btnToggleOverlay.textContent = this._overlayVisible ? t('cursors.hide') : t('cursors.show');

    clear(this._listEl);
    if (this._cursors.length === 0) {
      this._listEl.appendChild(el('div', { className: 'oas-empty-state', text: t('cursors.empty') }));
      return;
    }

    const activeSheet = this.adapter?.getActiveSheetName?.() ?? null;
    for (const c of this._cursors) {
      const isFollowing = this.followingCursorId === c.cursorId;
      const isOtherSheet = Boolean(
        this.adapter?.kind === 'excel' && c.sheetName && activeSheet && c.sheetName !== activeSheet
      );

      const locText = c.sheetName ? `${c.sheetName}!${c.anchor}` : (c.anchor || 'A1');
      const phaseKey = `cursors.phase.${c.phase || 'reading'}`;

      const card = el('div', {
        className: `oas-cursor-card${isFollowing ? ' is-following' : ''}`,
        on: { click: () => this.options.onJumpToCursor?.(c) }
      },
        el('div', { className: 'oas-cursor-card-top' },
          el('div', { className: 'oas-cursor-card-name-wrap' },
            el('span', { className: 'oas-cursor-dot', 'aria-hidden': 'true' }),
            el('span', { className: 'oas-cursor-name', text: c.agentName || c.cursorId })
          ),
          el('span', {
            className: 'oas-cursor-phase',
            dataset: { phase: c.phase || 'reading' },
            text: t(phaseKey)
          })
        ),
        c.statusLabel ? el('div', { className: 'oas-cursor-status', text: c.statusLabel }) : null,
        el('div', { className: 'oas-cursor-card-foot' },
          el('span', {
            className: 'oas-cursor-anchor',
            text: isOtherSheet ? `${locText} · ${t('cursors.otherSheet')}` : locText
          }),
          el('button', {
            type: 'button',
            className: `oas-btn oas-btn-sm ${isFollowing ? 'oas-btn-primary' : 'oas-btn-soft'}`,
            text: isFollowing ? t('cursors.following') : t('cursors.follow'),
            on: {
              click: (e) => {
                e.stopPropagation();
                this.followingCursorId = isFollowing ? null : c.cursorId;
                if (this.followingCursorId) this.options.onJumpToCursor?.(c);
                this.render(this._cursors, this._overlayVisible);
              }
            }
          })
        )
      );

      setCssVar(card, '--cursor-color', c.color || '#4F46E5');
      this._listEl.appendChild(card);

      if (isFollowing) {
        this.options.onJumpToCursor?.(c);
      }
    }
  }

  refreshLocale() {
    this.render(this._cursors, this._overlayVisible);
  }
}
