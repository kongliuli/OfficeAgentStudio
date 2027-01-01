// src/Studio.Web.Core/components/replay-capsule.js
// Bottom Floating Replay Capsule + Multi-Cursor Canvas Presence Engine
// Strictly positioned at the bottom of canvas-stage to never occlude top viewer toolbars.

import { el, setCssVar } from '../core/dom.js';
import { t } from '../core/i18n.js';

const CURSOR_PALETTE = [
  '#4F46E5', '#059669', '#D97706', '#DC2626',
  '#0284C7', '#7C3AED', '#DB2777', '#0D9488'
];

function resolveCursorColor(cursorId, preferredColor) {
  if (typeof preferredColor === 'string' && /^#[0-9A-Fa-f]{6}$/.test(preferredColor.trim())) {
    return preferredColor.trim().toUpperCase();
  }
  const key = String(cursorId || 'agent:primary').toLowerCase();
  let hash = 2166136261 >>> 0;
  for (let i = 0; i < key.length; i++) {
    hash ^= key.charCodeAt(i);
    hash = Math.imul(hash, 16777619) >>> 0;
  }
  return CURSOR_PALETTE[hash % CURSOR_PALETTE.length];
}

function hexToRgba(hex, alpha) {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex || '#4F46E5');
  if (!m) return `rgba(79, 70, 229, ${alpha})`;
  return `rgba(${parseInt(m[1], 16)}, ${parseInt(m[2], 16)}, ${parseInt(m[3], 16)}, ${alpha})`;
}

export class ReplayCapsuleEngine {
  /**
   * @param {object} options
   * @param {HTMLElement} options.stageEl
   * @param {object} options.adapter
   * @param {(cursors: Array<object>, overlayVisible: boolean) => void} [options.onCursorsUpdated]
   */
  constructor(options) {
    this.stageEl = options.stageEl;
    this.adapter = options.adapter;
    this.onCursorsUpdated = options.onCursorsUpdated || (() => {});

    this.frames = [];
    this.currentIndex = 0;
    this.isPlaying = false;
    this.isPaused = false;
    this.speed = 1.0;
    this._title = '';
    this._playToken = 0;
    this._activeOnStep = null;
    this._activeOnEnd = null;

    this.overlayVisible = true;
    this.cursors = new Map();
    this._demoToken = 0;
    this._pruneTimer = setInterval(() => this._pruneExpiredCursors(), 1000);

    this._buildDom();
  }

  _buildDom() {
    // 1. Multi-Cursor Overlay Layer inside canvas-stage
    this.cursorsLayerEl = el('div', {
      className: 'oas-cursors-layer',
      'aria-hidden': 'true'
    });

    // 2. Bottom Floating Replay Capsule
    this._stepText = el('span', {
      className: 'oas-replay-step-text',
      text: t('replay.defaultTitle')
    });

    this._btnPrev = el('button', {
      type: 'button',
      className: 'oas-replay-ctl-btn',
      dataset: { replayAction: 'prev' },
      'aria-label': t('replay.prev'),
      title: t('replay.prev'),
      text: '⏮',
      on: { click: () => this.stepTo(this.currentIndex - 1) }
    });

    this._btnPause = el('button', {
      type: 'button',
      className: 'oas-replay-ctl-btn',
      dataset: { replayAction: 'toggle-pause' },
      text: `⏸ ${t('replay.pause')}`,
      on: { click: () => this.togglePause() }
    });

    this._btnNext = el('button', {
      type: 'button',
      className: 'oas-replay-ctl-btn',
      dataset: { replayAction: 'next' },
      'aria-label': t('replay.next'),
      title: t('replay.next'),
      text: '⏭',
      on: { click: () => this.stepTo(this.currentIndex + 1) }
    });

    this._btnSpeed = el('button', {
      type: 'button',
      className: 'oas-replay-ctl-btn',
      dataset: { replayAction: 'speed' },
      text: '1x',
      on: { click: () => this.cycleSpeed() }
    });

    this._btnStop = el('button', {
      type: 'button',
      className: 'oas-replay-ctl-btn',
      dataset: { replayAction: 'stop' },
      text: `✕ ${t('replay.stop')}`,
      on: { click: () => this.stop() }
    });

    this._scrubInput = el('input', {
      type: 'range',
      className: 'oas-replay-scrub',
      min: 0,
      max: 0,
      step: 1,
      value: 0,
      'aria-label': t('replay.scrubLabel'),
      on: {
        input: () => {
          const idx = Number(this._scrubInput.value);
          this.stepTo(idx);
        }
      }
    });

    this._counterEl = el('span', { className: 'oas-replay-counter', text: '0 / 0' });

    this.capsuleEl = el('div', {
      className: 'oas-replay-capsule',
      role: 'region',
      'aria-label': t('replay.ariaLabel'),
      hidden: true
    },
      el('div', { className: 'oas-replay-top' },
        el('div', { className: 'oas-replay-info' },
          el('span', { className: 'oas-replay-dot', 'aria-hidden': 'true' }),
          this._stepText
        ),
        el('div', { className: 'oas-replay-controls' },
          this._btnPrev,
          this._btnPause,
          this._btnNext,
          this._btnSpeed,
          this._btnStop
        )
      ),
      el('div', { className: 'oas-replay-scrub-row' },
        this._scrubInput,
        this._counterEl
      )
    );

    this.stageEl.append(this.cursorsLayerEl, this.capsuleEl);
  }

  resolveStageRect(frame) {
    const stageRect = this.stageEl.getBoundingClientRect();
    const w = Math.max(320, stageRect.width);
    const h = Math.max(240, stageRect.height);

    // Delegate to modality adapter first if available
    if (typeof this.adapter?.resolveAnchorRect === 'function') {
      const custom = this.adapter.resolveAnchorRect(frame, stageRect);
      if (custom && Number.isFinite(custom.x) && Number.isFinite(custom.y)) {
        return {
          x: custom.x,
          y: custom.y,
          width: custom.width ?? 120,
          height: custom.height ?? 32,
          pointerX: custom.pointerX ?? (custom.x + (custom.width ?? 120) * 0.5),
          pointerY: custom.pointerY ?? (custom.y + (custom.height ?? 32) * 0.5)
        };
      }
    }

    // Generic DOM anchor match (`[data-anchor-id]` or `[data-block-id]` or `[data-shape-id]`)
    const anchor = frame?.anchor || frame?.targetAnchor || '';
    if (anchor && typeof CSS !== 'undefined' && typeof CSS.escape === 'function') {
      const esc = CSS.escape(anchor);
      const target = this.stageEl.querySelector(`[data-anchor-id="${esc}"], [data-block-id="${esc}"], [data-shape-id="${esc}"]`);
      if (target) {
        const br = target.getBoundingClientRect();
        return {
          x: Math.max(8, br.left - stageRect.left),
          y: Math.max(8, br.top - stageRect.top),
          width: Math.max(48, br.width),
          height: Math.max(24, br.height),
          pointerX: br.left - stageRect.left + Math.min(180, br.width * 0.5),
          pointerY: br.top - stageRect.top + br.height * 0.5
        };
      }
    }

    // Fallback organic coordinates within safe canvas bounds
    const seed = String(anchor || frame?.label || '0')
      .split('')
      .reduce((acc, ch) => acc + ch.charCodeAt(0), 0);
    const px = Math.round(w * (0.22 + ((seed % 48) / 100)));
    const py = Math.round(h * (0.24 + (((seed * 7) % 42) / 100)));
    return { x: px - 48, y: py - 14, width: 120, height: 32, pointerX: px, pointerY: py };
  }

  // ── Multi-Cursor Presence ──

  setOverlayVisible(visible) {
    this.overlayVisible = Boolean(visible);
    this.cursorsLayerEl.classList.toggle('is-hidden', !this.overlayVisible);
    this._notifyCursorsUpdated();
  }

  refreshCursorPositions() {
    const activeSheet = this.adapter?.getActiveSheetName?.() ?? null;
    for (const entry of this.cursors.values()) {
      this._renderCursorEntry(entry, activeSheet);
    }
  }

  getActiveCursors() {
    const now = Date.now();
    return [...this.cursors.values()]
      .filter((c) => c.expiresAt > now)
      .sort((a, b) => b.updatedAt - a.updatedAt)
      .map((c) => ({
        cursorId: c.cursorId,
        agentName: c.agentName,
        color: c.color,
        sheetName: c.sheetName,
        anchor: c.anchor,
        phase: c.phase,
        statusLabel: c.statusLabel,
        updatedAt: c.updatedAt,
        expiresAt: c.expiresAt
      }));
  }

  upsertCursor(evt) {
    if (!evt) return;
    const cursorId = String(evt.cursorId || evt.cursor_id || 'agent:primary').trim();
    if (evt.visible === false) {
      this.removeCursor(cursorId);
      return;
    }

    const now = Date.now();
    const ttlMs = Math.max(1000, Math.min(120000, Number(evt.ttlMs ?? evt.ttl_ms ?? 25000)));
    const anchor = evt.anchor || evt.range_a1 || 'A1';
    const phase = evt.phase || 'reading';
    const agentName = evt.agentName || evt.agent_name || t('panel.tab.assistant');
    const statusLabel = evt.statusLabel || evt.status_label || evt.label || agentName;
    const color = resolveCursorColor(cursorId, evt.color);
    const sheetName = evt.sheetName || evt.sheet_name || this.adapter?.getActiveSheetName?.() || null;

    let entry = this.cursors.get(cursorId);
    if (!entry) {
      entry = {
        cursorId, agentName, color, sheetName, anchor, phase, statusLabel,
        updatedAt: now, expiresAt: now + ttlMs,
        boxEl: null, nodeEl: null, badgeEl: null, nameEl: null, statusEl: null
      };
      this.cursors.set(cursorId, entry);
      this._mountCursorDom(entry);
    } else {
      entry.agentName = agentName;
      entry.color = color;
      entry.sheetName = sheetName;
      entry.anchor = anchor;
      entry.phase = phase;
      entry.statusLabel = statusLabel;
      entry.updatedAt = now;
      entry.expiresAt = now + ttlMs;
    }

    this._renderCursorEntry(entry, this.adapter?.getActiveSheetName?.() ?? null);
    this._notifyCursorsUpdated();
  }

  _mountCursorDom(entry) {
    const badgeEl = el('span', { className: 'oas-selection-badge' });
    const boxEl = el('div', { className: 'oas-selection-box' }, badgeEl);

    const svgNS = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(svgNS, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('width', '16');
    svg.setAttribute('height', '16');
    svg.setAttribute('fill', 'currentColor');
    const path = document.createElementNS(svgNS, 'path');
    path.setAttribute('d', 'M5.5 3.2L19.5 11.4L12.6 13.4L9.7 20.1L5.5 3.2Z');
    svg.appendChild(path);

    const head = el('div', { className: 'oas-cursor-head' }, svg);
    const nameEl = el('span', { className: 'oas-cursor-pill-name' });
    const statusEl = el('span', { className: 'oas-cursor-pill-status' });
    const nodeEl = el('div', { className: 'oas-cursor-node' },
      head,
      el('div', { className: 'oas-cursor-pill' }, nameEl, statusEl)
    );

    entry.boxEl = boxEl;
    entry.badgeEl = badgeEl;
    entry.nodeEl = nodeEl;
    entry.nameEl = nameEl;
    entry.statusEl = statusEl;

    this.cursorsLayerEl.append(boxEl, nodeEl);
  }

  _renderCursorEntry(entry, activeSheet) {
    if (!entry.boxEl || !entry.nodeEl) return;
    const otherSheet = Boolean(
      this.adapter?.kind === 'excel' &&
      entry.sheetName &&
      activeSheet &&
      entry.sheetName !== activeSheet
    );

    setCssVar(entry.boxEl, '--cursor-color', entry.color);
    setCssVar(entry.boxEl, '--cursor-bg', hexToRgba(entry.color, 0.12));
    setCssVar(entry.nodeEl, '--cursor-color', entry.color);

    entry.nameEl.textContent = entry.agentName;
    const showStatus = entry.statusLabel && entry.statusLabel !== entry.agentName;
    entry.statusEl.textContent = showStatus ? `· ${entry.statusLabel}` : '';
    entry.statusEl.hidden = !showStatus;
    entry.badgeEl.textContent = `${entry.agentName} · ${entry.anchor}`;

    if (otherSheet) {
      entry.boxEl.classList.remove('is-visible');
      entry.nodeEl.classList.remove('is-visible');
      return;
    }

    const r = this.resolveStageRect({ anchor: entry.anchor, sheetName: entry.sheetName, label: entry.statusLabel });
    setCssVar(entry.boxEl, '--cursor-x', `${Math.round(r.x)}px`);
    setCssVar(entry.boxEl, '--cursor-y', `${Math.round(r.y)}px`);
    setCssVar(entry.boxEl, '--cursor-w', `${Math.round(r.width)}px`);
    setCssVar(entry.boxEl, '--cursor-h', `${Math.round(r.height)}px`);
    entry.boxEl.classList.add('is-visible');

    setCssVar(entry.nodeEl, '--cursor-px', `${Math.round(r.pointerX)}px`);
    setCssVar(entry.nodeEl, '--cursor-py', `${Math.round(r.pointerY)}px`);
    entry.nodeEl.classList.add('is-visible');
  }

  removeCursor(cursorId) {
    const entry = this.cursors.get(cursorId);
    if (!entry) return;
    entry.boxEl?.remove();
    entry.nodeEl?.remove();
    this.cursors.delete(cursorId);
    this._notifyCursorsUpdated();
  }

  clearAllCursors() {
    this._demoToken++;
    for (const id of [...this.cursors.keys()]) {
      this.removeCursor(id);
    }
    this._notifyCursorsUpdated();
  }

  syncCursors(cursorList) {
    const list = Array.isArray(cursorList) ? cursorList : [];
    const incomingIds = new Set();
    const now = Date.now();
    for (const item of list) {
      const id = String(item.cursorId || item.cursor_id || '').trim();
      if (!id) continue;
      incomingIds.add(id);
      const exp = item.expiresAtUtc ? Date.parse(item.expiresAtUtc) : (now + 25000);
      this.upsertCursor({
        visible: true,
        cursorId: id,
        agentName: item.agentName || item.agent_name,
        color: item.color,
        sheetName: item.sheetName || item.sheet_name,
        anchor: item.anchor || 'A1',
        phase: item.phase || 'reading',
        statusLabel: item.statusLabel || item.status_label,
        ttlMs: Math.max(1500, exp - now)
      });
    }
    for (const existingId of [...this.cursors.keys()]) {
      if (!incomingIds.has(existingId) && !existingId.startsWith('replay:')) {
        this.removeCursor(existingId);
      }
    }
    this._notifyCursorsUpdated();
  }

  _pruneExpiredCursors() {
    const now = Date.now();
    let changed = false;
    for (const [id, entry] of [...this.cursors.entries()]) {
      if (entry.expiresAt <= now) {
        entry.boxEl?.remove();
        entry.nodeEl?.remove();
        this.cursors.delete(id);
        changed = true;
      }
    }
    if (changed) this._notifyCursorsUpdated();
  }

  _notifyCursorsUpdated() {
    this.onCursorsUpdated(this.getActiveCursors(), this.overlayVisible);
  }

  // ── Bottom Replay Capsule Playback ──

  buildDemoFrames() {
    if (typeof this.adapter?.getDemoReplayFrames === 'function') {
      const custom = this.adapter.getDemoReplayFrames();
      if (Array.isArray(custom) && custom.length > 0) return custom;
    }
    return [
      { friendlyLabel: t('replay.demo.step1'), phase: 'reading', targetAnchor: 'sec-1' },
      { friendlyLabel: t('replay.demo.step2'), phase: 'staging', targetAnchor: 'sec-2' },
      { friendlyLabel: t('replay.demo.step3'), phase: 'executing', targetAnchor: 'sec-3' },
      { friendlyLabel: t('replay.demo.step4'), phase: 'executing', targetAnchor: 'sec-4' }
    ];
  }

  async play(frames, { title = t('replay.defaultTitle'), onStart = null, onStep = null, onEnd = null } = {}) {
    if (!Array.isArray(frames) || frames.length === 0) return;

    await this.stop();
    const token = ++this._playToken;
    this.frames = frames;
    this.currentIndex = 0;
    this._title = title;
    this.isPlaying = true;
    this.isPaused = false;
    this._activeOnStep = onStep;
    this._activeOnEnd = onEnd;

    this._scrubInput.min = 0;
    this._scrubInput.max = Math.max(0, frames.length - 1);
    this._scrubInput.value = 0;
    this.capsuleEl.hidden = false;
    this.capsuleEl.classList.remove('is-paused');

    if (typeof onStart === 'function') {
      try { await onStart(); } catch { /* ignore */ }
    }

    await this._runPlaybackLoop(token);
  }

  async _runPlaybackLoop(token) {
    while (this.currentIndex < this.frames.length) {
      if (token !== this._playToken) return;
      while (this.isPaused && token === this._playToken) {
        await new Promise((r) => setTimeout(r, 100));
      }
      if (token !== this._playToken) return;

      await this._applyFrame(this.currentIndex);
      const stepMs = Math.round(1150 / this.speed);
      await new Promise((r) => setTimeout(r, stepMs));
      if (token !== this._playToken) return;
      if (!this.isPaused) {
        this.currentIndex++;
      }
    }

    if (token !== this._playToken) return;
    this._stepText.textContent = t('replay.done');
    await new Promise((r) => setTimeout(r, 900));
    if (token === this._playToken) {
      await this.stop();
    }
  }

  async _applyFrame(index) {
    const clamped = Math.max(0, Math.min(this.frames.length - 1, index));
    this.currentIndex = clamped;
    const f = this.frames[clamped];
    const label = f.friendlyLabel || f.label || t('replay.stepFallback');

    this._scrubInput.value = String(clamped);
    this._counterEl.textContent = `${clamped + 1} / ${this.frames.length}`;
    this._stepText.textContent = t('replay.stepLabel', {
      title: this._title,
      step: clamped + 1,
      total: this.frames.length,
      label
    });
    this._updateControls();

    if (typeof this._activeOnStep === 'function') {
      try { await this._activeOnStep(f, clamped); } catch { /* ignore */ }
    }

    this.upsertCursor({
      visible: true,
      cursorId: f.cursorId || 'replay:main',
      agentName: f.agentName || t('replay.pointerDefault'),
      color: f.color,
      sheetName: f.sheetName || undefined,
      phase: f.phase || 'executing',
      label,
      anchor: f.targetAnchor || f.anchor || 'sec-1',
      ttlMs: 12000
    });
  }

  async stepTo(index) {
    if (!this.isPlaying || this.frames.length === 0) return;
    this.isPaused = true;
    this.capsuleEl.classList.add('is-paused');
    await this._applyFrame(index);
  }

  togglePause() {
    if (!this.isPlaying) return;
    this.isPaused = !this.isPaused;
    this.capsuleEl.classList.toggle('is-paused', this.isPaused);
    this._updateControls();
  }

  cycleSpeed() {
    const speeds = [0.5, 1.0, 2.0];
    const nextIdx = (speeds.indexOf(this.speed) + 1) % speeds.length;
    this.speed = speeds[nextIdx];
    this._updateControls();
  }

  _updateControls() {
    this._btnPause.textContent = this.isPaused ? `▶ ${t('replay.resume')}` : `⏸ ${t('replay.pause')}`;
    this._btnSpeed.textContent = `${this.speed}x`;
    this._btnStop.textContent = `✕ ${t('replay.stop')}`;
    this._btnPrev.title = t('replay.prev');
    this._btnNext.title = t('replay.next');
    this._btnPrev.setAttribute('aria-label', t('replay.prev'));
    this._btnNext.setAttribute('aria-label', t('replay.next'));
    this._scrubInput.setAttribute('aria-label', t('replay.scrubLabel'));
    this.capsuleEl.setAttribute('aria-label', t('replay.ariaLabel'));
  }

  async stop() {
    this._playToken++;
    this.isPlaying = false;
    this.isPaused = false;
    this.capsuleEl.hidden = true;
    this.capsuleEl.classList.remove('is-paused');
    for (const id of [...this.cursors.keys()]) {
      if (id.startsWith('replay:')) this.removeCursor(id);
    }
    const endHook = this._activeOnEnd;
    this._activeOnStep = null;
    this._activeOnEnd = null;
    if (typeof endHook === 'function') {
      try { await endHook(); } catch { /* ignore */ }
    }
  }

  async playMultiCursorDemo(onSyncServer = null) {
    const token = ++this._demoToken;
    const sheetName = this.adapter?.getActiveSheetName?.() ?? null;
    const rounds = [
      [
        { cursorId: 'agent:analyst', agentName: t('cursors.demo.analyst'), color: '#4F46E5', sheetName, anchor: 'sec-1', phase: 'reading', statusLabel: t('cursors.demo.step1a') },
        { cursorId: 'agent:modeler', agentName: t('cursors.demo.modeler'), color: '#059669', sheetName, anchor: 'sec-2', phase: 'staging', statusLabel: t('cursors.demo.step1b') },
        { cursorId: 'agent:auditor', agentName: t('cursors.demo.auditor'), color: '#D97706', sheetName, anchor: 'sec-3', phase: 'reading', statusLabel: t('cursors.demo.step1c') }
      ],
      [
        { cursorId: 'agent:analyst', agentName: t('cursors.demo.analyst'), color: '#4F46E5', sheetName, anchor: 'sec-2', phase: 'reading', statusLabel: t('cursors.demo.step2a') },
        { cursorId: 'agent:modeler', agentName: t('cursors.demo.modeler'), color: '#059669', sheetName, anchor: 'sec-3', phase: 'executing', statusLabel: t('cursors.demo.step2b') },
        { cursorId: 'agent:auditor', agentName: t('cursors.demo.auditor'), color: '#D97706', sheetName, anchor: 'sec-4', phase: 'reading', statusLabel: t('cursors.demo.step2c') }
      ]
    ];

    for (const round of rounds) {
      if (token !== this._demoToken) return;
      if (typeof onSyncServer === 'function') {
        try { await onSyncServer(round); } catch { /* ignore */ }
      }
      for (const item of round) {
        this.upsertCursor({ ...item, visible: true, ttlMs: 20000 });
      }
      await new Promise((r) => setTimeout(r, 1400));
    }
  }

  refreshLocale() {
    this._updateControls();
    if (this.isPlaying && this.frames[this.currentIndex]) {
      const f = this.frames[this.currentIndex];
      this._stepText.textContent = t('replay.stepLabel', {
        title: this._title,
        step: this.currentIndex + 1,
        total: this.frames.length,
        label: f.friendlyLabel || f.label || t('replay.stepFallback')
      });
    }
  }

  dispose() {
    if (this._pruneTimer) clearInterval(this._pruneTimer);
    this.clearAllCursors();
    this.cursorsLayerEl.remove();
    this.capsuleEl.remove();
  }
}
