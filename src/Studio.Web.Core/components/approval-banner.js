// src/Studio.Web.Core/components/approval-banner.js
// Shared Approval Banner, Toast Notification, Import Progress Overlay, and Drop Overlay

import { el, clear, formatFileSize } from '../core/dom.js';
import { t } from '../core/i18n.js';

export class StageOverlaysController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.stageEl
   * @param {object} options.adapter
   * @param {(approvalId: string, approve: boolean) => void} options.onDecideApproval
   */
  constructor(options) {
    this.stageEl = options.stageEl;
    this.adapter = options.adapter;
    this.onDecideApproval = options.onDecideApproval;
    this._tickets = [];
    this._toastTimer = null;

    this._build();
  }

  _build() {
    // 1. Approval Banner
    this.approvalBanner = el('div', {
      className: 'oas-approval-banner',
      role: 'alert',
      hidden: true
    });

    // 2. Drag-and-Drop Overlay
    this._dropSub = el('div', {
      className: 'oas-drop-sub',
      text: t('drop.sub', { accept: this.adapter.accept || '*' })
    });
    this.dropOverlay = el('div', { className: 'oas-drop-overlay', hidden: true },
      el('div', { className: 'oas-drop-card' },
        el('div', { className: 'oas-drop-icon', 'aria-hidden': 'true', text: this.adapter.icon }),
        el('div', { className: 'oas-drop-title', 'data-i18n': 'drop.title', text: t('drop.title') }),
        this._dropSub
      )
    );

    // 3. Import Progress Overlay (native <progress>, zero inline styles)
    this._importIcon = el('div', { className: 'oas-import-icon', 'aria-hidden': 'true', text: this.adapter.icon });
    this._importTitle = el('div', { className: 'oas-import-title', text: t('import.title') });
    this._importMeta = el('div', { className: 'oas-import-meta', text: t('import.stage.prepare') });
    this._importProgress = el('progress', { className: 'oas-progress', max: 100, value: 0 });
    this._importStage = el('span', { text: t('import.stage.upload') });
    this._importPercent = el('span', { className: 'oas-tabular-nums', text: '0%' });

    this.importOverlay = el('div', {
      className: 'oas-import-overlay',
      role: 'status',
      'aria-live': 'polite',
      hidden: true
    },
      el('div', { className: 'oas-import-card' },
        this._importIcon,
        this._importTitle,
        this._importMeta,
        this._importProgress,
        el('div', { className: 'oas-import-foot' }, this._importStage, this._importPercent)
      )
    );

    // 4. Toast Notification
    this.toastEl = el('div', {
      className: 'oas-toast',
      role: 'status',
      'aria-live': 'polite',
      hidden: true
    });

    this.stageEl.append(
      this.approvalBanner,
      this.dropOverlay,
      this.importOverlay,
      this.toastEl
    );
  }

  setApprovals(tickets) {
    this._tickets = Array.isArray(tickets) ? tickets : [];
    clear(this.approvalBanner);
    if (this._tickets.length === 0) {
      this.approvalBanner.hidden = true;
      return;
    }

    const top = this._tickets[0];
    const msgWrap = el('div', null,
      el('strong', { text: `${t('chat.needConfirmCount', { count: this._tickets.length })}：` }),
      document.createTextNode(String(top.summary || ''))
    );
    const btnAllow = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-sm oas-btn-accept',
      text: t('chat.allow'),
      on: { click: () => this.onDecideApproval?.(top.approvalId, true) }
    });
    const btnReject = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-sm oas-btn-reject',
      text: t('common.cancel'),
      on: { click: () => this.onDecideApproval?.(top.approvalId, false) }
    });

    this.approvalBanner.append(
      msgWrap,
      el('div', { className: 'oas-approval-banner-actions' }, btnAllow, btnReject)
    );
    this.approvalBanner.hidden = false;
  }

  setDropVisible(visible) {
    this.dropOverlay.hidden = !visible;
  }

  setImportLoading({ visible, fileName, fileSize, stage, percent = 0, done = false }) {
    if (!visible) {
      this.importOverlay.hidden = true;
      return;
    }
    this.importOverlay.hidden = false;
    this._importIcon.textContent = done ? '✓' : this.adapter.icon;
    this._importTitle.textContent = done ? t('import.done.title') : t('import.title');
    if (fileName) {
      const sizeStr = formatFileSize(fileSize);
      this._importMeta.textContent = sizeStr ? `${fileName} · ${sizeStr}` : fileName;
    }
    if (stage) this._importStage.textContent = stage;
    const pct = Math.max(0, Math.min(100, Math.round(percent)));
    this._importProgress.value = pct;
    this._importPercent.textContent = `${pct}%`;
  }

  showToast(message, tone = 'success', durationMs = 3200) {
    if (this._toastTimer) clearTimeout(this._toastTimer);
    this.toastEl.textContent = String(message || '');
    this.toastEl.className = `oas-toast tone-${tone}`;
    this.toastEl.hidden = false;
    this._toastTimer = setTimeout(() => {
      this.toastEl.hidden = true;
    }, durationMs);
  }

  refreshLocale() {
    this._dropSub.textContent = t('drop.sub', { accept: this.adapter.accept || '*' });
    if (this._tickets.length > 0) {
      this.setApprovals(this._tickets);
    }
  }

  dispose() {
    if (this._toastTimer) clearTimeout(this._toastTimer);
    this.approvalBanner.remove();
    this.dropOverlay.remove();
    this.importOverlay.remove();
    this.toastEl.remove();
  }
}
