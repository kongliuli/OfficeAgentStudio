// src/Studio.Host/wwwroot/excel-visual-effects.js
// Zero-build ES Module: Multi-Region Selection Highlights + Animated Formula Lineage / Error Trace Overlay
// Strict CSP compliant: zero inline style attributes in HTML, zero inline scripts/event handlers.

import { t } from './web-core/index.js?v=2.1.1';

const SVG_NS = 'http://www.w3.org/2000/svg';

function createSvgEl(tag, attrs = {}) {
  const el = document.createElementNS(SVG_NS, tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v !== undefined && v !== null) el.setAttribute(k, String(v));
  }
  return el;
}

function normalizeRole(role) {
  const r = String(role || 'target').toLowerCase();
  const valid = new Set(['source', 'target', 'error', 'root_cause', 'propagated_error', 'precedent', 'dependent', 'pivot', 'summary']);
  return valid.has(r) ? r : 'target';
}

export class ExcelVisualEffectsController {
  constructor({
    stageEl,
    layerEl,
    traceBarEl,
    resolveRect,
    getActiveSheetName,
    onSwitchSheet = null
  }) {
    this.stageEl = stageEl;
    this.layerEl = layerEl;
    this.traceBarEl = traceBarEl;
    this.resolveRect = resolveRect;
    this.getActiveSheetName = getActiveSheetName;
    this.onSwitchSheet = onSwitchSheet;

    this._highlights = [];
    this._highlightTimer = null;
    this._activeTrace = null;
    this._activeStepIndex = -1;
    this._autoPlayTimer = null;

    this._boxesHost = null;
    this._svgEl = null;

    this._initLayerDom();
    this._bindTraceBarEvents();
  }

  _initLayerDom() {
    if (!this.layerEl) return;
    this.layerEl.innerHTML = '';

    const boxesHost = document.createElement('div');
    boxesHost.className = 'excel-highlight-boxes';

    const svg = createSvgEl('svg', {
      class: 'excel-trace-svg',
      'aria-hidden': 'true'
    });
    const defs = createSvgEl('defs');

    const markers = [
      { id: 'excel-arrow-precedent', cls: 'excel-arrow-head is-precedent' },
      { id: 'excel-arrow-dependent', cls: 'excel-arrow-head is-dependent' },
      { id: 'excel-arrow-error', cls: 'excel-arrow-head is-error' }
    ];
    for (const mk of markers) {
      const marker = createSvgEl('marker', {
        id: mk.id,
        viewBox: '0 0 10 10',
        refX: '8',
        refY: '5',
        markerWidth: '7',
        markerHeight: '7',
        orient: 'auto-start-reverse'
      });
      marker.appendChild(createSvgEl('path', { d: 'M 0 1 L 10 5 L 0 9 z', class: mk.cls }));
      defs.appendChild(marker);
    }
    svg.appendChild(defs);

    const edgesGroup = createSvgEl('g', { class: 'excel-trace-edges-group' });
    svg.appendChild(edgesGroup);

    this.layerEl.appendChild(boxesHost);
    this.layerEl.appendChild(svg);

    this._boxesHost = boxesHost;
    this._svgEl = svg;
    this._edgesGroup = edgesGroup;
  }

  _bindTraceBarEvents() {
    if (!this.traceBarEl) return;
    this.traceBarEl.addEventListener('click', (e) => {
      const btn = e.target.closest('[data-trace-action]');
      if (btn) {
        const action = btn.dataset.traceAction;
        if (action === 'prev') this.stepTrace(-1);
        else if (action === 'next') this.stepTrace(1);
        else if (action === 'play') this.toggleAutoPlay();
        else if (action === 'close') this.clearAll();
        return;
      }

      const jumpBtn = e.target.closest('[data-jump-sheet]');
      if (jumpBtn) {
        const targetSheet = jumpBtn.dataset.jumpSheet;
        const targetA1 = jumpBtn.dataset.jumpA1 || 'A1';
        if (targetSheet && typeof this.onSwitchSheet === 'function') {
          this.onSwitchSheet(targetSheet, targetA1);
          setTimeout(() => this.refreshLayout(), 60);
        }
      }
    });
  }

  showHighlights(regions = [], { ttlMs = 12000, persist = false } = {}) {
    if (this._highlightTimer) {
      clearTimeout(this._highlightTimer);
      this._highlightTimer = null;
    }

    const normalized = (Array.isArray(regions) ? regions : [])
      .filter((r) => r && (r.range_a1 || r.rangeA1 || r.a1 || r.anchor))
      .map((r) => ({
        sheetName: r.sheet_name || r.sheetName || this.getActiveSheetName?.() || null,
        rangeA1: r.range_a1 || r.rangeA1 || r.a1 || r.anchor,
        role: normalizeRole(r.role),
        label: r.label || ''
      }));

    this._highlights = normalized;
    this._renderAll();

    if (!persist && ttlMs > 0 && normalized.length > 0) {
      this._highlightTimer = setTimeout(() => {
        if (!this._activeTrace) {
          this._highlights = [];
          this._renderAll();
        }
      }, ttlMs);
    }
  }

  showFormulaTrace(trace, { autoPlay = false, showBar = true } = {}) {
    this._stopAutoPlay();
    this._suppressTraceBar = !showBar;
    if (!trace || typeof trace !== 'object') {
      this._activeTrace = null;
      this._activeStepIndex = -1;
      this._renderAll();
      return;
    }

    const steps = this._normalizeTraceSteps(trace);
    const edges = this._normalizeTraceEdges(trace);
    const crossSheetJumps = this._normalizeCrossSheetJumps(trace, steps);

    this._activeTrace = {
      targetSheet: trace.target_sheet || trace.sheet_name || trace.targetSheet || this.getActiveSheetName?.() || null,
      targetA1: trace.target_a1 || trace.a1 || trace.targetA1 || steps[steps.length - 1]?.a1 || 'A1',
      errorCode: trace.error_code || trace.errorCode || null,
      steps,
      edges,
      crossSheetJumps
    };
    this._activeStepIndex = steps.length > 0 ? 0 : -1;
    this._renderAll();

    if (autoPlay && steps.length > 1) {
      this.startAutoPlay();
    }
  }

  applyReplayVisualFrame(frame) {
    if (!frame) return;
    if (Array.isArray(frame.highlights) && frame.highlights.length > 0) {
      this.showHighlights(frame.highlights, { persist: true });
    } else if (!frame.formulaTrace) {
      this._highlights = [];
    }

    if (frame.formulaTrace) {
      this.showFormulaTrace(frame.formulaTrace, { autoPlay: false, showBar: false });
      if (typeof frame.traceStepIndex === 'number') {
        this._activeStepIndex = Math.max(0, Math.min(this._activeTrace.steps.length - 1, frame.traceStepIndex));
        this._renderAll();
      }
    } else if (!Array.isArray(frame.highlights) || frame.highlights.length === 0) {
      this._activeTrace = null;
      this._activeStepIndex = -1;
      this._renderAll();
    }
  }

  stepTrace(delta) {
    if (!this._activeTrace || this._activeTrace.steps.length === 0) return;
    const len = this._activeTrace.steps.length;
    this._activeStepIndex = ((this._activeStepIndex < 0 ? 0 : this._activeStepIndex) + delta + len) % len;
    const step = this._activeTrace.steps[this._activeStepIndex];
    const activeSheet = this.getActiveSheetName?.() ?? null;
    if (step?.sheetName && activeSheet && step.sheetName !== activeSheet && typeof this.onSwitchSheet === 'function') {
      this.onSwitchSheet(step.sheetName, step.a1);
    }
    this._renderAll();
  }

  toggleAutoPlay() {
    if (this._autoPlayTimer) {
      this._stopAutoPlay();
      this._renderTraceBar();
    } else {
      this.startAutoPlay();
    }
  }

  startAutoPlay() {
    this._stopAutoPlay();
    if (!this._activeTrace || this._activeTrace.steps.length <= 1) return;
    this._autoPlayTimer = setInterval(() => {
      if (!this._activeTrace) {
        this._stopAutoPlay();
        return;
      }
      this.stepTrace(1);
    }, 1350);
    this._renderTraceBar();
  }

  _stopAutoPlay() {
    if (this._autoPlayTimer) {
      clearInterval(this._autoPlayTimer);
      this._autoPlayTimer = null;
    }
  }

  refreshLayout() {
    this._renderAll();
  }

  clearAll() {
    this._stopAutoPlay();
    if (this._highlightTimer) {
      clearTimeout(this._highlightTimer);
      this._highlightTimer = null;
    }
    this._highlights = [];
    this._activeTrace = null;
    this._activeStepIndex = -1;
    this._renderAll();
  }

  getState() {
    return {
      highlightCount: this._highlights.length,
      hasActiveTrace: Boolean(this._activeTrace),
      activeStepIndex: this._activeStepIndex,
      traceStepCount: this._activeTrace?.steps?.length ?? 0,
      crossSheetJumpCount: this._activeTrace?.crossSheetJumps?.length ?? 0
    };
  }

  _normalizeTraceSteps(trace) {
    if (Array.isArray(trace.steps) && trace.steps.length > 0) {
      return trace.steps.map((s, idx) => ({
        stepIndex: s.step_index ?? s.stepIndex ?? (idx + 1),
        sheetName: s.sheet_name || s.sheetName || trace.target_sheet || trace.sheet_name || null,
        a1: s.a1 || s.anchor || 'A1',
        formula: s.formula || '',
        errorCode: s.error_code || s.errorCode || null,
        role: normalizeRole(s.role || 'precedent')
      }));
    }

    // Build steps from focus_trace (precedents -> target -> dependents)
    const out = [];
    const targetSheet = trace.sheet_name || trace.target_sheet || this.getActiveSheetName?.() || 'Sheet1';
    const targetA1 = trace.a1 || trace.target_a1 || 'A1';
    const splitKey = (k) => {
      const idx = String(k).lastIndexOf('!');
      return idx >= 0 ? { sheetName: k.slice(0, idx), a1: k.slice(idx + 1) } : { sheetName: targetSheet, a1: String(k) };
    };

    for (const p of (trace.direct_precedents ?? []).slice(0, 10)) {
      const parsed = splitKey(p);
      out.push({ stepIndex: out.length + 1, sheetName: parsed.sheetName, a1: parsed.a1, formula: '', errorCode: null, role: 'precedent' });
    }
    out.push({
      stepIndex: out.length + 1,
      sheetName: targetSheet,
      a1: targetA1,
      formula: trace.formula || '',
      errorCode: trace.error_code || null,
      role: trace.error_code ? 'error' : 'target'
    });
    for (const d of (trace.direct_dependents ?? []).slice(0, 8)) {
      const parsed = splitKey(d);
      out.push({ stepIndex: out.length + 1, sheetName: parsed.sheetName, a1: parsed.a1, formula: '', errorCode: null, role: 'dependent' });
    }
    return out;
  }

  _normalizeTraceEdges(trace) {
    if (!Array.isArray(trace.edges)) return [];
    return trace.edges.map((e) => ({
      fromSheet: e.from_sheet || e.fromSheet || null,
      fromA1: e.from_a1 || e.fromA1 || 'A1',
      toSheet: e.to_sheet || e.toSheet || null,
      toA1: e.to_a1 || e.toA1 || 'A1',
      kind: e.kind || 'precedent'
    }));
  }

  _normalizeCrossSheetJumps(trace, steps) {
    const activeSheet = this.getActiveSheetName?.() ?? null;
    const raw = Array.isArray(trace.cross_sheet_jumps)
      ? trace.cross_sheet_jumps
      : (Array.isArray(trace.crossSheetJumps) ? trace.crossSheetJumps : []);

    const jumps = [];
    const seen = new Set();
    const pushJump = (sheetName, a1) => {
      if (!sheetName) return;
      const key = `${sheetName}!${a1}`;
      if (seen.has(key)) return;
      seen.add(key);
      jumps.push({ sheetName, a1, cell: key, isOtherSheet: activeSheet ? sheetName !== activeSheet : false });
    };

    for (const j of raw) {
      pushJump(j.sheet_name || j.sheetName, j.a1 || 'A1');
    }
    for (const s of steps) {
      if (s.sheetName && activeSheet && s.sheetName !== activeSheet) {
        pushJump(s.sheetName, s.a1);
      }
    }
    return jumps.slice(0, 8);
  }

  _renderAll() {
    if (!this._boxesHost || !this._edgesGroup) return;
    this._boxesHost.innerHTML = '';
    this._edgesGroup.innerHTML = '';

    const activeSheet = this.getActiveSheetName?.() ?? null;

    // 1. Render region highlight boxes
    for (const hl of this._highlights) {
      if (hl.sheetName && activeSheet && hl.sheetName !== activeSheet) continue;
      const rect = this.resolveRect({ anchor: hl.rangeA1, sheetName: hl.sheetName });
      if (!rect) continue;
      this._appendHighlightBox(rect, hl.role, hl.label || hl.rangeA1, false);
    }

    // 2. Render active formula trace nodes & animated SVG connectors
    if (this._activeTrace) {
      const { steps, edges } = this._activeTrace;
      const focusedStep = this._activeStepIndex >= 0 ? steps[this._activeStepIndex] : null;

      // Sync SVG viewBox to stage dimensions
      if (this.stageEl && this._svgEl) {
        const sr = this.stageEl.getBoundingClientRect();
        const sw = Math.max(320, Math.round(sr.width));
        const sh = Math.max(240, Math.round(sr.height));
        this._svgEl.setAttribute('viewBox', `0 0 ${sw} ${sh}`);
      }

      for (let i = 0; i < steps.length; i++) {
        const st = steps[i];
        if (st.sheetName && activeSheet && st.sheetName !== activeSheet) continue;
        const rect = this.resolveRect({ anchor: st.a1, sheetName: st.sheetName });
        if (!rect) continue;
        const isFocused = focusedStep && focusedStep.sheetName === st.sheetName && focusedStep.a1 === st.a1;
        const roleTag = st.errorCode ? `${st.a1} ${st.errorCode}` : `${st.a1}`;
        this._appendHighlightBox(rect, st.role, roleTag, isFocused);
      }

      for (const edge of edges) {
        if (activeSheet && ((edge.fromSheet && edge.fromSheet !== activeSheet) || (edge.toSheet && edge.toSheet !== activeSheet))) {
          continue;
        }
        const fromRect = this.resolveRect({ anchor: edge.fromA1, sheetName: edge.fromSheet });
        const toRect = this.resolveRect({ anchor: edge.toA1, sheetName: edge.toSheet });
        if (!fromRect || !toRect) continue;

        const x1 = Math.round(fromRect.x + fromRect.width * 0.5);
        const y1 = Math.round(fromRect.y + fromRect.height * 0.5);
        const x2 = Math.round(toRect.x + toRect.width * 0.5);
        const y2 = Math.round(toRect.y + toRect.height * 0.5);
        const dx = x2 - x1;
        const dy = y2 - y1;
        const curveOffset = Math.min(48, Math.max(18, Math.hypot(dx, dy) * 0.22));
        const cx = Math.round((x1 + x2) / 2);
        const cy = Math.round((y1 + y2) / 2 - curveOffset);

        const isError = edge.kind === 'error_propagation';
        const isDep = edge.kind === 'dependent';
        const markerId = isError
          ? 'url(#excel-arrow-error)'
          : (isDep ? 'url(#excel-arrow-dependent)' : 'url(#excel-arrow-precedent)');

        const path = createSvgEl('path', {
          d: `M ${x1} ${y1} Q ${cx} ${cy} ${x2} ${y2}`,
          class: `excel-trace-path is-${isError ? 'error' : (isDep ? 'dependent' : 'precedent')}`,
          'marker-end': markerId
        });
        this._edgesGroup.appendChild(path);

        const dot = createSvgEl('circle', {
          cx: x1,
          cy: y1,
          r: '4',
          class: `excel-trace-node-dot is-${isError ? 'error' : (isDep ? 'dependent' : 'precedent')}`
        });
        this._edgesGroup.appendChild(dot);
      }
    }

    this._renderTraceBar();
  }

  _appendHighlightBox(rect, role, label, isFocused) {
    const box = document.createElement('div');
    box.className = `excel-hl-box${isFocused ? ' is-focused' : ''}`;
    box.dataset.role = role;
    box.style.setProperty('--hl-x', `${Math.round(rect.x)}px`);
    box.style.setProperty('--hl-y', `${Math.round(rect.y)}px`);
    box.style.setProperty('--hl-w', `${Math.round(rect.width)}px`);
    box.style.setProperty('--hl-h', `${Math.round(rect.height)}px`);

    if (label) {
      const badge = document.createElement('span');
      badge.className = 'excel-hl-badge';
      badge.textContent = label;
      box.appendChild(badge);
    }

    this._boxesHost.appendChild(box);
  }

  _renderTraceBar() {
    if (!this.traceBarEl) return;
    if (!this._activeTrace || this._suppressTraceBar) {
      this.traceBarEl.classList.remove('visible');
      this.traceBarEl.innerHTML = '';
      return;
    }

    const { targetSheet, targetA1, errorCode, steps, crossSheetJumps } = this._activeTrace;
    const step = this._activeStepIndex >= 0 ? steps[this._activeStepIndex] : null;
    const activeSheet = this.getActiveSheetName?.() ?? null;

    this.traceBarEl.innerHTML = '';
    this.traceBarEl.classList.add('visible');

    const topRow = document.createElement('div');
    topRow.className = 'excel-trace-bar-top';

    const titleWrap = document.createElement('div');
    titleWrap.className = 'excel-trace-title-wrap';

    const dot = document.createElement('span');
    dot.className = `excel-trace-dot${errorCode ? ' is-error' : ''}`;
    titleWrap.appendChild(dot);

    const title = document.createElement('span');
    title.className = 'excel-trace-title';
    const cellRef = targetSheet ? `${targetSheet}!${targetA1}` : targetA1;
    const stepSummary = step
      ? t('excel.trace.stepInfo', {
          step: this._activeStepIndex + 1,
          total: steps.length,
          cell: `${step.sheetName ? `${step.sheetName}!` : ''}${step.a1}`
        })
      : cellRef;
    title.textContent = errorCode
      ? t('excel.trace.errorTitle', { cell: cellRef, code: errorCode, detail: stepSummary })
      : t('excel.trace.title', { cell: cellRef, detail: stepSummary });
    titleWrap.appendChild(title);

    const controls = document.createElement('div');
    controls.className = 'excel-trace-controls';

    const prevBtn = document.createElement('button');
    prevBtn.type = 'button';
    prevBtn.className = 'excel-trace-btn';
    prevBtn.dataset.traceAction = 'prev';
    prevBtn.textContent = t('excel.trace.prev');

    const nextBtn = document.createElement('button');
    nextBtn.type = 'button';
    nextBtn.className = 'excel-trace-btn';
    nextBtn.dataset.traceAction = 'next';
    nextBtn.textContent = t('excel.trace.next');

    const playBtn = document.createElement('button');
    playBtn.type = 'button';
    playBtn.className = `excel-trace-btn${this._autoPlayTimer ? ' is-active' : ''}`;
    playBtn.dataset.traceAction = 'play';
    playBtn.textContent = this._autoPlayTimer ? t('excel.trace.pause') : t('excel.trace.play');

    const closeBtn = document.createElement('button');
    closeBtn.type = 'button';
    closeBtn.className = 'excel-trace-btn';
    closeBtn.dataset.traceAction = 'close';
    closeBtn.textContent = '✕';

    controls.append(prevBtn, nextBtn, playBtn, closeBtn);
    topRow.append(titleWrap, controls);
    this.traceBarEl.appendChild(topRow);

    if (step?.formula) {
      const formulaLine = document.createElement('div');
      formulaLine.className = 'excel-trace-formula';
      formulaLine.textContent = `${step.a1}: ${step.formula}`;
      this.traceBarEl.appendChild(formulaLine);
    }

    const otherSheetJumps = crossSheetJumps.filter((j) => !activeSheet || j.sheetName !== activeSheet);
    if (otherSheetJumps.length > 0) {
      const jumpRow = document.createElement('div');
      jumpRow.className = 'excel-trace-jumps';
      const jumpLabel = document.createElement('span');
      jumpLabel.className = 'excel-trace-jump-label';
      jumpLabel.textContent = t('excel.trace.crossSheetHint');
      jumpRow.appendChild(jumpLabel);

      for (const j of otherSheetJumps.slice(0, 6)) {
        const pill = document.createElement('button');
        pill.type = 'button';
        pill.className = 'excel-trace-jump-pill';
        pill.dataset.jumpSheet = j.sheetName;
        pill.dataset.jumpA1 = j.a1;
        pill.textContent = `↪ ${j.sheetName}!${j.a1}`;
        jumpRow.appendChild(pill);
      }
      this.traceBarEl.appendChild(jumpRow);
    }
  }
}
