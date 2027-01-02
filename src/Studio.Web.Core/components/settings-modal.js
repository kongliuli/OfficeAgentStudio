// src/Studio.Web.Core/components/settings-modal.js
// Shared AI Model Settings Modal with provider presets, localStorage persistence, and system trace viewer

import { el } from '../core/dom.js';
import { t, getLocale } from '../core/i18n.js';

const MODEL_CFG_KEY = 'oas.modelConfig.v1';

export const MODEL_PRESETS = {
  ollama: { baseUrl: 'http://localhost:11434/v1', apiKey: '', model: 'qwen2.5:14b' },
  deepseek: { baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat' },
  openai: { baseUrl: 'https://api.openai.com/v1', apiKey: '', model: 'gpt-4o-mini' },
  siliconflow: { baseUrl: 'https://api.siliconflow.cn/v1', apiKey: '', model: 'Qwen/Qwen2.5-72B-Instruct' }
};

export function loadModelConfig() {
  try {
    const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(MODEL_CFG_KEY) : null;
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
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(MODEL_CFG_KEY, JSON.stringify({
        baseUrl: String(cfg?.baseUrl ?? '').trim(),
        apiKey: String(cfg?.apiKey ?? '').trim(),
        model: String(cfg?.model ?? '').trim()
      }));
    }
  } catch { /* ignore */ }
}

export class SettingsModalController {
  /**
   * @param {object} [options]
   * @param {HTMLElement} [options.mountTarget]
   * @param {(cfg: { baseUrl: string, apiKey: string, model: string }) => void} [options.onSave]
   */
  constructor(options = {}) {
    this.mountTarget = options.mountTarget || document.body;
    this.apiClient = options.apiClient || null;
    this.onSave = options.onSave || (() => {});
    this.isOpen = false;
    this._lastDiagnostics = null;
    this._build();
  }

  _build() {
    this._baseUrlInput = el('input', {
      type: 'text',
      className: 'oas-input',
      'data-i18n-placeholder': 'settings.baseUrl.ph',
      placeholder: t('settings.baseUrl.ph')
    });
    this._apiKeyInput = el('input', {
      type: 'password',
      className: 'oas-input',
      placeholder: 'sk-...',
      autocomplete: 'off'
    });
    this._modelInput = el('input', {
      type: 'text',
      className: 'oas-input',
      'data-i18n-placeholder': 'settings.model.ph',
      placeholder: t('settings.model.ph')
    });
    this._statusMsg = el('span', {
      className: 'oas-cfg-status',
      'data-i18n': 'settings.localNote',
      text: t('settings.localNote')
    });
    this._traceList = el('div', { className: 'oas-trace-list' });

    this._diagChatBadge = el('span', { className: 'oas-llm-badge', text: `${t('settings.diagChatLabel')}: ${t('settings.diagUnconfigured')}` });
    this._diagVisionBadge = el('span', { className: 'oas-llm-badge', text: `${t('settings.diagVisionLabel')}: ${t('settings.diagUnconfigured')}` });
    this._diagDetail = el('div', { className: 'oas-llm-diag-detail', text: t('settings.diagLoading') });
    this._btnProbe = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft',
      'data-i18n': 'settings.probeBtn',
      text: t('settings.probeBtn'),
      on: { click: () => void this._handleProbe() }
    });
    this._diagBar = el('div', { className: 'oas-llm-diag-bar' },
      el('div', { className: 'oas-llm-diag-head' },
        el('span', { className: 'oas-llm-diag-title', 'data-i18n': 'settings.diagTitle', text: t('settings.diagTitle') }),
        this._btnProbe
      ),
      el('div', { className: 'oas-llm-diag-badges' }, this._diagChatBadge, this._diagVisionBadge),
      this._diagDetail
    );

    const presetRow = el('div', { className: 'oas-preset-row' },
      ...Object.keys(MODEL_PRESETS).map((key) => {
        const i18nKey = `settings.preset.${key}`;
        return el('button', {
          type: 'button',
          className: 'oas-preset-chip',
          dataset: { preset: key },
          'data-i18n': i18nKey,
          text: t(i18nKey),
          on: {
            click: () => {
              const preset = MODEL_PRESETS[key];
              this._baseUrlInput.value = preset.baseUrl;
              this._modelInput.value = preset.model;
              this._statusMsg.textContent = t('settings.presetFilled', { name: t(i18nKey) });
            }
          }
        });
      })
    );

    const card = el('div', { className: 'oas-modal-card' },
      el('div', { className: 'oas-modal-header' },
        el('div', null,
          el('h2', { id: 'oas-settings-title', className: 'oas-modal-title', 'data-i18n': 'settings.title', text: t('settings.title') }),
          el('p', { className: 'oas-modal-sub', 'data-i18n': 'settings.sub', text: t('settings.sub') })
        ),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-icon',
          'data-i18n-title': 'common.close',
          'data-i18n-aria': 'common.close',
          title: t('common.close'),
          'aria-label': t('common.close'),
          text: '✕',
          on: { click: () => this.close() }
        })
      ),
      this._diagBar,
      presetRow,
      el('div', { className: 'oas-form-stack' },
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'settings.baseUrl', text: t('settings.baseUrl') }),
          this._baseUrlInput
        ),
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'settings.apiKey', text: t('settings.apiKey') }),
          this._apiKeyInput
        ),
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'settings.model', text: t('settings.model') }),
          this._modelInput
        )
      ),
      el('div', { className: 'oas-modal-footer' },
        this._statusMsg,
        el('div', { className: 'oas-modal-footer-btns' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'common.cancel',
            text: t('common.cancel'),
            on: { click: () => this.close() }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-primary',
            'data-i18n': 'settings.save',
            text: t('settings.save'),
            on: { click: () => this._handleSave() }
          })
        )
      ),
      el('details', { className: 'oas-dev-details' },
        el('summary', { 'data-i18n': 'settings.devSummary', text: t('settings.devSummary') }),
        this._traceList
      )
    );

    this.root = el('div', {
      className: 'oas-modal-backdrop',
      role: 'dialog',
      'aria-modal': 'true',
      'aria-labelledby': 'oas-settings-title',
      hidden: true,
      on: {
        click: (ev) => {
          if (ev.target === this.root) this.close();
        }
      }
    }, card);

    this.mountTarget.appendChild(this.root);
  }

  _handleSave() {
    const cfg = {
      baseUrl: this._baseUrlInput.value.trim(),
      apiKey: this._apiKeyInput.value.trim(),
      model: this._modelInput.value.trim()
    };
    saveModelConfig(cfg);
    this.onSave(cfg);
    this.close();
  }

  open(customStatus = null) {
    const cfg = loadModelConfig();
    this._baseUrlInput.value = cfg.baseUrl;
    this._apiKeyInput.value = cfg.apiKey;
    this._modelInput.value = cfg.model;
    this._statusMsg.textContent = customStatus || t('settings.localNote');
    this.isOpen = true;
    this.root.hidden = false;
    this._baseUrlInput.focus();
    void this._refreshDiagnostics();
  }

  _collectFormConfig() {
    return {
      baseUrl: this._baseUrlInput.value.trim(),
      apiKey: this._apiKeyInput.value.trim(),
      model: this._modelInput.value.trim()
    };
  }

  async _refreshDiagnostics() {
    if (!this.apiClient || typeof this.apiClient.getLlmStatus !== 'function') {
      this._diagDetail.textContent = t('settings.diagOffline');
      return;
    }
    this._diagDetail.textContent = t('settings.diagLoading');
    try {
      const data = await this.apiClient.getLlmStatus();
      this._lastDiagnostics = data;
      this._renderDiagnostics(data);
    } catch (err) {
      this._diagChatBadge.className = 'oas-llm-badge is-err';
      this._diagChatBadge.textContent = `${t('settings.diagChatLabel')}: ${t('settings.diagDegraded')}`;
      this._diagVisionBadge.className = 'oas-llm-badge is-warn';
      this._diagVisionBadge.textContent = `${t('settings.diagVisionLabel')}: ${t('settings.diagUnconfigured')}`;
      this._diagDetail.textContent = err instanceof Error ? err.message : t('settings.diagOffline');
    }
  }

  async _handleProbe() {
    if (!this.apiClient || typeof this.apiClient.probeLlm !== 'function') {
      this._diagDetail.textContent = t('settings.diagOffline');
      return;
    }
    this._btnProbe.disabled = true;
    this._btnProbe.textContent = t('settings.probing');
    try {
      const cfg = this._collectFormConfig();
      const result = await this.apiClient.probeLlm({
        baseUrl: cfg.baseUrl || undefined,
        apiKey: cfg.apiKey || undefined,
        model: cfg.model || undefined,
        checkVision: true
      });
      this._lastDiagnostics = result;
      this._renderDiagnostics(result);
      const probe = result?.probe || result;
      this.appendTrace('llm.probe', {
        reachable: probe?.reachable,
        degraded: result?.degraded ?? probe?.degraded,
        statusCode: probe?.statusCode,
        latencyMs: probe?.latencyMs,
        errorCode: probe?.errorCode ?? null
      });
    } catch (err) {
      this._diagDetail.textContent = err instanceof Error ? err.message : t('settings.diagOffline');
    } finally {
      this._btnProbe.disabled = false;
      this._btnProbe.textContent = t('settings.probeBtn');
    }
  }

  _renderDiagnostics(data) {
    if (!data || typeof data !== 'object') return;
    const isZh = getLocale() === 'zh-CN';

    // Handle both LlmStatusResponse and LlmProbeResult shapes
    const chat = data.chat || null;
    const vision = data.vision || null;
    const probe = data.probe || (typeof data.reachable === 'boolean' ? data : null);

    if (chat) {
      const chatReady = Boolean(chat.configured);
      this._diagChatBadge.className = `oas-llm-badge ${chatReady ? 'is-ok' : 'is-warn'}`;
      this._diagChatBadge.textContent = `${t('settings.diagChatLabel')}: ${chatReady ? (chat.model || t('settings.diagReady')) : t('settings.diagUnconfigured')}`;
    }
    if (vision) {
      const visionReady = Boolean(vision.configured && vision.supportsVision);
      this._diagVisionBadge.className = `oas-llm-badge ${visionReady ? 'is-ok' : 'is-warn'}`;
      this._diagVisionBadge.textContent = `${t('settings.diagVisionLabel')}: ${visionReady ? (vision.model || t('settings.diagReady')) : t('settings.diagUnconfigured')}`;
    }

    if (probe) {
      const ok = Boolean(probe.reachable);
      if (!chat) {
        this._diagChatBadge.className = `oas-llm-badge ${ok ? 'is-ok' : 'is-err'}`;
        this._diagChatBadge.textContent = `${t('settings.diagChatLabel')}: ${ok ? t('settings.diagReachable') : t('settings.diagDegraded')}`;
      }
      const msg = isZh ? (probe.messageZh || probe.messageEn) : (probe.messageEn || probe.messageZh);
      const latency = typeof probe.latencyMs === 'number' ? ` (${probe.latencyMs}ms)` : '';
      this._diagDetail.textContent = `${msg || ''}${latency}`.trim() || t('settings.diagReady');
      return;
    }

    const msg = isZh
      ? (chat?.degradedReasonZh || vision?.degradedReasonZh || t('settings.diagReady'))
      : (chat?.degradedReasonEn || vision?.degradedReasonEn || t('settings.diagReady'));
    const endpoint = chat?.baseUrlSummary ? ` · ${chat.baseUrlSummary}` : '';
    this._diagDetail.textContent = `${msg}${endpoint}`;
  }

  close() {
    this.isOpen = false;
    this.root.hidden = true;
  }

  appendTrace(tag, detail) {
    const time = new Date().toLocaleTimeString();
    const card = el('div', { className: 'oas-trace-card' },
      el('div', null, el('strong', { text: `${String(tag ?? '')} · ${time}` })),
      el('pre', {
        className: 'oas-trace-pre',
        text: typeof detail === 'string' ? detail : JSON.stringify(detail)
      })
    );
    this._traceList.prepend(card);
    while (this._traceList.children.length > 30) {
      this._traceList.lastElementChild.remove();
    }
  }

  refreshLocale() {
    if (this.isOpen) {
      this._statusMsg.textContent = t('settings.localNote');
    }
    if (this._lastDiagnostics) {
      this._renderDiagnostics(this._lastDiagnostics);
    }
  }

  dispose() {
    this.root.remove();
  }
}
