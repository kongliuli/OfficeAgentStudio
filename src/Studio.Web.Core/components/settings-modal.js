// src/Studio.Web.Core/components/settings-modal.js
// Accessible Settings Modal with live bilingual language switcher and AI model config.

import { createElement } from '../dom.js';
import { getLocale, setLocale, applyI18nToDom, onLocaleChange } from '../i18n.js';

const MODEL_PRESETS = {
  ollama: { baseUrl: 'http://localhost:11434/v1', apiKey: '', model: 'qwen2.5:14b' },
  deepseek: { baseUrl: 'https://api.deepseek.com/v1', apiKey: '', model: 'deepseek-chat' },
  openai: { baseUrl: 'https://api.openai.com/v1', apiKey: '', model: 'gpt-4o-mini' },
  siliconflow: { baseUrl: 'https://api.siliconflow.cn/v1', apiKey: '', model: 'Qwen/Qwen2.5-72B-Instruct' }
};

export class SettingsModalController {
  /**
   * @param {object} [options]
   * @param {{ baseUrl?: string, apiKey?: string, model?: string }} [options.modelConfig]
   * @param {(config: { baseUrl: string, apiKey: string, model: string }) => void} [options.onSaveModelConfig]
   * @param {(locale: string) => void} [options.onLocaleChange]
   */
  constructor(options = {}) {
    this.isOpen = false;
    this.modelConfig = {
      baseUrl: options.modelConfig?.baseUrl || '',
      apiKey: options.modelConfig?.apiKey || '',
      model: options.modelConfig?.model || ''
    };
    this.callbacks = {
      onSaveModelConfig: options.onSaveModelConfig || null,
      onLocaleChange: options.onLocaleChange || null
    };

    this._els = {};
    this._onKeyDown = (ev) => {
      if (ev.key === 'Escape' && this.isOpen) {
        this.close();
      }
    };

    this.element = this._buildDom();
    this._unsubLocale = onLocaleChange((locale) => {
      applyI18nToDom(this.element);
      this._syncLanguageButtons(locale);
    });

    if (typeof document !== 'undefined') {
      document.addEventListener('keydown', this._onKeyDown);
    }

    applyI18nToDom(this.element);
    this._syncLanguageButtons(getLocale());
    this._syncModelFields();
  }

  _buildDom() {
    const titleId = 'studio-settings-modal-title';
    const titleEl = createElement('h2', {
      id: titleId,
      className: 'studio-modal-title',
      attrs: { 'data-i18n': 'settings.title' }
    });
    const subEl = createElement('p', {
      className: 'studio-modal-sub',
      attrs: { 'data-i18n': 'settings.sub' }
    });
    const closeBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-icon',
      attrs: { 'data-i18n-title': 'common.close', 'data-i18n-aria': 'common.close' },
      textContent: '✕',
      listeners: { click: () => this.close() }
    });

    const header = createElement('div', { className: 'studio-modal-header' }, [
      createElement('div', {}, [titleEl, subEl]),
      closeBtn
    ]);

    // Language Section
    const btnZh = createElement('button', {
      type: 'button',
      className: 'studio-lang-opt',
      dataset: { locale: 'zh-CN' },
      attrs: { 'data-i18n': 'lang.zhCN', 'aria-pressed': 'true' },
      listeners: {
        click: () => {
          const next = setLocale('zh-CN');
          this.callbacks.onLocaleChange?.(next);
        }
      }
    });
    const btnEn = createElement('button', {
      type: 'button',
      className: 'studio-lang-opt',
      dataset: { locale: 'en-US' },
      attrs: { 'data-i18n': 'lang.enUS', 'aria-pressed': 'false' },
      listeners: {
        click: () => {
          const next = setLocale('en-US');
          this.callbacks.onLocaleChange?.(next);
        }
      }
    });

    const langSection = createElement('section', { className: 'studio-settings-section' }, [
      createElement('div', { className: 'studio-section-label', attrs: { 'data-i18n': 'lang.label' } }),
      createElement('div', { className: 'studio-lang-segmented', attrs: { role: 'group' } }, [btnZh, btnEn])
    ]);

    // Model Config Section
    const presetRow = createElement(
      'div',
      { className: 'studio-preset-row' },
      Object.keys(MODEL_PRESETS).map((presetKey) => createElement('button', {
        type: 'button',
        className: 'studio-chip',
        dataset: { preset: presetKey },
        attrs: { 'data-i18n': `settings.preset.${presetKey}` },
        listeners: {
          click: () => {
            const preset = MODEL_PRESETS[presetKey];
            if (!preset) return;
            this._els.baseUrlInput.value = preset.baseUrl;
            this._els.modelInput.value = preset.model;
          }
        }
      }))
    );

    const baseUrlInput = createElement('input', {
      type: 'text',
      className: 'studio-input',
      attrs: { 'data-i18n-placeholder': 'settings.baseUrl.ph' }
    });
    const apiKeyInput = createElement('input', {
      type: 'password',
      className: 'studio-input',
      placeholder: 'sk-...',
      attrs: { autocomplete: 'off' }
    });
    const modelInput = createElement('input', {
      type: 'text',
      className: 'studio-input',
      attrs: { 'data-i18n-placeholder': 'settings.model.ph' }
    });

    const modelSection = createElement('section', { className: 'studio-settings-section' }, [
      createElement('div', { className: 'studio-section-label', attrs: { 'data-i18n': 'settings.modelSection' } }),
      presetRow,
      createElement('label', { className: 'studio-field' }, [
        createElement('span', { className: 'studio-field-label', attrs: { 'data-i18n': 'settings.baseUrl' } }),
        baseUrlInput
      ]),
      createElement('label', { className: 'studio-field' }, [
        createElement('span', { className: 'studio-field-label', attrs: { 'data-i18n': 'settings.apiKey' } }),
        apiKeyInput
      ]),
      createElement('label', { className: 'studio-field' }, [
        createElement('span', { className: 'studio-field-label', attrs: { 'data-i18n': 'settings.model' } }),
        modelInput
      ])
    ]);

    const cancelBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-soft',
      attrs: { 'data-i18n': 'common.cancel' },
      listeners: { click: () => this.close() }
    });
    const saveBtn = createElement('button', {
      type: 'button',
      className: 'studio-btn studio-btn-primary',
      attrs: { 'data-i18n': 'settings.save' },
      listeners: {
        click: () => {
          this.modelConfig = {
            baseUrl: baseUrlInput.value.trim(),
            apiKey: apiKeyInput.value.trim(),
            model: modelInput.value.trim()
          };
          this.callbacks.onSaveModelConfig?.({ ...this.modelConfig });
          this.close();
        }
      }
    });

    const footer = createElement('div', { className: 'studio-modal-footer' }, [
      createElement('span', { className: 'studio-modal-note', attrs: { 'data-i18n': 'settings.localNote' } }),
      createElement('div', { className: 'studio-modal-footer-btns' }, [cancelBtn, saveBtn])
    ]);

    const card = createElement('div', { className: 'studio-modal-card' }, [
      header,
      langSection,
      modelSection,
      footer
    ]);

    const backdrop = createElement('div', {
      className: 'studio-modal-backdrop',
      hidden: true,
      attrs: {
        role: 'dialog',
        'aria-modal': 'true',
        'aria-labelledby': titleId
      },
      listeners: {
        click: (ev) => {
          if (ev.target === backdrop) this.close();
        }
      }
    }, [card]);

    this._els = {
      backdrop,
      btnZh,
      btnEn,
      baseUrlInput,
      apiKeyInput,
      modelInput
    };

    return backdrop;
  }

  _syncLanguageButtons(locale) {
    this._els.btnZh.setAttribute('aria-pressed', String(locale === 'zh-CN'));
    this._els.btnEn.setAttribute('aria-pressed', String(locale === 'en-US'));
  }

  _syncModelFields() {
    this._els.baseUrlInput.value = this.modelConfig.baseUrl || '';
    this._els.apiKeyInput.value = this.modelConfig.apiKey || '';
    this._els.modelInput.value = this.modelConfig.model || '';
  }

  setModelConfig(config = {}) {
    this.modelConfig = {
      baseUrl: config.baseUrl || '',
      apiKey: config.apiKey || '',
      model: config.model || ''
    };
    this._syncModelFields();
  }

  open() {
    this.isOpen = true;
    this._syncLanguageButtons(getLocale());
    this._syncModelFields();
    this._els.backdrop.hidden = false;
  }

  close() {
    this.isOpen = false;
    this._els.backdrop.hidden = true;
  }

  dispose() {
    this._unsubLocale?.();
    if (typeof document !== 'undefined') {
      document.removeEventListener('keydown', this._onKeyDown);
    }
  }
}

export function createSettingsModal(options = {}) {
  return new SettingsModalController(options);
}
