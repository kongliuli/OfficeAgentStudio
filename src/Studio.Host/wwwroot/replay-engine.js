// src/Studio.Host/wwwroot/replay-engine.js
// Agent Ghost Pointer 动画层 + 录制与可倍速重播引擎
import { t } from './i18n.js?v=0.9.0';

function parseA1ToGrid(anchor) {
  if (!anchor || typeof anchor !== 'string') return null;
  const m = /([A-Za-z]{1,3})([1-9][0-9]*)/.exec(anchor.trim());
  if (!m) return null;
  let col = 0;
  for (const ch of m[1].toUpperCase()) {
    col = col * 26 + (ch.charCodeAt(0) - 64);
  }
  return { row: parseInt(m[2], 10) - 1, col: col - 1 };
}

export class AgentMotionReplayEngine {
  constructor({ stageEl, pointerEl, rippleEl, replayBarEl, appKind }) {
    this.stageEl = stageEl;
    this.pointerEl = pointerEl;
    this.rippleEl = rippleEl;
    this.replayBarEl = replayBarEl;
    this.appKind = appKind;

    this.recordedFrames = [];
    this.isPlaying = false;
    this.isPaused = false;
    this.speed = 1.0;
    this._playToken = 0;
    this._hideTimer = null;

    this._bindReplayBarControls();
  }

  _bindReplayBarControls() {
    if (!this.replayBarEl) return;
    this.replayBarEl.addEventListener('click', (e) => {
      const btn = e.target.closest('[data-replay-action]');
      if (!btn) return;
      const action = btn.dataset.replayAction;
      if (action === 'toggle-pause') {
        this.isPaused = !this.isPaused;
        this._updateBarState();
      } else if (action === 'speed') {
        const speeds = [0.5, 1.0, 2.0];
        const nextIdx = (speeds.indexOf(this.speed) + 1) % speeds.length;
        this.speed = speeds[nextIdx];
        this._updateBarState();
      } else if (action === 'stop') {
        this.stop();
      }
    });
  }

  recordFrame(frame) {
    this.recordedFrames.push({
      label: frame.label || 'AI 正在处理',
      phase: frame.phase || 'executing',
      anchor: frame.anchor || '',
      row: frame.row,
      col: frame.col,
      commitId: frame.commitId || null,
      timestamp: Date.now()
    });
    if (this.recordedFrames.length > 60) {
      this.recordedFrames.shift();
    }
  }

  getLastSessionFrames(limit = 12) {
    return this.recordedFrames.slice(-limit);
  }

  resolveStagePoint(frame) {
    const rect = this.stageEl.getBoundingClientRect();
    const w = Math.max(320, rect.width);
    const h = Math.max(240, rect.height);

    // 1. Try Word block DOM match
    if (this.appKind === 'word' && frame.anchor) {
      const block = this.stageEl.querySelector(`[data-block-id="${CSS.escape(frame.anchor)}"]`);
      if (block) {
        const br = block.getBoundingClientRect();
        return { x: br.left - rect.left + Math.min(180, br.width * 0.4), y: br.top - rect.top + br.height * 0.5 };
      }
    }

    // 2. Try PPT shape DOM match
    if (this.appKind === 'ppt' && frame.anchor) {
      const shape = this.stageEl.querySelector(`[data-shape-id="${CSS.escape(frame.anchor)}"]`);
      if (shape) {
        const sr = shape.getBoundingClientRect();
        return { x: sr.left - rect.left + sr.width * 0.5, y: sr.top - rect.top + sr.height * 0.5 };
      }
    }

    // 3. Excel A1 coordinate projection inside Univer canvas
    if (this.appKind === 'excel') {
      const pos = (typeof frame.row === 'number' && typeof frame.col === 'number')
        ? { row: frame.row, col: frame.col }
        : parseA1ToGrid(frame.anchor);
      if (pos) {
        const x = Math.min(w - 110, 95 + pos.col * 98);
        const y = Math.min(h - 90, 148 + pos.row * 26);
        return { x, y };
      }
    }

    // 4. Fallback organic coordinates based on anchor hash or step
    const seed = String(frame.anchor || frame.label || '0').split('').reduce((acc, ch) => acc + ch.charCodeAt(0), 0);
    const x = Math.round(w * (0.24 + ((seed % 50) / 100)));
    const y = Math.round(h * (0.26 + (((seed * 7) % 44) / 100)));
    return { x, y };
  }

  animateLivePointer({ visible, phase = 'executing', label = '', anchor = '', row, col }) {
    if (!this.pointerEl) return;
    if (this._hideTimer) {
      clearTimeout(this._hideTimer);
      this._hideTimer = null;
    }

    if (!visible) {
      this._hideTimer = setTimeout(() => {
        if (!this.isPlaying) {
          this.pointerEl.classList.remove('visible');
        }
      }, 900);
      return;
    }

    this.recordFrame({ phase, label, anchor, row, col });
    const pt = this.resolveStagePoint({ anchor, label, row, col });
    this._movePointerTo(pt.x, pt.y, phase, label);
    this._triggerRipple(pt.x, pt.y, phase);
  }

  _movePointerTo(x, y, phase, label) {
    if (!this.pointerEl) return;
    this.pointerEl.dataset.phase = phase;
    this.pointerEl.style.transform = `translate3d(${Math.round(x)}px, ${Math.round(y)}px, 0)`;
    const labelEl = this.pointerEl.querySelector('.ghost-pointer-label');
    if (labelEl) labelEl.textContent = label || t('replay.pointerDefault');
    this.pointerEl.classList.add('visible');
  }

  _triggerRipple(x, y, phase) {
    if (!this.rippleEl) return;
    this.rippleEl.dataset.phase = phase;
    this.rippleEl.style.left = `${Math.round(x)}px`;
    this.rippleEl.style.top = `${Math.round(y)}px`;
    this.rippleEl.classList.remove('pop');
    // Force reflow to restart CSS keyframe animation
    void this.rippleEl.offsetWidth;
    this.rippleEl.classList.add('pop');
  }

  async play(frames, { title = t('replay.defaultTitle'), onStart = null, onStep = null, onEnd = null } = {}) {
    if (!Array.isArray(frames) || frames.length === 0) return;

    await this.stop();
    const token = ++this._playToken;
    this.isPlaying = true;
    this.isPaused = false;
    this._currentTitle = title;
    this._totalSteps = frames.length;
    this._currentStep = 0;
    this._activeOnEnd = onEnd;

    if (this.replayBarEl) {
      this.replayBarEl.classList.add('visible');
    }

    if (typeof onStart === 'function') {
      try { await onStart(); } catch { /* ignore */ }
    }

    for (let i = 0; i < frames.length; i++) {
      if (token !== this._playToken) return;

      while (this.isPaused && token === this._playToken) {
        await new Promise((r) => setTimeout(r, 120));
      }
      if (token !== this._playToken) return;

      const f = frames[i];
      this._currentStep = i + 1;
      this._currentLabel = f.friendlyLabel || f.label || t('replay.stepFallback');
      this._updateBarState();

      if (typeof onStep === 'function') {
        try { await onStep(f, i); } catch { /* ignore visual hook error */ }
      }

      const pt = this.resolveStagePoint({
        anchor: f.targetAnchor || f.anchor,
        label: this._currentLabel,
        row: f.row,
        col: f.col
      });

      this._movePointerTo(pt.x, pt.y, f.phase || 'executing', this._currentLabel);
      this._triggerRipple(pt.x, pt.y, f.phase || 'executing');

      const stepMs = Math.round(1150 / this.speed);
      await new Promise((r) => setTimeout(r, stepMs));
    }

    if (token !== this._playToken) return;
    this._currentLabel = t('replay.done');
    this._updateBarState();

    await new Promise((r) => setTimeout(r, 900));
    if (token === this._playToken) {
      await this.stop();
    }
  }

  async stop() {
    this._playToken++;
    this.isPlaying = false;
    this.isPaused = false;
    if (this.pointerEl) this.pointerEl.classList.remove('visible');
    if (this.replayBarEl) this.replayBarEl.classList.remove('visible');
    const endHook = this._activeOnEnd;
    this._activeOnEnd = null;
    if (typeof endHook === 'function') {
      try { await endHook(); } catch { /* ignore */ }
    }
  }

  _updateBarState() {
    if (!this.replayBarEl) return;
    const stepText = this.replayBarEl.querySelector('.replay-step-text');
    const fill = this.replayBarEl.querySelector('.replay-progress-fill');
    const pauseBtn = this.replayBarEl.querySelector('[data-replay-action="toggle-pause"]');
    const speedBtn = this.replayBarEl.querySelector('[data-replay-action="speed"]');

    if (stepText) {
      stepText.textContent = t('replay.stepLabel', {
        title: this._currentTitle,
        step: this._currentStep,
        total: this._totalSteps,
        label: this._currentLabel
      });
    }
    if (fill && this._totalSteps > 0) {
      fill.style.width = `${Math.round((this._currentStep / this._totalSteps) * 100)}%`;
    }
    if (pauseBtn) {
      pauseBtn.textContent = this.isPaused ? t('replay.resume') : t('replay.pause');
    }
    if (speedBtn) {
      speedBtn.textContent = `${this.speed}x`;
    }
  }

  buildDemoFrames() {
    if (this.appKind === 'word') {
      return [
        { friendlyLabel: t('replay.demo.word1'), phase: 'reading', targetAnchor: 'p_001' },
        { friendlyLabel: t('replay.demo.word2'), phase: 'reading', targetAnchor: 'p_002' },
        { friendlyLabel: t('replay.demo.word3'), phase: 'executing', targetAnchor: 'p_003' },
        { friendlyLabel: t('replay.demo.word4'), phase: 'executing', targetAnchor: 'p_002' }
      ];
    }
    if (this.appKind === 'pdf') {
      return [
        { friendlyLabel: t('replay.demo.pdf1'), phase: 'reading', targetAnchor: 'Page 1' },
        { friendlyLabel: t('replay.demo.pdf2'), phase: 'reading', targetAnchor: 'Page 2' },
        { friendlyLabel: t('replay.demo.pdf3'), phase: 'executing', targetAnchor: 'Page 1' }
      ];
    }
    if (this.appKind === 'ppt') {
      return [
        { friendlyLabel: t('replay.demo.ppt1'), phase: 'reading', targetAnchor: 's01_sh001' },
        { friendlyLabel: t('replay.demo.ppt2'), phase: 'executing', targetAnchor: 's01_sh002' },
        { friendlyLabel: t('replay.demo.ppt3'), phase: 'executing', targetAnchor: 's01_sh001' }
      ];
    }
    return [
      { friendlyLabel: t('replay.demo.excel1'), phase: 'reading', targetAnchor: 'A1' },
      { friendlyLabel: t('replay.demo.excel2'), phase: 'reading', targetAnchor: 'D2' },
      { friendlyLabel: t('replay.demo.excel3'), phase: 'staging', targetAnchor: 'A4' },
      { friendlyLabel: t('replay.demo.excel4'), phase: 'executing', targetAnchor: 'C4' }
    ];
  }
}
