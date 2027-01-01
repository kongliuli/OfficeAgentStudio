// src/Studio.Web.Core/components/settings-modal.js
// Shared AI Model Settings Modal with provider presets, localStorage persistence, and system trace viewer

import { el } from '../core/dom.js';
import { t } from '../core/i18n.js';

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
    this.onSave = options.onSave || (() => {});
    this.isOpen = false;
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
  }

  dispose() {
    this.root.remove();
  }
}
