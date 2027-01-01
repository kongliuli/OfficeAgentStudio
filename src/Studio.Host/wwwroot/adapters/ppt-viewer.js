// src/Studio.Host/wwwroot/adapters/ppt-viewer.js
import { t } from '../i18n.js?v=2.0.0';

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
  constructor({ container, workspaceId, branchId, documentId, onTrace, onMutated, onToast, onDeckUpdated }) {
    this.container = container;
    this.workspaceId = workspaceId;
    this.branchId = branchId;
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});
    this.onToast = onToast ?? (() => {});
    this.onDeckUpdated = onDeckUpdated ?? (() => {});

    this.projection = null;
    this.activeSlideNumber = 1;
    this.selectedShapeId = null;
    this.focusedShapeId = null;
    this.showAuditOverlay = false;
    this.masterBarOpen = false;
    this.notesHeightPx = 112;
    this.notesCollapsed = false;
    this._draggedSlideNum = null;
    this._presentOverlay = null;
    this._presentKeyHandler = null;
  }

  setDocument(documentId) {
    if (this.documentId !== documentId) {
      this.documentId = documentId;
      this.projection = null;
      this.activeSlideNumber = 1;
      this.selectedShapeId = null;
      this.focusedShapeId = null;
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
    if (shapeId) this.selectedShapeId = shapeId;
    if (!this.projection) {
      void this.load();
    } else {
      this.render(this.projection);
    }
  }

  computeLayoutDiagnostics() {
    const projection = this.projection;
    if (!projection || !Array.isArray(projection.slides)) {
      return { score: 100, issues: [] };
    }

    const issues = [];
    const themeColors = new Set(
      Object.values(projection.theme?.colorScheme ?? {})
        .map((c) => sanitizeHex6(c)?.toUpperCase())
        .filter(Boolean)
    );

    // 1. Server-side layout warnings (overflow / overlap)
    for (const w of (projection.layoutWarnings ?? [])) {
      const code = String(w.code ?? '').toLowerCase();
      const category = code.includes('overlap') ? 'overlap' : 'overflow';
      issues.push({
        id: `srv-${w.slideNumber}-${w.shapeId || 'slide'}-${issues.length}`,
        slideNumber: w.slideNumber,
        shapeId: w.shapeId || null,
        category,
        severity: w.severity || 'warn',
        message: w.message,
        canAutoFix: Boolean(w.shapeId) && (category === 'overflow' || category === 'overlap'),
        fixKind: category
      });
    }

    // 2. Client-side design hygiene checks (margin whitespace, hierarchy, alignment, color palette)
    for (const slide of projection.slides) {
      const shapes = slide.shapes ?? [];
      const textShapes = shapes.filter((s) => s.kind === 'textbox' && s.text);

      // Safe margin check
      for (const sh of shapes) {
        const b = sh.bBox ?? sh.bbox;
        if (!b) continue;
        if (b.x0 < 0.02 || b.y0 < 0.02 || b.x1 > 0.98 || b.y1 > 0.98) {
          issues.push({
            id: `margin-${slide.slideNumber}-${sh.shapeId}`,
            slideNumber: slide.slideNumber,
            shapeId: sh.shapeId,
            category: 'spacing',
            severity: 'warn',
            message: t('ppt.audit.issue.margin', { slide: slide.slideNumber, name: sh.name || sh.shapeId }),
            canAutoFix: true,
            fixKind: 'margin',
            bBox: b
          });
        }
      }

      // Font hierarchy check
      if (textShapes.length >= 2) {
        const sizes = textShapes.map((s) => Number(s.fontSizePt) || 14).sort((a, b) => b - a);
        if (sizes[0] - sizes[sizes.length - 1] < 4) {
          issues.push({
            id: `hier-${slide.slideNumber}`,
            slideNumber: slide.slideNumber,
            shapeId: textShapes[0].shapeId,
            category: 'hierarchy',
            severity: 'info',
            message: t('ppt.audit.issue.hierarchy', { slide: slide.slideNumber }),
            canAutoFix: true,
            fixKind: 'hierarchy',
            currentFontPt: sizes[0]
          });
        }
      }

      // Subtle left-edge misalignment check
      const leftEdges = shapes.map((s) => ({ shapeId: s.shapeId, b: s.bBox ?? s.bbox })).filter((x) => x.b);
      for (let i = 0; i < leftEdges.length; i++) {
        for (let j = i + 1; j < leftEdges.length; j++) {
          const diff = Math.abs(leftEdges[i].b.x0 - leftEdges[j].b.x0);
          if (diff > 0.004 && diff < 0.025) {
            issues.push({
              id: `align-${slide.slideNumber}-${leftEdges[j].shapeId}`,
              slideNumber: slide.slideNumber,
              shapeId: leftEdges[j].shapeId,
              category: 'alignment',
              severity: 'info',
              message: t('ppt.audit.issue.alignment', { slide: slide.slideNumber }),
              canAutoFix: true,
              fixKind: 'align',
              targetX0: leftEdges[i].b.x0,
              bBox: leftEdges[j].b
            });
            break;
          }
        }
      }

      // Fill color harmony check
      const distinctFills = new Set(
        shapes.map((s) => sanitizeHex6(s.fillColorHex ?? s.fillHex)?.toUpperCase()).filter(Boolean)
      );
      if (distinctFills.size > 4) {
        issues.push({
          id: `palette-${slide.slideNumber}`,
          slideNumber: slide.slideNumber,
          shapeId: null,
          category: 'color',
          severity: 'info',
          message: t('ppt.audit.issue.palette', { slide: slide.slideNumber, count: distinctFills.size }),
          canAutoFix: themeColors.size > 0 && shapes.some((s) => sanitizeHex6(s.fillColorHex ?? s.fillHex)),
          fixKind: 'palette'
        });
      }
    }

    const penalty = issues.reduce((acc, it) => acc + (it.severity === 'error' ? 14 : it.severity === 'warn' ? 8 : 4), 0);
    const score = Math.max(35, Math.min(100, 100 - penalty));
    return { score, issues };
  }

  async applyQuickFix(issue) {
    if (!issue || !this.projection) return false;
    const slide = this.projection.slides?.find((s) => s.slideNumber === issue.slideNumber);
    if (!slide) return false;

    if (issue.fixKind === 'margin' && issue.shapeId && issue.bBox) {
      const b = issue.bBox;
      const w = Math.min(0.92, Math.max(0.06, b.x1 - b.x0));
      const h = Math.min(0.92, Math.max(0.06, b.y1 - b.y0));
      const nx0 = Math.max(0.04, Math.min(0.96 - w, b.x0));
      const ny0 = Math.max(0.04, Math.min(0.96 - h, b.y0));
      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'move_resize',
        shapeId: issue.shapeId,
        bBox: { x0: Number(nx0.toFixed(4)), y0: Number(ny0.toFixed(4)), x1: Number((nx0 + w).toFixed(4)), y1: Number((ny0 + h).toFixed(4)) }
      }, 'ppt.audit.fix.margin');
      return Boolean(res);
    }

    if (issue.fixKind === 'align' && issue.shapeId && issue.bBox && Number.isFinite(issue.targetX0)) {
      const b = issue.bBox;
      const w = Math.max(0.05, b.x1 - b.x0);
      const nx0 = Math.max(0.04, Math.min(0.96 - w, issue.targetX0));
      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'move_resize',
        shapeId: issue.shapeId,
        bBox: { x0: Number(nx0.toFixed(4)), y0: b.y0, x1: Number((nx0 + w).toFixed(4)), y1: b.y1 }
      }, 'ppt.audit.fix.align');
      return Boolean(res);
    }

    if ((issue.fixKind === 'overflow' || issue.fixKind === 'hierarchy') && issue.shapeId) {
      const sh = (slide.shapes ?? []).find((s) => s.shapeId === issue.shapeId);
      if (!sh) return false;
      const nextFont = issue.fixKind === 'overflow'
        ? Math.max(11, Math.round((sh.fontSizePt || 16) * 0.85))
        : Math.min(36, Math.round((sh.fontSizePt || 18) + 8));
      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'style',
        shapeId: issue.shapeId,
        fontSizePt: nextFont,
        bold: issue.fixKind === 'hierarchy' ? true : sh.bold
      }, `ppt.audit.fix.${issue.fixKind}`);
      return Boolean(res);
    }

    if (issue.fixKind === 'overlap' && issue.shapeId) {
      const sh = (slide.shapes ?? []).find((s) => s.shapeId === issue.shapeId);
      const b = sh?.bBox ?? sh?.bbox;
      if (!b) return false;
      const w = Math.max(0.08, (b.x1 - b.x0) * 0.9);
      const h = Math.max(0.08, (b.y1 - b.y0) * 0.9);
      const ny0 = Math.min(0.94 - h, b.y0 + 0.05);
      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'move_resize',
        shapeId: issue.shapeId,
        bBox: { x0: b.x0, y0: Number(ny0.toFixed(4)), x1: Number((b.x0 + w).toFixed(4)), y1: Number((ny0 + h).toFixed(4)) }
      }, 'ppt.audit.fix.overlap');
      return Boolean(res);
    }

    return false;
  }

  _buildStageShapesHtml(slide, slideWidthPt, warnCountsByShape, interactive = true) {
    return (slide.shapes ?? []).map((sh) => {
      const b = sh.bBox ?? sh.bbox ?? { x0: 0, y0: 0, x1: 0.2, y1: 0.1 };
      const widthPct = Math.max(0.5, (b.x1 - b.x0) * 100);
      const heightPct = Math.max(0.5, (b.y1 - b.y0) * 100);
      const fillHex = sanitizeHex6(sh.fillColorHex ?? sh.fillHex);
      const borderHex = sanitizeHex6(sh.borderColorHex);
      const borderWidthPx = borderHex ? Math.max(1, Math.min(8, Number(sh.borderWidthPt) || 1.2)) : 0;
      const isSelected = interactive && sh.shapeId === this.selectedShapeId;
      const isTransparentText = sh.kind === 'textbox' && !fillHex && !borderHex && !sh.imagePath && Boolean(sh.text);
      const warnCount = warnCountsByShape?.get(sh.shapeId) ?? 0;

      const cls = [
        'ppt-shape',
        sh.kind === 'picture' ? 'ppt-shape-pic' : '',
        sh.isRoundedRect ? 'ppt-shape-rounded' : '',
        isTransparentText ? 'ppt-shape-textflow' : '',
        isSelected ? 'selected' : '',
        interactive && sh.shapeId === this.focusedShapeId ? 'focused' : '',
        interactive && this.showAuditOverlay && warnCount > 0 ? 'has-warning' : ''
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

      const warnBadge = interactive && warnCount > 0 && (this.showAuditOverlay || isSelected)
        ? `<span class="ppt-shape-warn-badge">⚠ ${warnCount}</span>`
        : '';
      const resizeHandle = isSelected
        ? `<div class="ppt-resize-handle" data-resize-shape-id="${escapeHtml(sh.shapeId)}" title="Resize"></div>`
        : '';

      return `
        <div class="${cls}" style="${style}" data-shape-id="${escapeHtml(sh.shapeId)}" title="${escapeHtml(sh.name)}">
          ${interactive ? `<span class="ppt-shape-tag">${escapeHtml(sh.shapeId)}</span>` : ''}
          ${warnBadge}
          ${inner}
          ${resizeHandle}
        </div>
      `;
    }).join('');
  }

  _buildStageBgStyle(slide) {
    const parts = [];
    const bgHex = sanitizeHex6(slide.backgroundColorHex);
    if (bgHex) parts.push(`background-color:${bgHex};`);
    if (slide.backgroundImagePath) {
      const bgUrl = `/api/ppt/media?documentId=${encodeURIComponent(this.documentId)}&part=${encodeURIComponent(slide.backgroundImagePath)}`;
      parts.push(`background-image:url('${bgUrl}');background-size:100% 100%;background-repeat:no-repeat;`);
    }
    return parts.join('');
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
    const slideWidthPt = projection.slideWidthPt || 960;

    const warnCountsByShape = new Map();
    for (const w of (slide.layoutWarnings ?? [])) {
      if (w.shapeId) warnCountsByShape.set(w.shapeId, (warnCountsByShape.get(w.shapeId) ?? 0) + 1);
    }

    const selectedShape = (slide.shapes ?? []).find((s) => s.shapeId === this.selectedShapeId) ?? null;

    const themeColors = projection.theme?.colorScheme ?? {
      dk1: '#1E293B', accent1: '#2563EB', accent2: '#059669', accent3: '#D97706', accent4: '#7C3AED'
    };
    const paletteEntries = ['dk1', 'accent1', 'accent2', 'accent3', 'accent4', 'accent5']
      .map((k) => [k, sanitizeHex6(themeColors[k])])
      .filter(([, hex]) => Boolean(hex));

    const thumbsHtml = slides.map((s, idx) => {
      const isAct = s.slideNumber === this.activeSlideNumber ? ' active' : '';
      const wCount = s.layoutWarnings?.length ?? 0;
      const miniBg = sanitizeHex6(s.backgroundColorHex) || '#ffffff';
      const miniBlocks = (s.shapes ?? []).slice(0, 8).map((sh) => {
        const b = sh.bBox ?? sh.bbox;
        if (!b) return '';
        const fill = sanitizeHex6(sh.fillColorHex ?? sh.fillHex) || 'rgba(148,163,184,0.32)';
        return `<span class="ppt-mini-shape" style="left:${(b.x0 * 100).toFixed(1)}%;top:${(b.y0 * 100).toFixed(1)}%;width:${Math.max(4, (b.x1 - b.x0) * 100).toFixed(1)}%;height:${Math.max(4, (b.y1 - b.y0) * 100).toFixed(1)}%;background:${fill};"></span>`;
      }).join('');

      return `
        <div class="ppt-thumb-card${isAct}" data-slide-num="${s.slideNumber}" draggable="true">
          <div class="ppt-thumb-head">
            <span class="ppt-thumb-idx">#${s.slideNumber}</span>
            ${wCount > 0 ? `<span class="ppt-thumb-warn">⚠ ${wCount}</span>` : ''}
            <div class="ppt-thumb-ops">
              <button type="button" class="ppt-thumb-op" data-slide-op="up" data-op-slide="${s.slideNumber}" title="${escapeHtml(t('ppt.rail.moveUp'))}"${idx === 0 ? ' disabled' : ''}>↑</button>
              <button type="button" class="ppt-thumb-op" data-slide-op="down" data-op-slide="${s.slideNumber}" title="${escapeHtml(t('ppt.rail.moveDown'))}"${idx === slides.length - 1 ? ' disabled' : ''}>↓</button>
              <button type="button" class="ppt-thumb-op" data-slide-op="clone" data-op-slide="${s.slideNumber}" title="${escapeHtml(t('ppt.rail.clone'))}">⧉</button>
              <button type="button" class="ppt-thumb-op danger" data-slide-op="delete" data-op-slide="${s.slideNumber}" title="${escapeHtml(t('ppt.rail.delete'))}"${slides.length <= 1 ? ' disabled' : ''}>×</button>
            </div>
          </div>
          <div class="ppt-mini-canvas" style="background:${miniBg};">
            ${miniBlocks}
          </div>
          <div class="ppt-thumb-title">${escapeHtml(s.title || `Slide ${s.slideNumber}`)}</div>
        </div>
      `;
    }).join('');

    const masterBarHtml = this.masterBarOpen
      ? `
        <div class="ppt-master-bar">
          <div class="ppt-master-item">
            <span class="ppt-master-label">${escapeHtml(t('ppt.master.layout'))}</span>
            <strong>${escapeHtml(slide.layoutName || 'Title & Content')}</strong>
          </div>
          <div class="ppt-master-item">
            <span class="ppt-master-label">${escapeHtml(t('ppt.master.fonts'))}</span>
            <span>${escapeHtml(projection.theme?.majorFont || 'Segoe UI')} / ${escapeHtml(projection.theme?.minorFont || 'Calibri')}</span>
          </div>
          <div class="ppt-master-item">
            <span class="ppt-master-label">${escapeHtml(t('ppt.master.palette'))}</span>
            <span class="ppt-master-swatches">
              ${paletteEntries.map(([k, hex]) => `<button type="button" class="ppt-master-swatch" data-master-color="${hex}" title="${k}: ${hex}" style="background:${hex};"></button>`).join('')}
            </span>
          </div>
          <button type="button" class="soft-btn" id="btn-ppt-new-from-layout">${escapeHtml(t('ppt.master.newFromLayout'))}</button>
        </div>
      `
      : '';

    const selectedFill = sanitizeHex6(selectedShape?.fillColorHex ?? selectedShape?.fillHex) || '#2563EB';
    const selectedTextCol = sanitizeHex6(selectedShape?.textColorHex) || '#0F172A';
    const selectedFontSize = Math.round(Number(selectedShape?.fontSizePt) || 18);
    const selectedAlign = sanitizeAlign(selectedShape?.textAlign);

    const shapeInspectorHtml = selectedShape
      ? `
        <div class="ppt-prop-bar">
          <div class="ppt-prop-row">
            <strong class="ppt-prop-title">${escapeHtml(selectedShape.name || selectedShape.shapeId)}</strong>
            <label class="ppt-prop-field"><span>${escapeHtml(t('ppt.prop.fill'))}</span><input type="color" id="ppt-prop-fill" value="${selectedFill}" /></label>
            <label class="ppt-prop-field"><span>${escapeHtml(t('ppt.prop.textColor'))}</span><input type="color" id="ppt-prop-text-color" value="${selectedTextCol}" /></label>
            <label class="ppt-prop-field"><span>${escapeHtml(t('ppt.prop.fontSize'))}</span><input type="number" id="ppt-prop-fontsize" class="ppt-num-input" min="8" max="96" value="${selectedFontSize}" /></label>
            <button type="button" id="btn-ppt-prop-bold" class="btn-pdf${selectedShape.bold ? ' active' : ''}" data-bold="${selectedShape.bold ? '1' : '0'}">${escapeHtml(t('ppt.prop.bold'))}</button>
            <select id="ppt-prop-align" class="soft-select">
              <option value="left"${selectedAlign === 'left' ? ' selected' : ''}>${escapeHtml(t('ppt.prop.alignLeft'))}</option>
              <option value="center"${selectedAlign === 'center' ? ' selected' : ''}>${escapeHtml(t('ppt.prop.alignCenter'))}</option>
              <option value="right"${selectedAlign === 'right' ? ' selected' : ''}>${escapeHtml(t('ppt.prop.alignRight'))}</option>
            </select>
            <button type="button" id="btn-ppt-apply-style" class="btn-pdf">${escapeHtml(t('ppt.prop.applyStyle'))}</button>
            <button type="button" id="btn-ppt-shape-front" class="btn-pdf">${escapeHtml(tr('ppt.bringFront', null, '置顶'))}</button>
            <button type="button" id="btn-ppt-shape-back" class="btn-pdf">${escapeHtml(tr('ppt.sendBack', null, '置底'))}</button>
            <button type="button" id="btn-ppt-shape-delete" class="btn-rev-reject">${escapeHtml(tr('ppt.deleteShape', null, '删除'))}</button>
            <button type="button" id="btn-ppt-close-editor" class="icon-close" title="${escapeHtml(t('common.close'))}">✕</button>
          </div>
          ${selectedShape.kind === 'textbox' ? `
            <div class="ppt-prop-text-row">
              <textarea id="ppt-shape-editor" class="ppt-textarea" rows="2" placeholder="${escapeHtml(t('ppt.prop.textPh'))}">${escapeHtml(selectedShape.text)}</textarea>
              <button type="button" id="btn-ppt-save-shape" class="btn-rev-accept">${escapeHtml(t('ppt.saveChanges'))}</button>
            </div>
          ` : ''}
        </div>
      `
      : '';

    const shapesHtml = this._buildStageShapesHtml(slide, slideWidthPt, warnCountsByShape, true);
    const stageBgStyle = this._buildStageBgStyle(slide);

    this.container.innerHTML = `
      <div class="ppt-shell">
        <div class="ppt-toolbar">
          <div class="ppt-toolbar-left">
            <strong>${escapeHtml(t('ppt.pageCounter', { cur: slide.slideNumber, total: slides.length }))}</strong>
            <span class="pdf-muted">${escapeHtml(t('ppt.aspectRatio', { ratio: projection.aspectRatio || '16:9' }))}</span>
          </div>
          <div class="ppt-toolbar-actions">
            <button id="btn-ppt-master" class="btn-pdf${this.masterBarOpen ? ' active' : ''}" type="button" title="${escapeHtml(t('ppt.tool.masterTitle'))}">${escapeHtml(t('ppt.tool.master'))}</button>
            <span class="ppt-bar-sep"></span>
            <button id="btn-ppt-add-text" class="btn-pdf" type="button">${escapeHtml(t('ppt.tool.addText'))}</button>
            <button id="btn-ppt-add-rect" class="btn-pdf" type="button">${escapeHtml(t('ppt.tool.addShape'))}</button>
            <button id="btn-ppt-insert-img" class="btn-pdf" type="button">${escapeHtml(t('ppt.tool.addImage'))}</button>
            <button id="btn-ppt-add-table" class="btn-pdf" type="button">${escapeHtml(t('ppt.tool.addTable'))}</button>
            <button id="btn-ppt-add-chart" class="btn-pdf" type="button">${escapeHtml(t('ppt.tool.addChart'))}</button>
            <input id="ppt-img-file-input" class="ppt-file-input-hidden" type="file" accept="image/png,image/jpeg,image/gif,image/webp" />
          </div>
        </div>

        ${masterBarHtml}

        <div class="ppt-workbench-grid">
          <aside class="ppt-rail">
            <div class="ppt-rail-header">
              <span class="ppt-rail-title">${escapeHtml(t('ppt.rail.title'))} (${slides.length})</span>
              <button id="btn-ppt-new-slide" class="btn-pdf" type="button">${escapeHtml(t('ppt.rail.newSlide'))}</button>
            </div>
            <div class="ppt-rail-list" id="ppt-thumbs-list">${thumbsHtml}</div>
          </aside>

          <section class="ppt-main-column">
            ${shapeInspectorHtml}

            <div class="ppt-stage-viewport">
              <div class="ppt-slide-stage" id="ppt-slide-stage" style="aspect-ratio:${ratio.toFixed(4)};${stageBgStyle}">
                ${shapesHtml}
              </div>
            </div>

            <div id="ppt-notes-resizer" class="ppt-notes-resizer" title="${escapeHtml(t('ppt.notesResizeTitle'))}">
              <span class="ppt-notes-grip"></span>
            </div>

            <div class="ppt-notes-dock${this.notesCollapsed ? ' collapsed' : ''}" id="ppt-notes-dock" style="height:${this.notesCollapsed ? 36 : this.notesHeightPx}px;">
              <div class="ppt-notes-dock-head">
                <div class="ppt-notes-dock-left">
                  <button type="button" id="btn-ppt-toggle-notes" class="ppt-notes-chevron" title="${escapeHtml(t('ppt.notesToggle'))}">${this.notesCollapsed ? '▸' : '▾'}</button>
                  <strong>${escapeHtml(t('ppt.notesTitle'))}</strong>
                  <span id="ppt-notes-dirty" class="ppt-notes-dirty" hidden>${escapeHtml(t('ppt.notesUnsaved'))}</span>
                </div>
                <button id="btn-ppt-save-notes" class="btn-pdf" type="button">${escapeHtml(tr('ppt.saveNotes', null, '保存备注'))}</button>
              </div>
              <textarea id="ppt-notes-editor" class="ppt-notes-editor" placeholder="${escapeHtml(t('ppt.notesEmpty'))}"${this.notesCollapsed ? ' hidden' : ''}>${escapeHtml(slide.notes || '')}</textarea>
            </div>
          </section>
        </div>
      </div>
    `;

    this.bindEvents(slide, selectedShape, slides);
    this.onDeckUpdated(projection);
  }

  openPresentationMode() {
    if (!this.projection?.slides?.length) return;
    this.closePresentationMode();

    const slides = this.projection.slides;
    let curIdx = Math.max(0, Math.min(slides.length - 1, this.activeSlideNumber - 1));
    let showNotes = false;

    const overlay = document.createElement('div');
    overlay.className = 'ppt-present-overlay';
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-modal', 'true');

    const renderSlide = () => {
      const s = slides[curIdx];
      const ratio = (this.projection.slideWidthPt || 960) / Math.max(1, this.projection.slideHeightPt || 540);
      const slideWidthPt = this.projection.slideWidthPt || 960;
      const bgStyle = this._buildStageBgStyle(s);
      const shapesHtml = this._buildStageShapesHtml(s, slideWidthPt, null, false);

      overlay.innerHTML = `
        <div class="ppt-present-stage-wrap">
          <div class="ppt-slide-stage ppt-present-stage" style="aspect-ratio:${ratio.toFixed(4)};${bgStyle}">
            ${shapesHtml}
          </div>
        </div>
        ${showNotes ? `<div class="ppt-present-notes">${escapeHtml(s.notes || t('ppt.notesEmpty'))}</div>` : ''}
        <div class="ppt-present-bar">
          <button type="button" class="ppt-present-btn" data-pres="prev"${curIdx === 0 ? ' disabled' : ''}>‹</button>
          <span class="ppt-present-counter">${curIdx + 1} / ${slides.length}</span>
          <button type="button" class="ppt-present-btn" data-pres="next"${curIdx === slides.length - 1 ? ' disabled' : ''}>›</button>
          <button type="button" class="ppt-present-btn${showNotes ? ' active' : ''}" data-pres="notes">${escapeHtml(t('ppt.presentNotes'))}</button>
          <button type="button" class="ppt-present-btn exit" data-pres="exit">${escapeHtml(t('ppt.presentExit'))}</button>
        </div>
      `;

      overlay.querySelector('[data-pres="prev"]')?.addEventListener('click', () => {
        if (curIdx > 0) { curIdx--; renderSlide(); }
      });
      overlay.querySelector('[data-pres="next"]')?.addEventListener('click', () => {
        if (curIdx < slides.length - 1) { curIdx++; renderSlide(); }
      });
      overlay.querySelector('[data-pres="notes"]')?.addEventListener('click', () => {
        showNotes = !showNotes;
        renderSlide();
      });
      overlay.querySelector('[data-pres="exit"]')?.addEventListener('click', () => this.closePresentationMode());
    };

    this._presentKeyHandler = (e) => {
      if (e.key === 'Escape') {
        this.closePresentationMode();
      } else if (e.key === 'ArrowRight' || e.key === 'PageDown' || e.key === ' ') {
        if (curIdx < slides.length - 1) { curIdx++; renderSlide(); }
      } else if (e.key === 'ArrowLeft' || e.key === 'PageUp') {
        if (curIdx > 0) { curIdx--; renderSlide(); }
      }
    };

    document.addEventListener('keydown', this._presentKeyHandler);
    document.body.appendChild(overlay);
    this._presentOverlay = overlay;
    renderSlide();
  }

  closePresentationMode() {
    if (this._presentKeyHandler) {
      document.removeEventListener('keydown', this._presentKeyHandler);
      this._presentKeyHandler = null;
    }
    if (this._presentOverlay) {
      this._presentOverlay.remove();
      this._presentOverlay = null;
    }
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
      this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
      return null;
    }
    this.onTrace(traceKey, { action: body.action, shapeId: payload.result?.targetShapeId ?? body.shapeId });
    if (payload.result?.targetShapeId && (body.action === 'add' || body.action === 'move_resize' || body.action === 'style')) {
      this.selectedShapeId = payload.result.targetShapeId;
    } else if (body.action === 'delete') {
      this.selectedShapeId = null;
    }
    if (payload.track?.projection) this.render(payload.track.projection);
    await this.onMutated(payload);
    return payload;
  }

  async _createNewSlide(layoutName = null) {
    const res = await fetch('/api/ppt/create-slide', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        layoutName,
        title: `Slide ${(this.projection?.slides?.length ?? 0) + 1}`,
        body: t('ppt.defaultTextboxText'),
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
      return;
    }
    if (payload.track?.projection) {
      this.activeSlideNumber = payload.result?.slideNumber ?? payload.track.projection.slideCount;
      this.selectedShapeId = null;
      this.render(payload.track.projection);
      this.onToast(t('wb.toast.saved'), 'success');
      await this.onMutated(payload);
    }
  }

  async _manageSlide(body) {
    const res = await fetch('/api/ppt/slides', {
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
      this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
      return null;
    }
    if (payload.track?.projection) {
      if (body.action === 'clone_slide') {
        this.activeSlideNumber = payload.track.projection.slideCount;
      } else if (body.action === 'delete_slide') {
        this.activeSlideNumber = Math.max(1, Math.min(this.activeSlideNumber, payload.track.projection.slideCount));
      }
      this.selectedShapeId = null;
      this.render(payload.track.projection);
      await this.onMutated(payload);
    }
    return payload;
  }

  bindEvents(slide, selectedShape, slides) {
    const stageEl = this.container.querySelector('#ppt-slide-stage');

    // Slide rail selection, quick ops, and drag-and-drop reorder
    this.container.querySelectorAll('.ppt-thumb-card').forEach((card) => {
      const slideNum = Number(card.getAttribute('data-slide-num')) || 1;
      card.addEventListener('click', (e) => {
        if (e.target.closest('button')) return;
        this.activeSlideNumber = slideNum;
        this.selectedShapeId = null;
        this.render(this.projection);
      });

      card.addEventListener('dragstart', (e) => {
        this._draggedSlideNum = slideNum;
        card.classList.add('is-dragging');
        if (e.dataTransfer) {
          e.dataTransfer.effectAllowed = 'move';
          e.dataTransfer.setData('text/plain', String(slideNum));
        }
      });
      card.addEventListener('dragend', () => {
        this._draggedSlideNum = null;
        card.classList.remove('is-dragging');
        this.container.querySelectorAll('.ppt-thumb-card.drag-over').forEach((el) => el.classList.remove('drag-over'));
      });
      card.addEventListener('dragover', (e) => {
        if (this._draggedSlideNum && this._draggedSlideNum !== slideNum) {
          e.preventDefault();
          card.classList.add('drag-over');
        }
      });
      card.addEventListener('dragleave', () => card.classList.remove('drag-over'));
      card.addEventListener('drop', async (e) => {
        e.preventDefault();
        card.classList.remove('drag-over');
        const from = this._draggedSlideNum;
        if (!from || from === slideNum) return;
        const order = slides.map((s) => s.slideNumber);
        const fromIdx = order.indexOf(from);
        const toIdx = order.indexOf(slideNum);
        if (fromIdx < 0 || toIdx < 0) return;
        order.splice(fromIdx, 1);
        order.splice(toIdx, 0, from);
        this.activeSlideNumber = toIdx + 1;
        await this._manageSlide({ action: 'reorder_slides', slideOrder: order });
      });
    });

    this.container.querySelectorAll('[data-slide-op]').forEach((btn) => {
      btn.addEventListener('click', async (e) => {
        e.stopPropagation();
        const op = btn.getAttribute('data-slide-op');
        const num = Number(btn.getAttribute('data-op-slide')) || 1;
        if (op === 'clone') {
          await this._manageSlide({ action: 'clone_slide', sourceSlideNumber: num });
        } else if (op === 'delete') {
          if (slides.length <= 1) {
            this.onToast(t('ppt.rail.minOneSlide'), 'warn');
            return;
          }
          if (!window.confirm(t('ppt.rail.confirmDelete', { n: num }))) return;
          await this._manageSlide({ action: 'delete_slide', deleteSlideNumber: num });
        } else if (op === 'up' || op === 'down') {
          const order = slides.map((s) => s.slideNumber);
          const idx = order.indexOf(num);
          const swapIdx = op === 'up' ? idx - 1 : idx + 1;
          if (idx < 0 || swapIdx < 0 || swapIdx >= order.length) return;
          [order[idx], order[swapIdx]] = [order[swapIdx], order[idx]];
          this.activeSlideNumber = swapIdx + 1;
          await this._manageSlide({ action: 'reorder_slides', slideOrder: order });
        }
      });
    });

    this.container.querySelector('#btn-ppt-new-slide')?.addEventListener('click', () => void this._createNewSlide(slide.layoutName || null));
    this.container.querySelector('#btn-ppt-new-from-layout')?.addEventListener('click', () => void this._createNewSlide(slide.layoutName || null));

    this.container.querySelector('#btn-ppt-master')?.addEventListener('click', () => {
      this.masterBarOpen = !this.masterBarOpen;
      this.render(this.projection);
    });

    this.container.querySelectorAll('[data-master-color]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const hex = btn.getAttribute('data-master-color');
        if (!hex || !selectedShape) return;
        await this._callShapeApi({
          slideNumber: slide.slideNumber,
          action: 'style',
          shapeId: selectedShape.shapeId,
          fillColorHex: hex
        }, 'ppt.master.color');
      });
    });

    // Click empty stage area to deselect shape
    stageEl?.addEventListener('pointerdown', (ev) => {
      if (ev.target === stageEl && this.selectedShapeId) {
        this.selectedShapeId = null;
        this.render(this.projection);
      }
    });

    // Shape selection, drag-move, and corner resize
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

    // Shape text & style editing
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
        this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
        return;
      }
      this.onTrace('ppt.edit', { slideNumber: slide.slideNumber, shapeId: selectedShape.shapeId });
      if (payload.track?.projection) this.render(payload.track.projection);
      this.onToast(t('wb.toast.saved'), 'success');
      await this.onMutated(payload);
    });

    const boldBtn = this.container.querySelector('#btn-ppt-prop-bold');
    boldBtn?.addEventListener('click', () => {
      const next = boldBtn.getAttribute('data-bold') !== '1';
      boldBtn.setAttribute('data-bold', next ? '1' : '0');
      boldBtn.classList.toggle('active', next);
    });

    this.container.querySelector('#btn-ppt-apply-style')?.addEventListener('click', async () => {
      if (!selectedShape) return;
      const fillColorHex = this.container.querySelector('#ppt-prop-fill')?.value;
      const textColorHex = this.container.querySelector('#ppt-prop-text-color')?.value;
      const fontSizePt = Number(this.container.querySelector('#ppt-prop-fontsize')?.value) || undefined;
      const bold = boldBtn?.getAttribute('data-bold') === '1';
      const align = this.container.querySelector('#ppt-prop-align')?.value || 'left';
      const ok = await this._callShapeApi({
        slideNumber: slide.slideNumber,
        action: 'style',
        shapeId: selectedShape.shapeId,
        fillColorHex,
        textColorHex,
        fontSizePt,
        bold,
        align
      }, 'ppt.shape.style');
      if (ok) this.onToast(t('wb.toast.saved'), 'success');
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

    this.container.querySelector('#btn-ppt-close-editor')?.addEventListener('click', () => {
      this.selectedShapeId = null;
      this.render(this.projection);
    });

    // Element creation tools
    this.container.querySelector('#btn-ppt-add-text')?.addEventListener('click', async () => {
      await this._callShapeApi({
        slideNumber: slide.slideNumber,
        action: 'add',
        shapeKind: 'textbox',
        text: t('ppt.defaultTextboxText'),
        textColorHex: '#0F172A',
        fontSizePt: 18,
        bBox: { x0: 0.12, y0: 0.64, x1: 0.56, y1: 0.78 }
      }, 'ppt.shape.add_text');
    });

    this.container.querySelector('#btn-ppt-add-rect')?.addEventListener('click', async () => {
      await this._callShapeApi({
        slideNumber: slide.slideNumber,
        action: 'add',
        shapeKind: 'roundRect',
        text: t('ppt.defaultCardText'),
        fillColorHex: '#2563EB',
        textColorHex: '#FFFFFF',
        fontSizePt: 16,
        bBox: { x0: 0.62, y0: 0.62, x1: 0.88, y1: 0.82 }
      }, 'ppt.shape.add');
    });

    this.container.querySelector('#btn-ppt-add-table')?.addEventListener('click', async () => {
      const res = await fetch('/api/ppt/tables-charts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          slideNumber: slide.slideNumber,
          action: 'create_table',
          headers: ['Metric', 'Q3', 'Q4'],
          rows: [['Revenue', '120M', '156M'], ['Margin', '24%', '28%']],
          headerFillHex: '#1E3A8A',
          bBox: { x0: 0.10, y0: 0.48, x1: 0.52, y1: 0.82 },
          author: 'human:studio'
        })
      });
      const payload = await res.json();
      if (res.ok && payload.track?.projection) {
        this.render(payload.track.projection);
        this.onToast(t('wb.toast.saved'), 'success');
        await this.onMutated(payload);
      }
    });

    this.container.querySelector('#btn-ppt-add-chart')?.addEventListener('click', async () => {
      const res = await fetch('/api/ppt/tables-charts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          slideNumber: slide.slideNumber,
          action: 'create_chart',
          chartType: 'column',
          chartTitle: 'Quarterly Growth',
          categories: ['Q1', 'Q2', 'Q3', 'Q4'],
          series: [{ name: 'Actual', values: [42, 58, 74, 96], colorHex: '#2563EB' }],
          bBox: { x0: 0.54, y0: 0.42, x1: 0.92, y1: 0.84 },
          author: 'human:studio'
        })
      });
      const payload = await res.json();
      if (res.ok && payload.track?.projection) {
        this.render(payload.track.projection);
        this.onToast(t('wb.toast.saved'), 'success');
        await this.onMutated(payload);
      }
    });

    const imgInput = this.container.querySelector('#ppt-img-file-input');
    this.container.querySelector('#btn-ppt-insert-img')?.addEventListener('click', () => imgInput?.click());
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
          this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
          return;
        }
        this.selectedShapeId = payload.result?.shapeId ?? null;
        if (payload.track?.projection) this.render(payload.track.projection);
        await this.onMutated(payload);
      };
      reader.readAsDataURL(file);
      imgInput.value = '';
    });

    // Bottom Resizable Speaker Notes
    const notesEditor = this.container.querySelector('#ppt-notes-editor');
    const notesDirty = this.container.querySelector('#ppt-notes-dirty');
    const notesDock = this.container.querySelector('#ppt-notes-dock');
    const notesResizer = this.container.querySelector('#ppt-notes-resizer');

    notesEditor?.addEventListener('input', () => {
      if (notesDirty) notesDirty.hidden = false;
    });

    this.container.querySelector('#btn-ppt-toggle-notes')?.addEventListener('click', () => {
      this.notesCollapsed = !this.notesCollapsed;
      this.render(this.projection);
    });

    notesResizer?.addEventListener('mousedown', (e) => {
      e.preventDefault();
      if (this.notesCollapsed) {
        this.notesCollapsed = false;
        notesDock?.classList.remove('collapsed');
        if (notesEditor) notesEditor.hidden = false;
      }
      const startY = e.clientY;
      const startH = notesDock ? notesDock.getBoundingClientRect().height : this.notesHeightPx;
      notesResizer.classList.add('dragging');

      const onMove = (ev) => {
        const delta = startY - ev.clientY;
        const nextH = Math.max(72, Math.min(320, Math.round(startH + delta)));
        this.notesHeightPx = nextH;
        if (notesDock) notesDock.style.height = `${nextH}px`;
      };
      const onUp = () => {
        notesResizer.classList.remove('dragging');
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
      };
      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
    });

    this.container.querySelector('#btn-ppt-save-notes')?.addEventListener('click', async () => {
      const notesText = notesEditor?.value ?? '';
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
        this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
        return;
      }
      this.onTrace('ppt.notes', { slideNumber: slide.slideNumber });
      if (payload.track?.projection) this.render(payload.track.projection);
      this.onToast(t('ppt.notesSaved'), 'success');
      await this.onMutated(payload);
    });
  }
}
