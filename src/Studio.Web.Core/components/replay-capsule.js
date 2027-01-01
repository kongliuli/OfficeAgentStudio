// src/Studio.Web.Core/components/replay-capsule.js
// Compact Bottom Floating Replay Capsule (底部悬浮重播胶囊)
// Unobtrusive pill with play/pause, prev/next step, timeline scrubber, speed cycle, collapse, and dismiss.

import { createElement } from '../dom.js';
import { t, applyI18nToDom, onLocaleChange } from '../i18n.js';

const SPEEDS = [0.5, 1, 2];

export class ReplayCapsuleController {
  /**
   * @param {object} [options]
   * @param {Array<{ label?: string, anchor?: string, phase?: string }>} [options.frames]
   * @param {string} [options.title]
   * @param {boolean} [options.visible]
   * @param {boolean} [options.collapsed]
   * @param {number} [options.stepIntervalMs]
   * @param {(state: object) => void} [options.onPlay]
   * @param {(state: object) => void} [options.onPause]
   * @param {(index: number, frame: object | null) => void} [options.onStepChange]
   * @param {(speed: number) => void} [options.onSpeedChange]
   * @param {(collapsed: boolean) => void} [options.onCollapseChange]
   * @param {() => void} [options.onDismiss]
   */
  constructor(options = {}) {
    this.frames = Array.isArray(options.frames) ? [...options.frames] : [];
    this.title = options.title || '';
    this.currentIndex = 0;
    this.isPlaying = false;
    this.speed = SPEEDS.includes(options.speed) ? options.speed : 1;
    this.visible = Boolean(options.visible);
    this.collapsed = Boolean(options.collapsed);
    this.stepIntervalMs = Math.max(150, Number(options.stepIntervalMs) || 1100);

    this.callbacks = {
      onPlay: options.onPlay || null,
      onPause: options.onPause || null,
      onStepChange: options.onStepChange || null,
      onSpeedChange: options.onSpeedChange || null,
      onCollapseChange: options.onCollapseChange || null,
      onDismiss: options.onDismiss || null
    };

    this._timer = null;
    this._els = {};
    this.element = this._buildDom();
    this._unsubLocale = onLocaleChange(() => this._refreshLocale());
    this._syncUi();
  }

  _buildDom() {
    const dot = createElement('span', { className: 'studio-replay-dot', attrs: { 'aria-hidden': 'true' } });

    const prevBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'prev' },
      attrs: { 'data-i18n-title': 'replay.prev', 'data-i18n-aria': 'replay.prev' },
      textContent: '⏮',
      listeners: { click: () => this.stepPrev() }
    });

    const playPauseBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'toggle-play' },
      listeners: { click: () => this.togglePlayPause() }
    });

    const nextBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'next' },
      attrs: { 'data-i18n-title': 'replay.next', 'data-i18n-aria': 'replay.next' },
      textContent: '⏭',
      listeners: { click: () => this.stepNext() }
    });

    const controls = createElement('div', { className: 'studio-replay-controls' }, [
      prevBtn,
      playPauseBtn,
      nextBtn
    ]);

    const scrubber = createElement('input', {
      type: 'range',
      className: 'studio-replay-scrubber',
      min: '0',
      max: '0',
      step: '1',
      value: '0',
      attrs: { 'data-i18n-aria': 'replay.scrubberLabel' },
      listeners: {
        input: () => {
          const nextIdx = Number.parseInt(scrubber.value, 10);
          if (Number.isFinite(nextIdx)) {
            this.goToStep(nextIdx);
          }
        }
      }
    });

    const counter = createElement('span', { className: 'studio-replay-counter' });
    const label = createElement('span', { className: 'studio-replay-label' });

    const timeline = createElement('div', { className: 'studio-replay-timeline' }, [
      scrubber,
      counter,
      label
    ]);

    const speedBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'speed' },
      attrs: { 'data-i18n-title': 'replay.speedTitle' },
      listeners: { click: () => this.cycleSpeed() }
    });

    const collapseBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'collapse' },
      listeners: { click: () => this.toggleCollapsed() }
    });

    const dismissBtn = createElement('button', {
      type: 'button',
      className: 'studio-replay-btn',
      dataset: { replayAction: 'dismiss' },
      attrs: { 'data-i18n-title': 'replay.dismiss', 'data-i18n-aria': 'replay.dismiss' },
      textContent: '✕',
      listeners: { click: () => this.dismiss() }
    });

    const capsule = createElement('div', {
      className: 'studio-replay-capsule',
      attrs: {
        role: 'region',
        'data-i18n-aria': 'replay.ariaLabel'
      }
    }, [
      dot,
      controls,
      timeline,
      speedBtn,
      collapseBtn,
      dismissBtn
    ]);

    const host = createElement('div', {
      className: 'studio-replay-capsule-host',
      hidden: !this.visible
    }, [capsule]);

    this._els = {
      host,
      capsule,
      prevBtn,
      playPauseBtn,
      nextBtn,
      timeline,
      scrubber,
      counter,
      label,
      speedBtn,
      collapseBtn,
      dismissBtn
    };

    applyI18nToDom(host);
    return host;
  }

  _clearTimer() {
    if (this._timer !== null) {
      clearTimeout(this._timer);
      this._timer = null;
    }
  }

  _scheduleNextTick() {
    this._clearTimer();
    if (!this.isPlaying || this.frames.length === 0) return;

    const delay = Math.max(120, Math.round(this.stepIntervalMs / this.speed));
    this._timer = setTimeout(() => {
      if (!this.isPlaying) return;
      if (this.currentIndex < this.frames.length - 1) {
        this.currentIndex += 1;
        this._syncUi();
        this.callbacks.onStepChange?.(this.currentIndex, this.frames[this.currentIndex] || null);
        this._scheduleNextTick();
      } else {
        this.pause();
      }
    }, delay);
  }

  _syncUi() {
    const {
      host,
      capsule,
      prevBtn,
      playPauseBtn,
      nextBtn,
      timeline,
      scrubber,
      counter,
      label,
      speedBtn,
      collapseBtn
    } = this._els;

    const total = this.frames.length;
    const hasFrames = total > 0;
    const clampedIdx = hasFrames ? Math.max(0, Math.min(total - 1, this.currentIndex)) : 0;
    this.currentIndex = clampedIdx;
    const frame = hasFrames ? this.frames[clampedIdx] : null;

    host.hidden = !this.visible;
    capsule.classList.toggle('is-collapsed', this.collapsed);
    capsule.classList.toggle('is-paused', !this.isPlaying);

    prevBtn.disabled = !hasFrames || clampedIdx <= 0;
    nextBtn.disabled = !hasFrames || clampedIdx >= total - 1;
    playPauseBtn.disabled = !hasFrames;
    playPauseBtn.textContent = this.isPlaying ? `⏸ ${t('replay.pause')}` : `▶ ${t('replay.play')}`;
    playPauseBtn.setAttribute('aria-label', this.isPlaying ? t('replay.pause') : t('replay.play'));

    scrubber.max = String(Math.max(0, total - 1));
    scrubber.value = String(clampedIdx);
    scrubber.disabled = !hasFrames;

    counter.textContent = hasFrames ? `${clampedIdx + 1}/${total}` : '0/0';
    label.textContent = hasFrames
      ? (frame?.label || frame?.friendlyLabel || this.title || t('replay.stepFallback'))
      : t('replay.empty');

    speedBtn.textContent = `${this.speed}x`;
    speedBtn.hidden = this.collapsed;
    timeline.hidden = this.collapsed;
    prevBtn.hidden = this.collapsed;
    nextBtn.hidden = this.collapsed;

    collapseBtn.textContent = this.collapsed ? '⤢' : '⤡';
    collapseBtn.title = this.collapsed ? t('replay.expand') : t('replay.collapse');
    collapseBtn.setAttribute('aria-label', collapseBtn.title);
    collapseBtn.setAttribute('aria-expanded', String(!this.collapsed));
  }

  _refreshLocale() {
    applyI18nToDom(this.element);
    this._syncUi();
  }

  getState() {
    return {
      visible: this.visible,
      collapsed: this.collapsed,
      isPlaying: this.isPlaying,
      currentIndex: this.currentIndex,
      total: this.frames.length,
      speed: this.speed,
      currentFrame: this.frames[this.currentIndex] || null
    };
  }

  loadFrames(frames = [], { title = '', autoPlay = false, show = true } = {}) {
    this.pause();
    this.frames = Array.isArray(frames) ? [...frames] : [];
    this.title = title || '';
    this.currentIndex = 0;
    if (show) this.visible = true;
    this._syncUi();
    if (this.frames.length > 0) {
      this.callbacks.onStepChange?.(0, this.frames[0]);
      if (autoPlay) this.play();
    }
  }

  show() {
    this.visible = true;
    this._syncUi();
  }

  hide() {
    this.pause();
    this.visible = false;
    this._syncUi();
  }

  dismiss() {
    this.hide();
    this.callbacks.onDismiss?.();
  }

  setCollapsed(collapsed) {
    this.collapsed = Boolean(collapsed);
    this._syncUi();
    this.callbacks.onCollapseChange?.(this.collapsed);
  }

  toggleCollapsed() {
    this.setCollapsed(!this.collapsed);
  }

  play() {
    if (this.frames.length === 0) return;
    if (this.currentIndex >= this.frames.length - 1) {
      this.currentIndex = 0;
      this.callbacks.onStepChange?.(0, this.frames[0]);
    }
    this.visible = true;
    this.isPlaying = true;
    this._syncUi();
    this.callbacks.onPlay?.(this.getState());
    this._scheduleNextTick();
  }

  pause() {
    const wasPlaying = this.isPlaying;
    this._clearTimer();
    this.isPlaying = false;
    this._syncUi();
    if (wasPlaying) {
      this.callbacks.onPause?.(this.getState());
    }
  }

  togglePlayPause() {
    if (this.isPlaying) {
      this.pause();
    } else {
      this.play();
    }
  }

  goToStep(index) {
    if (this.frames.length === 0) return;
    const clamped = Math.max(0, Math.min(this.frames.length - 1, Number(index) || 0));
    this.currentIndex = clamped;
    this._syncUi();
    this.callbacks.onStepChange?.(clamped, this.frames[clamped] || null);
    if (this.isPlaying) {
      this._scheduleNextTick();
    }
  }

  stepPrev() {
    this.goToStep(this.currentIndex - 1);
  }

  stepNext() {
    this.goToStep(this.currentIndex + 1);
  }

  cycleSpeed() {
    const nextIdx = (SPEEDS.indexOf(this.speed) + 1) % SPEEDS.length;
    this.speed = SPEEDS[nextIdx];
    this._syncUi();
    this.callbacks.onSpeedChange?.(this.speed);
    if (this.isPlaying) {
      this._scheduleNextTick();
    }
  }

  dispose() {
    this._clearTimer();
    this._unsubLocale?.();
  }
}

export function createReplayCapsule(options = {}) {
  return new ReplayCapsuleController(options);
}
