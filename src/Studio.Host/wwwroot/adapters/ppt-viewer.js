// src/Studio.Host/wwwroot/adapters/ppt-viewer.js
import { t } from '../i18n.js?v=2.1.1';

function tr(key, vars, fallback) {
  const val = t(key, vars);
  return val && val !== key ? val : fallback;
}

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function sanitizeHex6(hex) {
  const s = String(hex ?? '').trim().replace(/^#/, '');
  return /^[0-9a-fA-F]{6}$/.test(s) ? `#${s}` : null;
}

function sanitizeAlign(align) {
  const a = String(align ?? '').toLowerCase();
  if (a === 'center' || a === 'right' || a === 'justify' || a === 'left') return a;
  return 'left';
}

const CHART_PALETTE = ['#2563EB', '#059669', '#D97706', '#7C3AED', '#0891B2', '#DC2626'];

function renderChartSvg(chart) {
  if (!chart || !Array.isArray(chart.categories) || chart.categories.length === 0 || !Array.isArray(chart.series) || chart.series.length === 0) {
    return '<div class="pdf-muted">Empty Chart</div>';
  }

  const type = String(chart.chartType ?? 'column').toLowerCase();
  const cats = chart.categories;
  const series = chart.series;
  const W = 400;
  const H = 200;
  const padL = 36;
  const padR = 14;
  const padT = 12;
  const padB = 28;
  const plotW = W - padL - padR;
  const plotH = H - padT - padB;

  const titleHtml = chart.title
    ? `<div class="ppt-chart-title">${escapeHtml(chart.title)}</div>`
    : '';

  const legendItems = type === 'pie'
    ? cats.map((c, idx) => `<span class="ppt-chart-legend-item"><span class="ppt-chart-swatch" style="background:${CHART_PALETTE[idx % CHART_PALETTE.length]}"></span>${escapeHtml(c)}</span>`).join('')
    : series.map((s, idx) => {
      const col = sanitizeHex6(s.colorHex) ?? CHART_PALETTE[idx % CHART_PALETTE.length];
      return `<span class="ppt-chart-legend-item"><span class="ppt-chart-swatch" style="background:${col}"></span>${escapeHtml(s.name)}</span>`;
    }).join('');

  if (type === 'pie') {
    const vals = (series[0].values ?? []).map((v) => Math.max(0, Number(v) || 0));
    const total = vals.reduce((acc, v) => acc + v, 0) || 1;
    const cx = W / 2;
    const cy = H / 2;
    const r = Math.min(plotW, plotH) * 0.45;
    let angle = -Math.PI / 2;
    const slices = vals.map((v, idx) => {
      const span = (v / total) * Math.PI * 2;
      const x1 = cx + r * Math.cos(angle);
      const y1 = cy + r * Math.sin(angle);
      const x2 = cx + r * Math.cos(angle + span);
      const y2 = cy + r * Math.sin(angle + span);
      const large = span > Math.PI ? 1 : 0;
      const col = CHART_PALETTE[idx % CHART_PALETTE.length];
      angle += span;
      if (span >= Math.PI * 1.999) {
        return `<circle cx="${cx}" cy="${cy}" r="${r}" fill="${col}" />`;
      }
      return `<path d="M ${cx} ${cy} L ${x1.toFixed(1)} ${y1.toFixed(1)} A ${r} ${r} 0 ${large} 1 ${x2.toFixed(1)} ${y2.toFixed(1)} Z" fill="${col}" stroke="#fff" stroke-width="1.5" />`;
    }).join('');
    return `
      <div class="ppt-chart-card">
        ${titleHtml}
        <svg class="ppt-chart-svg" viewBox="0 0 ${W} ${H}" preserveAspectRatio="xMidYMid meet">${slices}</svg>
        <div class="ppt-chart-legend">${legendItems}</div>
      </div>
    `;
  }

  const allVals = series.flatMap((s) => (s.values ?? []).map((v) => Number(v) || 0));
  const maxVal = Math.max(1, ...allVals);
  const gridLines = [0, 0.25, 0.5, 0.75, 1].map((f) => {
    const gy = padT + plotH - f * plotH;
    const lbl = Math.round(maxVal * f);
    return `<line x1="${padL}" y1="${gy.toFixed(1)}" x2="${W - padR}" y2="${gy.toFixed(1)}" stroke="#e2e8f0" stroke-width="1" />
      <text x="${padL - 4}" y="${(gy + 3).toFixed(1)}" text-anchor="end" font-size="9" fill="#64748b">${lbl}</text>`;
  }).join('');

  let geom = '';
  if (type === 'line') {
    const stepX = cats.length > 1 ? plotW / (cats.length - 1) : plotW / 2;
    geom = series.map((s, sIdx) => {
      const col = sanitizeHex6(s.colorHex) ?? CHART_PALETTE[sIdx % CHART_PALETTE.length];
      const pts = cats.map((_, cIdx) => {
        const val = Number(s.values?.[cIdx]) || 0;
        const px = cats.length > 1 ? padL + cIdx * stepX : padL + plotW / 2;
        const py = padT + plotH - (val / maxVal) * plotH;
        return { px, py };
      });
      const d = pts.map((p, i) => `${i === 0 ? 'M' : 'L'} ${p.px.toFixed(1)} ${p.py.toFixed(1)}`).join(' ');
      const dots = pts.map((p) => `<circle cx="${p.px.toFixed(1)}" cy="${p.py.toFixed(1)}" r="3.2" fill="${col}" stroke="#fff" stroke-width="1" />`).join('');
      return `<path d="${d}" fill="none" stroke="${col}" stroke-width="2.2" />${dots}`;
    }).join('');
    geom += cats.map((c, cIdx) => {
      const px = cats.length > 1 ? padL + cIdx * stepX : padL + plotW / 2;
      return `<text x="${px.toFixed(1)}" y="${H - 8}" text-anchor="middle" font-size="9.5" fill="#475569">${escapeHtml(c)}</text>`;
    }).join('');
  } else if (type === 'bar') {
    const groupH = plotH / cats.length;
    const barH = Math.max(4, (groupH * 0.72) / series.length);
    geom = cats.map((c, cIdx) => {
      const gy = padT + cIdx * groupH + groupH * 0.14;
      const bars = series.map((s, sIdx) => {
        const val = Math.max(0, Number(s.values?.[cIdx]) || 0);
        const bw = (val / maxVal) * plotW;
        const col = sanitizeHex6(s.colorHex) ?? CHART_PALETTE[sIdx % CHART_PALETTE.length];
        return `<rect x="${padL}" y="${(gy + sIdx * barH).toFixed(1)}" width="${bw.toFixed(1)}" height="${Math.max(2, barH - 1).toFixed(1)}" fill="${col}" rx="1.5" />`;
      }).join('');
      return `${bars}<text x="${padL - 4}" y="${(gy + (series.length * barH) / 2 + 3).toFixed(1)}" text-anchor="end" font-size="9" fill="#475569">${escapeHtml(c)}</text>`;
    }).join('');
  } else {
    const groupW = plotW / cats.length;
    const barW = Math.max(4, (groupW * 0.72) / series.length);
    geom = cats.map((c, cIdx) => {
      const gx = padL + cIdx * groupW + groupW * 0.14;
      const bars = series.map((s, sIdx) => {
        const val = Math.max(0, Number(s.values?.[cIdx]) || 0);
        const bh = (val / maxVal) * plotH;
        const by = padT + plotH - bh;
        const col = sanitizeHex6(s.colorHex) ?? CHART_PALETTE[sIdx % CHART_PALETTE.length];
        return `<rect x="${(gx + sIdx * barW).toFixed(1)}" y="${by.toFixed(1)}" width="${Math.max(2, barW - 1.5).toFixed(1)}" height="${bh.toFixed(1)}" fill="${col}" rx="1.5" />`;
      }).join('');
      return `${bars}<text x="${(padL + cIdx * groupW + groupW / 2).toFixed(1)}" y="${H - 8}" text-anchor="middle" font-size="9.5" fill="#475569">${escapeHtml(c)}</text>`;
    }).join('');
  }

  return `
    <div class="ppt-chart-card">
      ${titleHtml}
      <svg class="ppt-chart-svg" viewBox="0 0 ${W} ${H}" preserveAspectRatio="xMidYMid meet">
        ${type === 'bar' ? '' : gridLines}
        ${geom}
      </svg>
      <div class="ppt-chart-legend">${legendItems}</div>
    </div>
  `;
}

function renderRichParagraphsHtml(shape, slideWidthPt) {
  const baseFontPt = shape.fontSizePt || 14;
  const baseBold = shape.bold ? '700' : '400';
  const baseColor = sanitizeHex6(shape.textColorHex);
  const baseAlign = sanitizeAlign(shape.textAlign);

  if (Array.isArray(shape.paragraphs) && shape.paragraphs.length > 0) {
    const paras = shape.paragraphs.map((p) => {
      const align = sanitizeAlign(p.align || baseAlign);
      const level = Math.max(0, Math.min(8, Number(p.level) || 0));
      const indentEm = (level * 1.15).toFixed(2);
      const bulletHtml = p.isBullet
        ? `<span class="ppt-rich-bullet">${escapeHtml(p.bulletChar || '•')}</span>`
        : '';
      const runs = (p.runs ?? []).map((r) => {
        const fsPt = r.fontSizePt || baseFontPt;
        const fsCqw = ((fsPt / slideWidthPt) * 100).toFixed(4);
        const fw = r.bold ? '700' : baseBold;
        const fi = r.italic ? 'italic' : 'normal';
        const col = sanitizeHex6(r.colorHex) ?? baseColor;
        const colCss = col ? `color:${col};` : '';
        return `<span style="font-size:${fsCqw}cqw;font-weight:${fw};font-style:${fi};${colCss}">${escapeHtml(r.text)}</span>`;
      }).join('');
      const fallbackText = !runs && p.isBullet ? '' : runs;
      return `<div class="ppt-rich-para" style="text-align:${align};padding-left:${indentEm}em;">${bulletHtml}${fallbackText}</div>`;
    }).join('');
    return `<div class="ppt-shape-rich-text">${paras}</div>`;
  }

  const fontSizeCqw = ((baseFontPt / slideWidthPt) * 100).toFixed(4);
  const colorStyle = baseColor ? `color:${baseColor};` : '';
  return `<div class="ppt-shape-text" style="font-size:${fontSizeCqw}cqw;font-weight:${baseBold};${colorStyle}text-align:${baseAlign};">${escapeHtml(shape.text)}</div>`;
}

export class PptDeckViewer {
  constructor({ container, workspaceId, branchId, documentId, onTrace, onMutated }) {
    this.container = container;
    this.workspaceId = workspaceId;
    this.branchId = branchId;
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});

    this.projection = null;
    this.activeSlideNumber = 1;
    this.selectedShapeId = null;
    this.focusedShapeId = null;
    this.showAuditOverlay = false;
    this._dragState = null;
  }

  setDocument(documentId) {
    if (this.documentId !== documentId) {
      this.documentId = documentId;
      this.projection = null;
      this.activeSlideNumber = 1;
      this.selectedShapeId = null;
    }
  }

  async load() {
    const qs = new URLSearchParams({ documentId: this.documentId });
    const res = await fetch(`/api/ppt/projection?${qs}`);
    if (!res.ok) {
      this.container.innerHTML = `<div class="pdf-error">${escapeHtml(t('ppt.loadFailed', { status: res.status }))}</div>`;
      return;
    }
    const data = await res.json();
    this.render(data.projection ?? data);
  }

  applyDeckProjection({ documentId, projection, focusSlide, focusShapeId }) {
    if (documentId) this.setDocument(documentId);
    if (focusSlide) this.activeSlideNumber = focusSlide;
    if (focusShapeId) {
      this.focusedShapeId = focusShapeId;
      this.selectedShapeId = focusShapeId;
    }
    if (projection) this.render(projection);
  }

  applyFocusShape({ documentId, slideNumber, shapeId }) {
    if (documentId && documentId !== this.documentId) {
      this.setDocument(documentId);
    }
    if (slideNumber) this.activeSlideNumber = slideNumber;
    this.focusedShapeId = shapeId ?? null;
    if (!this.projection) {
      this.load();
    } else {
      this.render(this.projection);
    }
  }

  render(projection) {
    this.projection = projection;
    const slides = projection?.slides ?? [];
    if (slides.length === 0) {
      this.container.innerHTML = `<div class="pdf-loading">${escapeHtml(t('ppt.empty'))}</div>`;
      return;
    }

    if (this.activeSlideNumber < 1 || this.activeSlideNumber > slides.length) {
      this.activeSlideNumber = 1;
    }
    const slide = slides[this.activeSlideNumber - 1];
    const ratio = (projection.slideWidthPt || 960) / Math.max(1, projection.slideHeightPt || 540);
    const totalWarnings = projection.layoutWarnings?.length ?? 0;

    const warnCountsByShape = new Map();
    for (const w of (slide.layoutWarnings ?? [])) {
      if (w.shapeId) {
        warnCountsByShape.set(w.shapeId, (warnCountsByShape.get(w.shapeId) ?? 0) + 1);
      }
    }

    const selectedShape = (slide.shapes ?? []).find((s) => s.shapeId === this.selectedShapeId)
      ?? null;

    const themeColors = projection.theme?.colorScheme ?? null;
    const themeSwatchesHtml = themeColors
      ? `<span class="ppt-theme-swatches" title="${escapeHtml(projection.theme?.majorFont ?? 'Theme')}">
          ${['dk1', 'accent1', 'accent2', 'accent3', 'accent4'].map((k) => {
            const hex = sanitizeHex6(themeColors[k]);
            return hex ? `<span class="ppt-theme-dot" style="background:${hex}" title="${k}: ${hex}"></span>` : '';
          }).join('')}
        </span>`
      : '';

    const thumbsHtml = slides.map((s) => {
      const isAct = s.slideNumber === this.activeSlideNumber ? ' active' : '';
      const wCount = s.layoutWarnings?.length ?? 0;
      return `
        <div class="ppt-thumb${isAct}" data-slide-num="${s.slideNumber}">
          <div class="ppt-thumb-num">
            <span>#${s.slideNumber}</span>
            ${wCount > 0 ? `<span class="ppt-thumb-warn">⚠ ${wCount}</span>` : `<span class="pdf-muted">${escapeHtml(t('common.items', { count: s.shapes.length }))}</span>`}
          </div>
          <div class="ppt-thumb-title">${escapeHtml(s.title)}</div>
        </div>
      `;
    }).join('');

    const stageBgParts = [];
    const bgHex = sanitizeHex6(slide.backgroundColorHex);
    if (bgHex) stageBgParts.push(`background-color:${bgHex};`);
    if (slide.backgroundImagePath) {
      const bgUrl = `/api/ppt/media?documentId=${encodeURIComponent(this.documentId)}&part=${encodeURIComponent(slide.backgroundImagePath)}`;
      stageBgParts.push(`background-image:url('${bgUrl}');background-size:100% 100%;background-repeat:no-repeat;`);
    }

    const slideWidthPt = projection.slideWidthPt || 960;
    const shapesHtml = (slide.shapes ?? []).map((sh) => {
      const b = sh.bBox ?? sh.bbox ?? { x0: 0, y0: 0, x1: 0.2, y1: 0.1 };
      const widthPct = Math.max(0.5, (b.x1 - b.x0) * 100);
      const heightPct = Math.max(0.5, (b.y1 - b.y0) * 100);
      const fillHex = sanitizeHex6(sh.fillColorHex ?? sh.fillHex);
      const borderHex = sanitizeHex6(sh.borderColorHex);
      const borderWidthPx = borderHex ? Math.max(1, Math.min(8, Number(sh.borderWidthPt) || 1.2)) : 0;
      const isSelected = sh.shapeId === this.selectedShapeId;
      const isTransparentText = sh.kind === 'textbox' && !fillHex && !borderHex && !sh.imagePath && Boolean(sh.text);
      const warnCount = warnCountsByShape.get(sh.shapeId) ?? 0;

      const cls = [
        'ppt-shape',
        sh.kind === 'picture' ? 'ppt-shape-pic' : '',
        sh.isRoundedRect ? 'ppt-shape-rounded' : '',
        isTransparentText ? 'ppt-shape-textflow' : '',
        isSelected ? 'selected' : '',
        sh.shapeId === this.focusedShapeId ? 'focused' : '',
        this.showAuditOverlay && warnCount > 0 ? 'has-warning' : ''
      ].filter(Boolean).join(' ');

      const fillStyle = fillHex ? `background-color:${fillHex};` : '';
      const borderStyle = borderHex ? `border:${borderWidthPx.toFixed(1)}px solid ${borderHex};` : '';
      const heightStyle = isTransparentText
        ? `min-height:${heightPct.toFixed(2)}%;`
        : `height:${heightPct.toFixed(2)}%;`;
      const style = `left:${(b.x0 * 100).toFixed(2)}%;top:${(b.y0 * 100).toFixed(2)}%;width:${widthPct.toFixed(2)}%;${heightStyle}${fillStyle}${borderStyle}`;

      let inner = '';
      if (sh.imagePath) {
        const imgUrl = `/api/ppt/media?documentId=${encodeURIComponent(this.documentId)}&part=${encodeURIComponent(sh.imagePath)}`;
        inner += `<img class="ppt-picture" src="${imgUrl}" alt="${escapeHtml(sh.name)}" loading="lazy" draggable="false" />`;
      }

      if (sh.kind === 'table' && Array.isArray(sh.tableRows)) {
        const rowsHtml = sh.tableRows.map((row) => `<tr>${row.map((c) => `<td>${escapeHtml(c)}</td>`).join('')}</tr>`).join('');
        inner += `<table class="ppt-table">${rowsHtml}</table>`;
      } else if (sh.kind === 'chart' && sh.chart) {
        inner += renderChartSvg(sh.chart);
      } else if (sh.text || (Array.isArray(sh.paragraphs) && sh.paragraphs.length > 0)) {
        inner += renderRichParagraphsHtml(sh, slideWidthPt);
      }

      const warnBadge = warnCount > 0 && (this.showAuditOverlay || isSelected)
        ? `<span class="ppt-shape-warn-badge">⚠ ${warnCount}</span>`
        : '';
      const resizeHandle = isSelected
        ? `<div class="ppt-resize-handle" data-resize-shape-id="${escapeHtml(sh.shapeId)}" title="Resize"></div>`
        : '';

      return `
        <div class="${cls}" style="${style}" data-shape-id="${escapeHtml(sh.shapeId)}" title="${escapeHtml(sh.name)}">
          <span class="ppt-shape-tag">${escapeHtml(sh.shapeId)}</span>
          ${warnBadge}
          ${inner}
          ${resizeHandle}
        </div>
      `;
    }).join('');

    const warningsHtml = (slide.layoutWarnings ?? []).length === 0
      ? `<div class="pdf-muted">${escapeHtml(t('ppt.auditClean'))}</div>`
      : slide.layoutWarnings.map((w) => `
          <div class="pdf-card pdf-card-alert">
            <div class="pdf-card-head"><strong>${escapeHtml(t('ppt.auditWarn'))}</strong></div>
            <div class="pdf-card-body">${escapeHtml(w.message)}</div>
          </div>
        `).join('');

    const inlineEditorBar = selectedShape
      ? `
        <div class="ppt-inline-editor">
          <div class="ppt-inline-editor-head">
            <strong>${escapeHtml(selectedShape.name || selectedShape.shapeId)}</strong>
            <span class="pdf-muted">${escapeHtml(selectedShape.shapeId)}${selectedShape.fontSizePt ? ` · ${selectedShape.fontSizePt}pt` : ''}</span>
          </div>
          ${selectedShape.kind === 'textbox' ? `<textarea id="ppt-shape-editor" class="ppt-textarea">${escapeHtml(selectedShape.text)}</textarea>` : ''}
          <div class="ppt-shape-actions-row">
            ${selectedShape.kind === 'textbox' ? `<button id="btn-ppt-save-shape" class="btn-rev-accept" type="button">${escapeHtml(t('ppt.saveChanges'))}</button>` : ''}
            <button id="btn-ppt-shape-front" class="btn-pdf" type="button">${escapeHtml(tr('ppt.bringFront', null, '置于顶层'))}</button>
            <button id="btn-ppt-shape-back" class="btn-pdf" type="button">${escapeHtml(tr('ppt.sendBack', null, '置于底层'))}</button>
            <button id="btn-ppt-shape-delete" class="btn-rev-reject" type="button">${escapeHtml(tr('ppt.deleteShape', null, '删除元素'))}</button>
            <button id="btn-ppt-close-editor" class="btn-pdf" type="button">${escapeHtml(t('common.close'))}</button>
          </div>
        </div>
      `
      : `
        <div class="ppt-inline-editor">
          <div class="ppt-inline-editor-head">
            <strong>${escapeHtml(tr('ppt.canvasHintTitle', null, '画布交互'))}</strong>
            <span class="pdf-muted">${escapeHtml(slide.layoutName || 'Layout')}</span>
          </div>
          <div class="pdf-muted">${escapeHtml(tr('ppt.canvasHint', null, '点击任意元素可编辑文本、拖拽移动、右下角缩放或调整层级。'))}</div>
        </div>
      `;

    const notesPanel = `
      <div class="ppt-notes-bar">
        <div class="ppt-inline-editor-head">
          <strong>${escapeHtml(t('ppt.notesTitle'))}</strong>
          <button id="btn-ppt-save-notes" class="btn-pdf" type="button">${escapeHtml(tr('ppt.saveNotes', null, '保存备注'))}</button>
        </div>
        <textarea id="ppt-notes-editor" class="ppt-notes-editor" placeholder="${escapeHtml(t('ppt.notesEmpty'))}">${escapeHtml(slide.notes || '')}</textarea>
      </div>
    `;

    const auditBar = this.showAuditOverlay
      ? `
        <div class="ppt-notes-bar">
          <div class="pdf-section-title" style="margin-bottom:6px;">${escapeHtml(t('ppt.auditBarTitle', { count: slide.layoutWarnings?.length ?? 0 }))}</div>
          <div class="pdf-card-stack">${warningsHtml}</div>
        </div>
      `
      : '';

    this.container.innerHTML = `
      <div class="ppt-shell">
        <div class="ppt-toolbar">
          <div>
            <strong>${escapeHtml(t('ppt.pageCounter', { cur: slide.slideNumber, total: slides.length }))}</strong>
            <span class="pdf-muted">${escapeHtml(t('ppt.aspectRatio', { ratio: projection.aspectRatio }))}</span>
            ${themeSwatchesHtml}
          </div>
          <div class="ppt-toolbar-actions">
            <button id="btn-ppt-add-rect" class="btn-pdf" type="button">${escapeHtml(tr('ppt.addShape', null, '+ 形状'))}</button>
            <button id="btn-ppt-insert-img" class="btn-pdf" type="button">${escapeHtml(tr('ppt.insertImage', null, '+ 图片'))}</button>
            <input id="ppt-img-file-input" class="ppt-file-input-hidden" type="file" accept="image/png,image/jpeg,image/gif,image/webp" />
            <button id="btn-ppt-clone" class="btn-pdf" type="button">${escapeHtml(t('ppt.cloneSlide'))}</button>
            <button id="btn-ppt-audit" class="btn-pdf${this.showAuditOverlay ? ' active' : ''}" type="button">${escapeHtml(t('ppt.audit'))}${totalWarnings > 0 ? ` (${totalWarnings})` : ''}</button>
          </div>
        </div>
        <div class="ppt-body-grid">
          <aside class="ppt-thumbs">${thumbsHtml}</aside>
          <section class="ppt-stage-wrap">
            <div class="ppt-slide-stage" id="ppt-slide-stage" style="aspect-ratio:${ratio.toFixed(4)};${stageBgParts.join('')}">
              ${shapesHtml}
            </div>
            ${auditBar}
            <div class="ppt-bottom-panels">
              ${inlineEditorBar}
              ${notesPanel}
            </div>
          </section>
        </div>
      </div>
    `;

    this.bindEvents(slide, selectedShape);
  }

  async _callShapeApi(body, traceKey) {
    const res = await fetch('/api/ppt/shapes', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        author: 'human:studio',
        ...body
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace(`${traceKey}.err`, payload);
      return null;
    }
    this.onTrace(traceKey, { action: body.action, shapeId: payload.result?.targetShapeId ?? body.shapeId });
    if (payload.result?.targetShapeId && (body.action === 'add' || body.action === 'move_resize')) {
      this.selectedShapeId = payload.result.targetShapeId;
    } else if (body.action === 'delete') {
      this.selectedShapeId = null;
    }
    if (payload.track?.projection) this.render(payload.track.projection);
    await this.onMutated(payload);
    return payload;
  }

  bindEvents(slide, selectedShape) {
    const stageEl = this.container.querySelector('#ppt-slide-stage');

    this.container.querySelectorAll('.ppt-thumb').forEach((el) => {
      el.addEventListener('click', () => {
        this.activeSlideNumber = Number(el.getAttribute('data-slide-num')) || 1;
        this.selectedShapeId = null;
        this.render(this.projection);
      });
    });

    this.container.querySelectorAll('.ppt-shape').forEach((el) => {
      el.addEventListener('pointerdown', (ev) => {
        if (ev.button !== 0) return;
        const shapeId = el.getAttribute('data-shape-id');
        if (!shapeId) return;
        const isResize = ev.target?.classList?.contains('ppt-resize-handle');

        if (this.selectedShapeId !== shapeId && !isResize) {
          this.selectedShapeId = shapeId;
          this.render(this.projection);
          return;
        }

        const shape = (slide.shapes ?? []).find((s) => s.shapeId === shapeId);
        if (!shape || !stageEl) return;
        const stageRect = stageEl.getBoundingClientRect();
        if (stageRect.width < 10 || stageRect.height < 10) return;

        ev.preventDefault();
        ev.stopPropagation();
        const b = shape.bBox ?? shape.bbox ?? { x0: 0, y0: 0, x1: 0.2, y1: 0.1 };
        const startX = ev.clientX;
        const startY = ev.clientY;
        const startBox = { x0: b.x0, y0: b.y0, x1: b.x1, y1: b.y1 };
        let currentBox = { ...startBox };
        let moved = false;

        el.classList.add('dragging');
        el.setPointerCapture?.(ev.pointerId);

        const onMove = (moveEv) => {
          const dx = (moveEv.clientX - startX) / stageRect.width;
          const dy = (moveEv.clientY - startY) / stageRect.height;
          if (Math.abs(dx) > 0.002 || Math.abs(dy) > 0.002) moved = true;

          if (isResize) {
            currentBox = {
              x0: startBox.x0,
              y0: startBox.y0,
              x1: Math.max(startBox.x0 + 0.03, Math.min(1, startBox.x1 + dx)),
              y1: Math.max(startBox.y0 + 0.03, Math.min(1, startBox.y1 + dy))
            };
          } else {
            const w = startBox.x1 - startBox.x0;
            const h = startBox.y1 - startBox.y0;
            const nx0 = Math.max(0, Math.min(1 - w, startBox.x0 + dx));
            const ny0 = Math.max(0, Math.min(1 - h, startBox.y0 + dy));
            currentBox = { x0: nx0, y0: ny0, x1: nx0 + w, y1: ny0 + h };
          }

          el.style.left = `${(currentBox.x0 * 100).toFixed(2)}%`;
          el.style.top = `${(currentBox.y0 * 100).toFixed(2)}%`;
          el.style.width = `${Math.max(0.5, (currentBox.x1 - currentBox.x0) * 100).toFixed(2)}%`;
          el.style.height = `${Math.max(0.5, (currentBox.y1 - currentBox.y0) * 100).toFixed(2)}%`;
        };

        const onUp = async () => {
          el.classList.remove('dragging');
          el.removeEventListener('pointermove', onMove);
          el.removeEventListener('pointerup', onUp);
          el.removeEventListener('pointercancel', onUp);
          if (!moved) return;

          await this._callShapeApi({
            slideNumber: slide.slideNumber,
            action: 'move_resize',
            shapeId,
            bBox: {
              x0: Number(currentBox.x0.toFixed(4)),
              y0: Number(currentBox.y0.toFixed(4)),
              x1: Number(currentBox.x1.toFixed(4)),
              y1: Number(currentBox.y1.toFixed(4))
            }
          }, 'ppt.shape.move_resize');
        };

        el.addEventListener('pointermove', onMove);
        el.addEventListener('pointerup', onUp);
        el.addEventListener('pointercancel', onUp);
      });
    });

    this.container.querySelector('#btn-ppt-save-shape')?.addEventListener('click', async () => {
      if (!selectedShape) return;
      const newText = this.container.querySelector('#ppt-shape-editor')?.value ?? '';
      const res = await fetch('/api/ppt/edit', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          slideNumber: slide.slideNumber,
          shapeId: selectedShape.shapeId,
          newText,
          expectedContentHash: selectedShape.contentHash,
          author: 'human:studio'
        })
      });
      const payload = await res.json();
      if (!res.ok) {
        this.onTrace('ppt.edit.err', payload);
        return;
      }
      this.onTrace('ppt.edit', {
        slideNumber: slide.slideNumber,
        shapeId: selectedShape.shapeId,
        warnings: payload.edit?.layoutWarnings?.length ?? 0
      });
      if (payload.track?.projection) this.render(payload.track.projection);
      await this.onMutated(payload);
    });

    this.container.querySelector('#btn-ppt-save-notes')?.addEventListener('click', async () => {
      const notesText = this.container.querySelector('#ppt-notes-editor')?.value ?? '';
      const res = await fetch('/api/ppt/edit', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          slideNumber: slide.slideNumber,
          notesText,
          author: 'human:studio'
        })
      });
      const payload = await res.json();
      if (!res.ok) {
        this.onTrace('ppt.notes.err', payload);
        return;
      }
      this.onTrace('ppt.notes', { slideNumber: slide.slideNumber });
      if (payload.track?.projection) this.render(payload.track.projection);
      await this.onMutated(payload);
    });

    this.container.querySelector('#btn-ppt-shape-front')?.addEventListener('click', async () => {
      if (!selectedShape) return;
      await this._callShapeApi({ slideNumber: slide.slideNumber, action: 'bring_to_front', shapeId: selectedShape.shapeId }, 'ppt.shape.front');
    });

    this.container.querySelector('#btn-ppt-shape-back')?.addEventListener('click', async () => {
      if (!selectedShape) return;
      await this._callShapeApi({ slideNumber: slide.slideNumber, action: 'send_to_back', shapeId: selectedShape.shapeId }, 'ppt.shape.back');
    });

    this.container.querySelector('#btn-ppt-shape-delete')?.addEventListener('click', async () => {
      if (!selectedShape) return;
      await this._callShapeApi({ slideNumber: slide.slideNumber, action: 'delete', shapeId: selectedShape.shapeId }, 'ppt.shape.delete');
    });

    this.container.querySelector('#btn-ppt-add-rect')?.addEventListener('click', async () => {
      await this._callShapeApi({
        slideNumber: slide.slideNumber,
        action: 'add',
        shapeKind: 'roundRect',
        text: 'New Card',
        fillColorHex: '#2563EB',
        textColorHex: '#FFFFFF',
        bBox: { x0: 0.62, y0: 0.62, x1: 0.88, y1: 0.82 }
      }, 'ppt.shape.add');
    });

    const imgInput = this.container.querySelector('#ppt-img-file-input');
    this.container.querySelector('#btn-ppt-insert-img')?.addEventListener('click', () => {
      imgInput?.click();
    });
    imgInput?.addEventListener('change', async () => {
      const file = imgInput.files?.[0];
      if (!file) return;
      const reader = new FileReader();
      reader.onload = async () => {
        const base64Data = String(reader.result ?? '');
        const res = await fetch('/api/ppt/media/upload', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId: this.workspaceId,
            branchId: this.branchId,
            documentId: this.documentId,
            slideNumber: slide.slideNumber,
            action: 'insert',
            base64Data,
            contentType: file.type,
            name: file.name,
            bBox: { x0: 0.55, y0: 0.25, x1: 0.90, y1: 0.65 },
            preserveAspectRatio: true,
            author: 'human:studio'
          })
        });
        const payload = await res.json();
        if (!res.ok) {
          this.onTrace('ppt.media.err', payload);
          return;
        }
        this.selectedShapeId = payload.result?.shapeId ?? null;
        this.onTrace('ppt.media.insert', { slideNumber: slide.slideNumber, shapeId: this.selectedShapeId });
        if (payload.track?.projection) this.render(payload.track.projection);
        await this.onMutated(payload);
      };
      reader.readAsDataURL(file);
      imgInput.value = '';
    });

    this.container.querySelector('#btn-ppt-clone')?.addEventListener('click', async () => {
      const res = await fetch('/api/ppt/slides', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          action: 'clone_slide',
          sourceSlideNumber: slide.slideNumber,
          author: 'human:studio'
        })
      });
      const payload = await res.json();
      if (res.ok && payload.track?.projection) {
        this.activeSlideNumber = payload.track.projection.slideCount;
        this.render(payload.track.projection);
        await this.onMutated(payload);
      }
    });

    this.container.querySelector('#btn-ppt-close-editor')?.addEventListener('click', () => {
      this.selectedShapeId = null;
      this.render(this.projection);
    });

    this.container.querySelector('#btn-ppt-audit')?.addEventListener('click', async () => {
      this.showAuditOverlay = !this.showAuditOverlay;
      this.render(this.projection);
      if (this.showAuditOverlay) {
        const qs = new URLSearchParams({ documentId: this.documentId });
        const res = await fetch(`/api/ppt/audit?${qs}`);
        if (res.ok) {
          const payload = await res.json();
          this.onTrace('ppt.audit', payload.audit ?? payload);
        }
      }
    });
  }
}
