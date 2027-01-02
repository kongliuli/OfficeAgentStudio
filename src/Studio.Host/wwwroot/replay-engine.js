// src/Studio.Host/wwwroot/replay-engine.js
// Unified Multi-Cursor Presence Engine + Agent Ghost Pointer + Step Replay Engine
import { t } from './i18n.js?v=2.1.1';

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

function parseA1Cell(a1) {
  if (!a1 || typeof a1 !== 'string') return null;
  const m = /^\$?([A-Za-z]{1,3})\$?([1-9][0-9]*)$/.exec(a1.trim());
  if (!m) return null;
  let col = 0;
  for (const ch of m[1].toUpperCase()) {
    col = col * 26 + (ch.charCodeAt(0) - 64);
  }
  return { row: parseInt(m[2], 10) - 1, col: col - 1 };
}

function parseA1Range(anchor) {
  if (!anchor || typeof anchor !== 'string') return null;
  // Strip optional sheet prefix like Sheet1!A1:D5
  const bangIdx = anchor.lastIndexOf('!');
  const raw = (bangIdx >= 0 ? anchor.slice(bangIdx + 1) : anchor).trim();
  const match = /([A-Za-z]{1,3}[1-9][0-9]*)(?:\s*:\s*([A-Za-z]{1,3}[1-9][0-9]*))?/.exec(raw);
  if (!match) return null;
  const start = parseA1Cell(match[1]);
  if (!start) return null;
  const end = match[2] ? parseA1Cell(match[2]) : start;
  if (!end) return null;
  return {
    startRow: Math.min(start.row, end.row),
    endRow: Math.max(start.row, end.row),
    startCol: Math.min(start.col, end.col),
    endCol: Math.max(start.col, end.col)
  };
}

function parseA1ToGrid(anchor) {
  const r = parseA1Range(anchor);
  if (!r) return null;
  return { row: r.startRow, col: r.startCol };
}

function hexToRgba(hex, alpha) {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex || '#4F46E5');
  if (!m) return `rgba(79, 70, 229, ${alpha})`;
  return `rgba(${parseInt(m[1], 16)}, ${parseInt(m[2], 16)}, ${parseInt(m[3], 16)}, ${alpha})`;
}

export class AgentMotionReplayEngine {
  constructor({
    stageEl,
    pointerEl,
    rippleEl,
    replayBarEl,
    cursorsLayerEl = null,
    getWorkbookSnapshot = null,
    getActiveSheetName = null,
    onCursorsUpdated = null,
    onVisualFrame = null,
    appKind
  }) {
    this.stageEl = stageEl;
    this.pointerEl = pointerEl;
    this.rippleEl = rippleEl;
    this.replayBarEl = replayBarEl;
    this.cursorsLayerEl = cursorsLayerEl;
    this.getWorkbookSnapshot = getWorkbookSnapshot;
    this.getActiveSheetName = getActiveSheetName;
    this.onCursorsUpdated = onCursorsUpdated;
    this.onVisualFrame = onVisualFrame;
    this.appKind = appKind;

    this.recordedFrames = [];
    this.isPlaying = false;
    this.isPaused = false;
    this.speed = 1.0;
    this._playToken = 0;
    this._hideTimer = null;

    this.overlayVisible = true;
    this.cursors = new Map();
    this._relatedBoxes = [];
    this._relatedTimer = null;
    this._demoToken = 0;
    this._pruneTimer = setInterval(() => this._pruneExpiredCursors(), 1000);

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
      label: frame.label || t('replay.pointerDefault'),
      phase: frame.phase || 'executing',
      anchor: frame.anchor || '',
      cursorId: frame.cursorId || 'agent:primary',
      agentName: frame.agentName || '',
      color: frame.color || '',
      sheetName: frame.sheetName || null,
      row: frame.row,
      col: frame.col,
      commitId: frame.commitId || null,
      highlights: Array.isArray(frame.highlights) ? frame.highlights : null,
      formulaTrace: frame.formulaTrace || null,
      traceStepIndex: typeof frame.traceStepIndex === 'number' ? frame.traceStepIndex : undefined,
      timestamp: Date.now()
    });
    if (this.recordedFrames.length > 80) {
      this.recordedFrames.shift();
    }
  }

  getLastSessionFrames(limit = 12) {
    return this.recordedFrames.slice(-limit);
  }

  _getExcelSheetGeometry(sheetName) {
    const snap = typeof this.getWorkbookSnapshot === 'function' ? this.getWorkbookSnapshot() : null;
    const sheets = Object.values(snap?.sheets ?? {});
    const target = sheetName
      ? sheets.find((s) => s.name === sheetName)
      : sheets.find((s) => s.name === (this.getActiveSheetName?.() ?? '')) ?? sheets[0];
    const colData = target?.columnData ?? {};
    const rowData = target?.rowData ?? {};
    const defaultColW = target?.defaultColumnWidth || 88;
    const defaultRowH = target?.defaultRowHeight || 24;
    return { colData, rowData, defaultColW, defaultRowH };
  }

  resolveStageRect(frame) {
    const rect = this.stageEl.getBoundingClientRect();
    const w = Math.max(320, rect.width);
    const h = Math.max(240, rect.height);

    // 1. Word block DOM match
    if (this.appKind === 'word' && frame.anchor) {
      const block = this.stageEl.querySelector(`[data-block-id="${CSS.escape(frame.anchor)}"]`);
      if (block) {
        const br = block.getBoundingClientRect();
        return {
          x: Math.max(8, br.left - rect.left),
          y: Math.max(8, br.top - rect.top),
          width: Math.max(60, br.width),
          height: Math.max(24, br.height),
          pointerX: br.left - rect.left + Math.min(180, br.width * 0.4),
          pointerY: br.top - rect.top + br.height * 0.5
        };
      }
    }

    // 2. PPT shape DOM match
    if (this.appKind === 'ppt' && frame.anchor) {
      const shape = this.stageEl.querySelector(`[data-shape-id="${CSS.escape(frame.anchor)}"]`);
      if (shape) {
        const sr = shape.getBoundingClientRect();
        return {
          x: Math.max(8, sr.left - rect.left),
          y: Math.max(8, sr.top - rect.top),
          width: Math.max(40, sr.width),
          height: Math.max(24, sr.height),
          pointerX: sr.left - rect.left + sr.width * 0.5,
          pointerY: sr.top - rect.top + sr.height * 0.5
        };
      }
      const stageSlide = this.stageEl.querySelector('.ppt-slide-stage');
      if (stageSlide) {
        const sr = stageSlide.getBoundingClientRect();
        const seed = String(frame.anchor || frame.label || '0').split('').reduce((acc, ch) => acc + ch.charCodeAt(0), 0);
        const rx = 0.14 + ((seed % 45) / 100);
        const ry = 0.18 + (((seed * 7) % 45) / 100);
        const x = Math.max(8, sr.left - rect.left + sr.width * rx);
        const y = Math.max(8, sr.top - rect.top + sr.height * ry);
        return {
          x,
          y,
          width: Math.min(220, Math.max(80, sr.width * 0.28)),
          height: Math.min(72, Math.max(32, sr.height * 0.14)),
          pointerX: x + 48,
          pointerY: y + 18
        };
      }
    }

    // 2.5. PDF page & optional normalized bbox match
    if (this.appKind === 'pdf') {
      const pageMatch = /(?:page|p\.?|第)\s*(\d+)/i.exec(String(frame.anchor || ''));
      const pageNum = pageMatch ? Number(pageMatch[1]) : (Number(frame.pageNumber) || 1);
      const pageFrame = this.stageEl.querySelector(`.pdf-page-frame[data-page="${pageNum}"]`)
        || this.stageEl.querySelector(`[data-page-number="${pageNum}"] .pdf-page-frame`)
        || this.stageEl.querySelector('.pdf-page-frame');
      if (pageFrame) {
        const pr = pageFrame.getBoundingClientRect();
        const b = frame.bBox || frame.bbox;
        if (b && Number.isFinite(b.x0) && Number.isFinite(b.y0) && Number.isFinite(b.x1) && Number.isFinite(b.y1)) {
          const x = Math.max(8, pr.left - rect.left + b.x0 * pr.width);
          const y = Math.max(8, pr.top - rect.top + b.y0 * pr.height);
          const bw = Math.max(36, (b.x1 - b.x0) * pr.width);
          const bh = Math.max(20, (b.y1 - b.y0) * pr.height);
          return { x, y, width: bw, height: bh, pointerX: x + bw * 0.5, pointerY: y + bh * 0.5 };
        }
        const seed = String(frame.anchor || frame.label || pageNum).split('').reduce((acc, ch) => acc + ch.charCodeAt(0), 0);
        const rx = 0.12 + ((seed % 38) / 100);
        const ry = 0.16 + (((seed * 11) % 44) / 100);
        const x = Math.max(8, pr.left - rect.left + pr.width * rx);
        const y = Math.max(8, pr.top - rect.top + pr.height * ry);
        return {
          x,
          y,
          width: Math.min(240, Math.max(96, pr.width * 0.36)),
          height: 32,
          pointerX: x + 64,
          pointerY: y + 16
        };
      }
    }

    // 3. Excel A1 / range projection inside Univer canvas using sheet columnData/rowData
    if (this.appKind === 'excel') {
      const parsedRange = parseA1Range(frame.anchor || frame.range_a1) ||
        ((typeof frame.row === 'number' && typeof frame.col === 'number')
          ? { startRow: frame.row, endRow: frame.row, startCol: frame.col, endCol: frame.col }
          : null);

      if (parsedRange) {
        const { colData, rowData, defaultColW, defaultRowH } = this._getExcelSheetGeometry(frame.sheetName);
        // Empirical Univer toolbar + formula bar + column/row header offsets
        const originX = 46;
        const originY = 126;

        let x = originX;
        for (let c = 0; c < parsedRange.startCol; c++) {
          x += Number(colData[String(c)]?.w) || defaultColW;
        }
        let width = 0;
        for (let c = parsedRange.startCol; c <= parsedRange.endCol; c++) {
          width += Number(colData[String(c)]?.w) || defaultColW;
        }

        let y = originY;
        for (let r = 0; r < parsedRange.startRow; r++) {
          y += Number(rowData[String(r)]?.h) || defaultRowH;
        }
        let height = 0;
        for (let r = parsedRange.startRow; r <= parsedRange.endRow; r++) {
          height += Number(rowData[String(r)]?.h) || defaultRowH;
        }

        const clampedX = Math.max(12, Math.min(w - 60, x));
        const clampedY = Math.max(48, Math.min(h - 56, y));
        const clampedW = Math.max(36, Math.min(w - clampedX - 12, width));
        const clampedH = Math.max(20, Math.min(h - clampedY - 24, height));

        return {
          x: clampedX,
          y: clampedY,
          width: clampedW,
          height: clampedH,
          pointerX: Math.min(w - 110, clampedX + Math.min(clampedW, 120) * 0.65),
          pointerY: Math.min(h - 70, clampedY + Math.min(clampedH, 48) * 0.65)
        };
      }
    }

    // 4. Fallback organic coordinates
    const seed = String(frame.anchor || frame.label || '0').split('').reduce((acc, ch) => acc + ch.charCodeAt(0), 0);
    const px = Math.round(w * (0.24 + ((seed % 50) / 100)));
    const py = Math.round(h * (0.26 + (((seed * 7) % 44) / 100)));
    return { x: px - 36, y: py - 12, width: 88, height: 26, pointerX: px, pointerY: py };
  }

  resolveStagePoint(frame) {
    const r = this.resolveStageRect(frame);
    return { x: r.pointerX, y: r.pointerY };
  }

  setOverlayVisible(visible) {
    this.overlayVisible = Boolean(visible);
    if (this.cursorsLayerEl) {
      this.cursorsLayerEl.classList.toggle('is-hidden', !this.overlayVisible);
    }
    this._notifyCursorsUpdated();
  }

  refreshCursorPositions() {
    const activeSheet = this.getActiveSheetName?.() ?? null;
    for (const entry of this.cursors.values()) {
      this._renderCursorEntry(entry, activeSheet, false);
    }
  }

  _notifyCursorsUpdated() {
    if (typeof this.onCursorsUpdated === 'function') {
      this.onCursorsUpdated(this.getActiveCursors(), this.overlayVisible);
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
    const agentName = evt.agentName || evt.agent_name || (cursorId === 'agent:primary' ? t('chat.title') : cursorId);
    const statusLabel = evt.statusLabel || evt.status_label || evt.label || agentName;
    const color = resolveCursorColor(cursorId, evt.color);
    const sheetName = evt.sheetName || evt.sheet_name || this.getActiveSheetName?.() || null;

    let entry = this.cursors.get(cursorId);
    const isNew = !entry;
    if (!entry) {
      entry = {
        cursorId,
        agentName,
        color,
        sheetName,
        anchor,
        phase,
        statusLabel,
        updatedAt: now,
        expiresAt: now + ttlMs,
        el: null,
        boxEl: null,
        rippleEl: null
      };
      this.cursors.set(cursorId, entry);
      if (this.cursorsLayerEl) {
        this._mountCursorDom(entry);
      }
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

    const activeSheet = this.getActiveSheetName?.() ?? null;
    this._renderCursorEntry(entry, activeSheet, true);

    if (Array.isArray(evt.related_anchors) && evt.related_anchors.length > 0) {
      this._renderRelatedAnchors(evt.related_anchors, sheetName, color);
    }

    if (isNew || true) {
      this._notifyCursorsUpdated();
    }
  }

  _mountCursorDom(entry) {
    const boxEl = document.createElement('div');
    boxEl.className = 'agent-selection-box';
    const badgeEl = document.createElement('span');
    badgeEl.className = 'agent-selection-badge';
    boxEl.appendChild(badgeEl);

    const rippleEl = document.createElement('div');
    rippleEl.className = 'agent-cursor-ripple';

    const el = document.createElement('div');
    el.className = 'agent-cursor-node';
    el.innerHTML = `
      <div class="agent-cursor-head">
        <svg viewBox="0 0 24 24" width="17" height="17" fill="currentColor">
          <path d="M5.5 3.2L19.5 11.4L12.6 13.4L9.7 20.1L5.5 3.2Z"></path>
        </svg>
      </div>
      <div class="agent-cursor-pill">
        <span class="agent-cursor-name"></span>
        <span class="agent-cursor-status"></span>
      </div>
    `;

    entry.boxEl = boxEl;
    entry.rippleEl = rippleEl;
    entry.el = el;

    this.cursorsLayerEl.appendChild(boxEl);
    this.cursorsLayerEl.appendChild(rippleEl);
    this.cursorsLayerEl.appendChild(el);
  }

  _renderCursorEntry(entry, activeSheet, triggerRipple) {
    if (!entry.el || !entry.boxEl) return;
    const otherSheet = Boolean(
      this.appKind === 'excel' &&
      entry.sheetName &&
      activeSheet &&
      entry.sheetName !== activeSheet
    );

    entry.el.style.setProperty('--cursor-color', entry.color);
    entry.boxEl.style.setProperty('--cursor-color', entry.color);
    entry.boxEl.style.setProperty('--cursor-bg', hexToRgba(entry.color, 0.11));
    entry.rippleEl.style.setProperty('--cursor-color', entry.color);

    entry.el.dataset.phase = entry.phase;
    entry.boxEl.dataset.phase = entry.phase;

    const nameEl = entry.el.querySelector('.agent-cursor-name');
    const statusEl = entry.el.querySelector('.agent-cursor-status');
    const badgeEl = entry.boxEl.querySelector('.agent-selection-badge');
    if (nameEl) nameEl.textContent = entry.agentName;
    if (statusEl) {
      statusEl.textContent = entry.statusLabel && entry.statusLabel !== entry.agentName
        ? entry.statusLabel
        : '';
      statusEl.style.display = statusEl.textContent ? 'inline' : 'none';
    }
    if (badgeEl) badgeEl.textContent = `${entry.agentName} · ${entry.anchor}`;

    if (otherSheet) {
      entry.el.classList.remove('visible');
      entry.boxEl.classList.remove('visible');
      return;
    }

    const r = this.resolveStageRect({ anchor: entry.anchor, sheetName: entry.sheetName, label: entry.statusLabel });
    entry.boxEl.style.transform = `translate3d(${Math.round(r.x)}px, ${Math.round(r.y)}px, 0)`;
    entry.boxEl.style.width = `${Math.round(r.width)}px`;
    entry.boxEl.style.height = `${Math.round(r.height)}px`;
    entry.boxEl.classList.add('visible');

    entry.el.style.transform = `translate3d(${Math.round(r.pointerX)}px, ${Math.round(r.pointerY)}px, 0)`;
    entry.el.classList.add('visible');

    if (triggerRipple && entry.rippleEl) {
      entry.rippleEl.style.left = `${Math.round(r.pointerX)}px`;
      entry.rippleEl.style.top = `${Math.round(r.pointerY)}px`;
      entry.rippleEl.classList.remove('pop');
      void entry.rippleEl.offsetWidth;
      entry.rippleEl.classList.add('pop');
    }
  }

  _renderRelatedAnchors(anchors, sheetName, color) {
    if (!this.cursorsLayerEl) return;
    this._clearRelatedAnchors();
    const activeSheet = this.getActiveSheetName?.() ?? null;
    for (const raw of anchors.slice(0, 16)) {
      const bangIdx = String(raw).indexOf('!');
      const refSheet = bangIdx >= 0 ? String(raw).slice(0, bangIdx) : sheetName;
      if (this.appKind === 'excel' && refSheet && activeSheet && refSheet !== activeSheet) continue;
      const r = this.resolveStageRect({ anchor: raw, sheetName: refSheet });
      const el = document.createElement('div');
      el.className = 'agent-related-box';
      el.style.setProperty('--cursor-color', color || '#0284C7');
      el.style.transform = `translate3d(${Math.round(r.x)}px, ${Math.round(r.y)}px, 0)`;
      el.style.width = `${Math.round(r.width)}px`;
      el.style.height = `${Math.round(r.height)}px`;
      this.cursorsLayerEl.appendChild(el);
      this._relatedBoxes.push(el);
    }
    this._relatedTimer = setTimeout(() => this._clearRelatedAnchors(), 8000);
  }

  _clearRelatedAnchors() {
    if (this._relatedTimer) {
      clearTimeout(this._relatedTimer);
      this._relatedTimer = null;
    }
    for (const el of this._relatedBoxes) {
      el.remove();
    }
    this._relatedBoxes = [];
  }

  removeCursor(cursorId) {
    const entry = this.cursors.get(cursorId);
    if (!entry) return;
    if (entry.el) entry.el.remove();
    if (entry.boxEl) entry.boxEl.remove();
    if (entry.rippleEl) entry.rippleEl.remove();
    this.cursors.delete(cursorId);
    this._notifyCursorsUpdated();
  }

  clearAllCursors() {
    this._demoToken++;
    for (const id of [...this.cursors.keys()]) {
      this.removeCursor(id);
    }
    this._clearRelatedAnchors();
    if (this.pointerEl) this.pointerEl.classList.remove('visible');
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
      const ttlMs = Math.max(1500, exp - now);
      this.upsertCursor({
        visible: true,
        cursorId: id,
        agentName: item.agentName || item.agent_name,
        color: item.color,
        sheetName: item.sheetName || item.sheet_name,
        anchor: item.anchor || 'A1',
        phase: item.phase || 'reading',
        statusLabel: item.statusLabel || item.status_label,
        ttlMs
      });
    }
    // Remove cursors that were cleared on server (keep local replay cursor if actively replaying)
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
        if (entry.el) entry.el.remove();
        if (entry.boxEl) entry.boxEl.remove();
        if (entry.rippleEl) entry.rippleEl.remove();
        this.cursors.delete(id);
        changed = true;
      }
    }
    if (changed) this._notifyCursorsUpdated();
  }

  animateLivePointer(evt) {
    const { visible, phase = 'executing', label = '', anchor = '', row, col, cursorId, agentName, color, sheetName, related_anchors, highlights = null, formulaTrace = null } = evt || {};
    if (!visible) {
      if (cursorId && this.cursorsLayerEl) {
        setTimeout(() => {
          if (!this.isPlaying) this.removeCursor(cursorId);
        }, 900);
      }
      if (this._hideTimer) clearTimeout(this._hideTimer);
      this._hideTimer = setTimeout(() => {
        if (!this.isPlaying && this.pointerEl) {
          this.pointerEl.classList.remove('visible');
        }
      }, 900);
      return;
    }

    this.recordFrame({ phase, label, anchor, row, col, cursorId, agentName, color, sheetName, highlights, formulaTrace });

    if (this.cursorsLayerEl) {
      this.upsertCursor({
        visible: true,
        cursorId: cursorId || 'agent:primary',
        agentName: agentName || undefined,
        color: color || undefined,
        sheetName: sheetName || undefined,
        phase,
        label,
        anchor: anchor || (typeof row === 'number' && typeof col === 'number' ? undefined : 'A1'),
        related_anchors
      });
      return;
    }

    // Legacy single-pointer fallback
    const pt = this.resolveStagePoint({ anchor, label, row, col, sheetName });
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

    if (this.replayBarEl) this.replayBarEl.classList.add('visible');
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
        try { await onStep(f, i); } catch { /* ignore */ }
      }

      if (typeof this.onVisualFrame === 'function') {
        try { this.onVisualFrame(f); } catch { /* ignore */ }
      }

      if (this.cursorsLayerEl) {
        this.upsertCursor({
          visible: true,
          cursorId: f.cursorId || 'replay:main',
          agentName: f.agentName || t('replay.pointerDefault'),
          color: f.color,
          sheetName: f.sheetName || undefined,
          phase: f.phase || 'executing',
          label: this._currentLabel,
          anchor: f.targetAnchor || f.anchor || 'A1',
          ttlMs: 8000
        });
      } else {
        const pt = this.resolveStagePoint({
          anchor: f.targetAnchor || f.anchor,
          label: this._currentLabel,
          row: f.row,
          col: f.col
        });
        this._movePointerTo(pt.x, pt.y, f.phase || 'executing', this._currentLabel);
        this._triggerRipple(pt.x, pt.y, f.phase || 'executing');
      }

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

  async playMultiCursorDemo(onSyncServer = null) {
    const token = ++this._demoToken;
    const sheet = this.getActiveSheetName?.() ?? (this.appKind === 'excel' ? t('excel.defaultSheetName') : null);
    const script = this.buildMultiCursorDemoFrames(sheet);

    for (const round of script) {
      if (token !== this._demoToken) return;
      if (typeof onSyncServer === 'function') {
        try { await onSyncServer(round); } catch { /* ignore fallback to local */ }
      }
      for (const item of round) {
        this.upsertCursor({ ...item, visible: true, ttlMs: 18000 });
      }
      await new Promise((r) => setTimeout(r, 1500));
    }
  }

  async stop() {
    this._playToken++;
    this.isPlaying = false;
    this.isPaused = false;
    if (this.pointerEl) this.pointerEl.classList.remove('visible');
    if (this.replayBarEl) this.replayBarEl.classList.remove('visible');
    for (const id of [...this.cursors.keys()]) {
      if (id.startsWith('replay:')) this.removeCursor(id);
    }
    if (typeof this.onVisualFrame === 'function') {
      try { this.onVisualFrame(null); } catch { /* ignore */ }
    }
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

  buildMultiCursorDemoFrames(sheetName = null) {
    if (this.appKind === 'word') {
      return [
        [
          { cursorId: 'agent:editor', agentName: t('word.cursorDemo.editor'), color: '#4F46E5', sheetName: null, anchor: 'p_001', phase: 'reading', statusLabel: t('word.cursorDemo.step1a') },
          { cursorId: 'agent:formatter', agentName: t('word.cursorDemo.formatter'), color: '#059669', sheetName: null, anchor: 'p_002', phase: 'staging', statusLabel: t('word.cursorDemo.step1b') },
          { cursorId: 'agent:reviewer', agentName: t('word.cursorDemo.reviewer'), color: '#D97706', sheetName: null, anchor: 'p_003', phase: 'reading', statusLabel: t('word.cursorDemo.step1c') }
        ],
        [
          { cursorId: 'agent:editor', agentName: t('word.cursorDemo.editor'), color: '#4F46E5', sheetName: null, anchor: 'p_002', phase: 'executing', statusLabel: t('word.cursorDemo.step2a') },
          { cursorId: 'agent:formatter', agentName: t('word.cursorDemo.formatter'), color: '#059669', sheetName: null, anchor: 'tbl_1_r1_c1', phase: 'executing', statusLabel: t('word.cursorDemo.step2b') },
          { cursorId: 'agent:reviewer', agentName: t('word.cursorDemo.reviewer'), color: '#D97706', sheetName: null, anchor: 'p_003', phase: 'executing', statusLabel: t('word.cursorDemo.step2c') }
        ]
      ];
    }
    if (this.appKind === 'pdf') {
      return [
        [
          { cursorId: 'agent:pdf-reader', agentName: t('cursors.demo.pdfReader'), color: '#4F46E5', anchor: 'Page 1', phase: 'reading', statusLabel: t('cursors.demo.pdfStep1a') },
          { cursorId: 'agent:pdf-extractor', agentName: t('cursors.demo.pdfExtractor'), color: '#059669', anchor: 'Page 1', phase: 'staging', statusLabel: t('cursors.demo.pdfStep1b') },
          { cursorId: 'agent:pdf-auditor', agentName: t('cursors.demo.pdfAuditor'), color: '#D97706', anchor: 'Page 1', phase: 'reading', statusLabel: t('cursors.demo.pdfStep1c') }
        ],
        [
          { cursorId: 'agent:pdf-reader', agentName: t('cursors.demo.pdfReader'), color: '#4F46E5', anchor: 'Page 2', phase: 'reading', statusLabel: t('cursors.demo.pdfStep2a') },
          { cursorId: 'agent:pdf-extractor', agentName: t('cursors.demo.pdfExtractor'), color: '#059669', anchor: 'Page 1', phase: 'executing', statusLabel: t('cursors.demo.pdfStep2b') },
          { cursorId: 'agent:pdf-auditor', agentName: t('cursors.demo.pdfAuditor'), color: '#D97706', anchor: 'Page 2', phase: 'executing', statusLabel: t('cursors.demo.pdfStep2c') }
        ]
      ];
    }
    if (this.appKind === 'ppt') {
      const shapeIds = [...this.stageEl.querySelectorAll('[data-shape-id]')].map((el) => el.getAttribute('data-shape-id')).filter(Boolean);
      const s1 = shapeIds[0] || 's01_sh001';
      const s2 = shapeIds[1] || shapeIds[0] || 's01_sh002';
      const s3 = shapeIds[2] || shapeIds[0] || 's01_sh003';
      return [
        [
          { cursorId: 'agent:ppt-designer', agentName: t('cursors.demo.pptDesigner'), color: '#4F46E5', anchor: s1, phase: 'reading', statusLabel: t('cursors.demo.pptStep1a') },
          { cursorId: 'agent:ppt-writer', agentName: t('cursors.demo.pptWriter'), color: '#059669', anchor: s2, phase: 'staging', statusLabel: t('cursors.demo.pptStep1b') },
          { cursorId: 'agent:ppt-auditor', agentName: t('cursors.demo.pptAuditor'), color: '#D97706', anchor: s3, phase: 'reading', statusLabel: t('cursors.demo.pptStep1c') }
        ],
        [
          { cursorId: 'agent:ppt-designer', agentName: t('cursors.demo.pptDesigner'), color: '#4F46E5', anchor: s2, phase: 'executing', statusLabel: t('cursors.demo.pptStep2a') },
          { cursorId: 'agent:ppt-writer', agentName: t('cursors.demo.pptWriter'), color: '#059669', anchor: s1, phase: 'executing', statusLabel: t('cursors.demo.pptStep2b') },
          { cursorId: 'agent:ppt-auditor', agentName: t('cursors.demo.pptAuditor'), color: '#D97706', anchor: s3, phase: 'reading', statusLabel: t('cursors.demo.pptStep2c') }
        ]
      ];
    }
    const targetSheet = sheetName || t('excel.defaultSheetName');
    return [
      [
        { cursorId: 'agent:analyst', agentName: t('cursors.demo.analyst'), color: '#4F46E5', sheetName: targetSheet, anchor: 'A1:D3', phase: 'reading', statusLabel: t('cursors.demo.step1a') },
        { cursorId: 'agent:modeler', agentName: t('cursors.demo.modeler'), color: '#059669', sheetName: targetSheet, anchor: 'A4:C4', phase: 'staging', statusLabel: t('cursors.demo.step1b') },
        { cursorId: 'agent:auditor', agentName: t('cursors.demo.auditor'), color: '#D97706', sheetName: targetSheet, anchor: 'D2:D3', phase: 'reading', statusLabel: t('cursors.demo.step1c') }
      ],
      [
        { cursorId: 'agent:analyst', agentName: t('cursors.demo.analyst'), color: '#4F46E5', sheetName: targetSheet, anchor: 'B2:C3', phase: 'reading', statusLabel: t('cursors.demo.step2a') },
        { cursorId: 'agent:modeler', agentName: t('cursors.demo.modeler'), color: '#059669', sheetName: targetSheet, anchor: 'B4:D4', phase: 'executing', statusLabel: t('cursors.demo.step2b') },
        { cursorId: 'agent:auditor', agentName: t('cursors.demo.auditor'), color: '#D97706', sheetName: targetSheet, anchor: 'D2:D4', phase: 'executing', statusLabel: t('cursors.demo.step2c') }
      ],
      [
        { cursorId: 'agent:analyst', agentName: t('cursors.demo.analyst'), color: '#4F46E5', sheetName: targetSheet, anchor: 'A1:D4', phase: 'reading', statusLabel: t('cursors.demo.step3a') },
        { cursorId: 'agent:modeler', agentName: t('cursors.demo.modeler'), color: '#059669', sheetName: targetSheet, anchor: 'D4', phase: 'executing', statusLabel: t('cursors.demo.step3b') },
        { cursorId: 'agent:auditor', agentName: t('cursors.demo.auditor'), color: '#D97706', sheetName: targetSheet, anchor: 'A4:D4', phase: 'reading', statusLabel: t('cursors.demo.step3c') }
      ]
    ];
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
    const defaultSheet = this.getActiveSheetName?.() || t('excel.defaultSheetName');
    return [
      {
        friendlyLabel: t('replay.demo.excel1'),
        phase: 'reading',
        sheetName: defaultSheet,
        targetAnchor: 'A1:D3',
        cursorId: 'replay:main',
        highlights: [
          { sheetName: defaultSheet, rangeA1: 'A1:D3', role: 'source', label: `${t('excel.highlight.source')} A1:D3` }
        ]
      },
      {
        friendlyLabel: t('excel.demo.traceLabel'),
        phase: 'reading',
        sheetName: defaultSheet,
        targetAnchor: 'D2',
        cursorId: 'replay:main',
        formulaTrace: {
          target_sheet: defaultSheet,
          target_a1: 'D2',
          steps: [
            { step_index: 1, sheet_name: defaultSheet, a1: 'B2', formula: '', role: 'precedent' },
            { step_index: 2, sheet_name: defaultSheet, a1: 'C2', formula: '', role: 'precedent' },
            { step_index: 3, sheet_name: defaultSheet, a1: 'D2', formula: '=(C2-B2)/B2', role: 'target' }
          ],
          edges: [
            { from_sheet: defaultSheet, from_a1: 'B2', to_sheet: defaultSheet, to_a1: 'D2', kind: 'precedent' },
            { from_sheet: defaultSheet, from_a1: 'C2', to_sheet: defaultSheet, to_a1: 'D2', kind: 'precedent' }
          ],
          cross_sheet_jumps: []
        },
        traceStepIndex: 2
      },
      {
        friendlyLabel: t('replay.demo.excel3'),
        phase: 'staging',
        sheetName: defaultSheet,
        targetAnchor: 'A4:D4',
        cursorId: 'replay:main',
        highlights: [
          { sheetName: defaultSheet, rangeA1: 'B2:C3', role: 'source', label: `${t('excel.highlight.source')} B2:C3` },
          { sheetName: defaultSheet, rangeA1: 'A4:D4', role: 'pivot', label: `${t('excel.highlight.target')} A4:D4` }
        ]
      },
      {
        friendlyLabel: t('replay.demo.excel4'),
        phase: 'executing',
        sheetName: defaultSheet,
        targetAnchor: 'C4',
        cursorId: 'replay:main',
        highlights: [
          { sheetName: defaultSheet, rangeA1: 'B4:C4', role: 'summary', label: `${t('excel.highlight.pivot')} B4:C4` }
        ]
      }
    ];
  }

  dispose() {
    if (this._pruneTimer) clearInterval(this._pruneTimer);
    this._clearRelatedAnchors();
  }
}
