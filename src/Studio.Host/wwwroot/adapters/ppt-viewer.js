// src/Studio.Host/wwwroot/adapters/ppt-viewer.js
import { t } from '../i18n.js?v=2.1.1';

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

const DEFAULT_MASTER_LAYOUTS = ['Title & Content', 'Title Slide', 'Two Content', 'Section Header', 'Blank'];

const MASTER_FONT_PRESETS = [
  { id: 'Segoe UI / Calibri', major: 'Segoe UI', minor: 'Calibri', css: "'Segoe UI', 'Calibri', system-ui, sans-serif" },
  { id: 'Microsoft YaHei / PingFang SC', major: 'Microsoft YaHei', minor: 'PingFang SC', css: "'Microsoft YaHei', 'PingFang SC', system-ui, sans-serif" },
  { id: 'Inter / Source Sans 3', major: 'Inter', minor: 'Source Sans 3', css: "'Inter', 'Source Sans 3', system-ui, sans-serif" },
  { id: 'Georgia / Arial', major: 'Georgia', minor: 'Arial', css: "'Georgia', 'Arial', serif" },
  { id: 'Noto Sans SC / Roboto', major: 'Noto Sans SC', minor: 'Roboto', css: "'Noto Sans SC', 'Roboto', sans-serif" }
];

const MASTER_PALETTE_PRESETS = {
  'executive-blue': {
    labelKey: 'ppt.theme.preset.executive-blue',
    majorFont: 'Microsoft YaHei',
    minorFont: 'Calibri',
    colors: { dk1: '#0F172A', lt1: '#FFFFFF', accent1: '#2563EB', accent2: '#0EA5E9', accent3: '#1E40AF', accent4: '#475569', accent5: '#38BDF8' }
  },
  'tech-cyber': {
    labelKey: 'ppt.theme.preset.tech-cyber',
    majorFont: 'Inter',
    minorFont: 'Noto Sans SC',
    colors: { dk1: '#0F172A', lt1: '#F8FAFC', accent1: '#4F46E5', accent2: '#06B6D4', accent3: '#7C3AED', accent4: '#0EA5E9', accent5: '#6366F1' }
  },
  'emerald-finance': {
    labelKey: 'ppt.theme.preset.emerald-finance',
    majorFont: 'Segoe UI',
    minorFont: 'Calibri',
    colors: { dk1: '#064E3B', lt1: '#FFFFFF', accent1: '#059669', accent2: '#10B981', accent3: '#0D9488', accent4: '#334155', accent5: '#34D399' }
  },
  'academic-serif': {
    labelKey: 'ppt.theme.preset.academic-serif',
    majorFont: 'Georgia',
    minorFont: 'Source Sans 3',
    colors: { dk1: '#1C1917', lt1: '#FDFBF7', accent1: '#7F1D1D', accent2: '#1E3A8A', accent3: '#B45309', accent4: '#57534E', accent5: '#991B1B' }
  },
  'warm-amber': {
    labelKey: 'ppt.theme.preset.warm-amber',
    majorFont: 'PingFang SC',
    minorFont: 'Microsoft YaHei',
    colors: { dk1: '#451A03', lt1: '#FFFDF7', accent1: '#D97706', accent2: '#EA580C', accent3: '#B45309', accent4: '#57534E', accent5: '#F59E0B' }
  },
  'midnight-dark': {
    labelKey: 'ppt.theme.preset.midnight-dark',
    majorFont: 'Inter',
    minorFont: 'Noto Sans SC',
    colors: { dk1: '#F8FAFC', lt1: '#0F172A', accent1: '#38BDF8', accent2: '#818CF8', accent3: '#34D399', accent4: '#FBBF24', accent5: '#F472B6' }
  }
};

function formatDurationMmSs(totalSec) {
  const s = Math.max(0, Math.floor(Number(totalSec) || 0));
  const mins = Math.floor(s / 60);
  const secs = s % 60;
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
}

function relativeLuminance(hex) {
  const clean = sanitizeHex6(hex);
  if (!clean) return 1;
  const r = parseInt(clean.slice(1, 3), 16) / 255;
  const g = parseInt(clean.slice(3, 5), 16) / 255;
  const b = parseInt(clean.slice(5, 7), 16) / 255;
  const toLinear = (c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
  return 0.2126 * toLinear(r) + 0.7152 * toLinear(g) + 0.0722 * toLinear(b);
}

function contrastRatio(hexA, hexB) {
  const l1 = relativeLuminance(hexA);
  const l2 = relativeLuminance(hexB);
  const lighter = Math.max(l1, l2);
  const darker = Math.min(l1, l2);
  return (lighter + 0.05) / (darker + 0.05);
}

function pickReadableTextHex(bgHex) {
  return relativeLuminance(bgHex) > 0.42 ? '#0F172A' : '#FFFFFF';
}

function boxesOverlap(a, b, tol = 0.01) {
  if (!a || !b) return false;
  const ox = Math.min(a.x1, b.x1) - Math.max(a.x0, b.x0);
  const oy = Math.min(a.y1, b.y1) - Math.max(a.y0, b.y0);
  return ox > tol && oy > tol;
}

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
    this.selectedMasterLayout = null;
    this.selectedMasterFont = null;
    this.selectedMasterPalette = 'deck';
    this._serverAuditWarnings = null;
    this.notesHeightPx = 112;
    this.notesCollapsed = false;
    this._draggedSlideNum = null;
    this._presentOverlay = null;
    this._presentKeyHandler = null;
    this._presentTimerId = null;
    this._presentFullscreenHandler = null;
    this._themeApplying = false;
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

  setServerAuditWarnings(warnings) {
    this._serverAuditWarnings = Array.isArray(warnings) ? warnings : null;
  }

  _getActiveThemeColorScheme() {
    if (this.selectedMasterPalette && this.selectedMasterPalette !== 'deck' && MASTER_PALETTE_PRESETS[this.selectedMasterPalette]) {
      return MASTER_PALETTE_PRESETS[this.selectedMasterPalette].colors;
    }
    return this.projection?.theme?.colorScheme ?? {
      dk1: '#1E293B', accent1: '#2563EB', accent2: '#059669', accent3: '#D97706', accent4: '#7C3AED', accent5: '#0EA5E9'
    };
  }

  _getActiveStageFontCss() {
    if (!this.selectedMasterFont) return '';
    const preset = MASTER_FONT_PRESETS.find((p) => p.id === this.selectedMasterFont);
    if (preset) return preset.css;
    const major = this.selectedMasterFont.split('/')[0]?.trim();
    return major ? `'${major.replace(/['"]/g, '')}', system-ui, sans-serif` : '';
  }

  computeLayoutDiagnostics() {
    const projection = this.projection;
    if (!projection || !Array.isArray(projection.slides)) {
      return { score: 100, issues: [] };
    }

    const issues = [];
    const activeScheme = this._getActiveThemeColorScheme();
    const themeColors = new Set(
      Object.values(activeScheme)
        .map((c) => sanitizeHex6(c)?.toUpperCase())
        .filter(Boolean)
    );

    const serverWarnings = Array.isArray(this._serverAuditWarnings)
      ? this._serverAuditWarnings
      : (projection.layoutWarnings ?? []);

    // 1. Server-side layout warnings (overflow / overlap)
    const serverOverlapKeys = new Set();
    for (const w of serverWarnings) {
      const code = String(w.code ?? '').toLowerCase();
      const category = code.includes('overlap') ? 'overlap' : 'overflow';
      if (category === 'overlap' && w.shapeId) {
        serverOverlapKeys.add(`${w.slideNumber}:${w.shapeId}`);
      }
      issues.push({
        id: `srv-${w.slideNumber}-${w.shapeId || 'slide'}-${issues.length}`,
        slideNumber: w.slideNumber,
        shapeId: w.shapeId || null,
        category,
        severity: w.severity || 'warn',
        message: w.message,
        canAutoFix: category === 'overlap' || (Boolean(w.shapeId) && category === 'overflow'),
        fixKind: category
      });
    }

    // 2. Client-side design hygiene checks (overlap, margin whitespace, hierarchy, alignment, contrast, color palette)
    for (const slide of projection.slides) {
      const shapes = slide.shapes ?? [];
      const textShapes = shapes.filter((s) => s.kind === 'textbox' && s.text);

      // Pairwise overlap check (if not already reported by server)
      for (let i = 0; i < shapes.length; i++) {
        const a = shapes[i];
        const ba = a.bBox ?? a.bbox;
        if (!ba) continue;
        for (let j = i + 1; j < shapes.length; j++) {
          const b = shapes[j];
          const bb = b.bBox ?? b.bbox;
          if (!bb) continue;
          if (boxesOverlap(ba, bb, 0.015)) {
            const keyB = `${slide.slideNumber}:${b.shapeId}`;
            const keyA = `${slide.slideNumber}:${a.shapeId}`;
            if (!serverOverlapKeys.has(keyA) && !serverOverlapKeys.has(keyB)) {
              serverOverlapKeys.add(keyB);
              issues.push({
                id: `overlap-${slide.slideNumber}-${a.shapeId}-${b.shapeId}`,
                slideNumber: slide.slideNumber,
                shapeId: b.shapeId,
                otherShapeId: a.shapeId,
                category: 'overlap',
                severity: 'warn',
                message: t('ppt.audit.issue.overlap', {
                  slide: slide.slideNumber,
                  name: b.name || b.shapeId,
                  other: a.name || a.shapeId
                }),
                canAutoFix: true,
                fixKind: 'overlap'
              });
            }
          }
        }
      }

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

      // Text/fill contrast check
      for (const sh of shapes) {
        if (!sh.text) continue;
        const fill = sanitizeHex6(sh.fillColorHex ?? sh.fillHex) || sanitizeHex6(slide.backgroundColorHex);
        const textCol = sanitizeHex6(sh.textColorHex);
        if (fill && textCol && contrastRatio(fill, textCol) < 3.0) {
          issues.push({
            id: `contrast-${slide.slideNumber}-${sh.shapeId}`,
            slideNumber: slide.slideNumber,
            shapeId: sh.shapeId,
            category: 'contrast',
            severity: 'warn',
            message: t('ppt.audit.issue.contrast', { slide: slide.slideNumber, name: sh.name || sh.shapeId }),
            canAutoFix: true,
            fixKind: 'contrast'
          });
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
          canAutoFix: shapes.some((s) => sanitizeHex6(s.fillColorHex ?? s.fillHex)),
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
      if (res) this.onToast(t('ppt.audit.fixedToast'), 'success');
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
      if (res) this.onToast(t('ppt.audit.fixedToast'), 'success');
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
      if (res) this.onToast(t('ppt.audit.fixedToast'), 'success');
      return Boolean(res);
    }

    if (issue.fixKind === 'overlap') {
      const shapes = slide.shapes ?? [];
      let sh = issue.shapeId ? shapes.find((s) => s.shapeId === issue.shapeId) : null;
      let other = issue.otherShapeId ? shapes.find((s) => s.shapeId === issue.otherShapeId) : null;

      if (!sh) {
        // Fallback: locate the first overlapping pair on this slide
        for (let i = 0; i < shapes.length && !sh; i++) {
          for (let j = i + 1; j < shapes.length && !sh; j++) {
            if (boxesOverlap(shapes[i].bBox ?? shapes[i].bbox, shapes[j].bBox ?? shapes[j].bbox, 0.008)) {
              other = shapes[i];
              sh = shapes[j];
            }
          }
        }
      }
      const b = sh?.bBox ?? sh?.bbox;
      if (!sh || !b) return false;

      if (!other) {
        other = shapes.find((s) => s.shapeId !== sh.shapeId && boxesOverlap(b, s.bBox ?? s.bbox, 0.008)) || null;
      }

      const w = Math.max(0.08, Math.min(0.88, b.x1 - b.x0));
      const h = Math.max(0.08, Math.min(0.84, b.y1 - b.y0));
      let nextBox = null;

      if (other) {
        const ob = other.bBox ?? other.bbox;
        const candidates = [
          // Place cleanly below colliding shape
          { x0: b.x0, y0: ob.y1 + 0.025, x1: b.x0 + w, y1: ob.y1 + 0.025 + h },
          // Place cleanly to the right of colliding shape
          { x0: ob.x1 + 0.025, y0: b.y0, x1: ob.x1 + 0.025 + w, y1: b.y0 + h },
          // Place cleanly above colliding shape
          { x0: b.x0, y0: ob.y0 - 0.025 - h, x1: b.x0 + w, y1: ob.y0 - 0.025 },
          // Place cleanly to the left of colliding shape
          { x0: ob.x0 - 0.025 - w, y0: b.y0, x1: ob.x0 - 0.025, y1: b.y0 + h }
        ].map((c) => {
          const cw = Math.max(0.08, Math.min(c.x1, 0.96) - Math.max(c.x0, 0.04));
          const ch = Math.max(0.08, Math.min(c.y1, 0.96) - Math.max(c.y0, 0.04));
          const x0 = Math.max(0.04, Math.min(0.96 - cw, c.x0));
          const y0 = Math.max(0.04, Math.min(0.96 - ch, c.y0));
          return { x0, y0, x1: x0 + cw, y1: y0 + ch };
        });

        nextBox = candidates.find((c) => !boxesOverlap(c, ob, 0.005)) || candidates[0];
      } else {
        const ny0 = Math.max(0.04, Math.min(0.96 - h * 0.9, b.y0 + 0.08));
        nextBox = { x0: b.x0, y0: ny0, x1: Math.min(0.96, b.x0 + w * 0.92), y1: Math.min(0.96, ny0 + h * 0.9) };
      }

      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'move_resize',
        shapeId: sh.shapeId,
        bBox: {
          x0: Number(nextBox.x0.toFixed(4)),
          y0: Number(nextBox.y0.toFixed(4)),
          x1: Number(nextBox.x1.toFixed(4)),
          y1: Number(nextBox.y1.toFixed(4))
        }
      }, 'ppt.audit.fix.overlap');
      if (res) this.onToast(t('ppt.audit.fixedOverlapToast'), 'success');
      return Boolean(res);
    }

    if (issue.fixKind === 'contrast' && issue.shapeId) {
      const sh = (slide.shapes ?? []).find((s) => s.shapeId === issue.shapeId);
      if (!sh) return false;
      const bgHex = sanitizeHex6(sh.fillColorHex ?? sh.fillHex) || sanitizeHex6(slide.backgroundColorHex) || '#FFFFFF';
      const nextTextHex = pickReadableTextHex(bgHex);
      const res = await this._callShapeApi({
        slideNumber: issue.slideNumber,
        action: 'style',
        shapeId: sh.shapeId,
        textColorHex: nextTextHex
      }, 'ppt.audit.fix.contrast');
      if (res) this.onToast(t('ppt.audit.fixedContrastToast'), 'success');
      return Boolean(res);
    }

    if (issue.fixKind === 'palette' || issue.fixKind === 'color') {
      const activeScheme = this._getActiveThemeColorScheme();
      const paletteList = ['accent1', 'accent2', 'accent3', 'dk1']
        .map((k) => sanitizeHex6(activeScheme[k]))
        .filter(Boolean);
      if (paletteList.length === 0) return false;
      const paletteSet = new Set(paletteList.map((c) => c.toUpperCase()));

      const filledShapes = (slide.shapes ?? []).filter((s) => sanitizeHex6(s.fillColorHex ?? s.fillHex));
      if (filledShapes.length === 0) return false;

      const offPalette = filledShapes.filter((s) => !paletteSet.has(sanitizeHex6(s.fillColorHex ?? s.fillHex).toUpperCase()));
      const targets = offPalette.length > 0 ? offPalette : filledShapes;

      let updated = 0;
      for (let i = 0; i < targets.length; i++) {
        const sh = targets[i];
        const targetFill = paletteList[i % paletteList.length];
        const targetText = pickReadableTextHex(targetFill);
        const res = await this._callShapeApi({
          slideNumber: issue.slideNumber,
          action: 'style',
          shapeId: sh.shapeId,
          fillColorHex: targetFill,
          textColorHex: targetText
        }, 'ppt.audit.fix.palette');
        if (res) updated++;
      }

      if (updated > 0) {
        this.onToast(t('ppt.audit.fixedPaletteToast', { slide: issue.slideNumber, count: updated }), 'success');
        return true;
      }
      return false;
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

    const themeColors = this._getActiveThemeColorScheme();
    const paletteEntries = ['dk1', 'accent1', 'accent2', 'accent3', 'accent4', 'accent5']
      .map((k) => [k, sanitizeHex6(themeColors[k])])
      .filter(([, hex]) => Boolean(hex));

    const layoutOptions = [...new Set([
      ...(Array.isArray(projection.layoutNames) ? projection.layoutNames : []),
      ...(slide.layoutName ? [slide.layoutName] : []),
      ...DEFAULT_MASTER_LAYOUTS
    ])];
    const activeLayout = this.selectedMasterLayout || slide.layoutName || layoutOptions[0] || 'Title & Content';

    const deckFontPair = `${projection.theme?.majorFont || 'Segoe UI'} / ${projection.theme?.minorFont || 'Calibri'}`;
    const fontOptions = [...new Set([deckFontPair, ...MASTER_FONT_PRESETS.map((f) => f.id)])];
    const activeFont = this.selectedMasterFont || deckFontPair;
    const stageFontCss = this._getActiveStageFontCss();

    const paletteSelectOptions = [
      { id: 'deck', label: t('ppt.master.paletteDeck') },
      ...Object.entries(MASTER_PALETTE_PRESETS).map(([id, cfg]) => ({ id, label: t(cfg.labelKey) }))
    ];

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

    const activeThemeName = projection.theme?.themeName || '';
    const activePresetId = MASTER_PALETTE_PRESETS[activeThemeName]
      ? activeThemeName
      : (this.selectedMasterPalette && MASTER_PALETTE_PRESETS[this.selectedMasterPalette] ? this.selectedMasterPalette : 'deck');

    const themeSkinCardsHtml = Object.entries(MASTER_PALETTE_PRESETS).map(([id, cfg]) => {
      const isAct = activePresetId === id ? ' active' : '';
      return `
        <button type="button" class="ppt-theme-skin-btn theme-skin-${escapeHtml(id)}${isAct}" data-theme-preset="${escapeHtml(id)}" title="${escapeHtml(t(cfg.labelKey))} (${escapeHtml(cfg.majorFont)} / ${escapeHtml(cfg.minorFont)})">
          <span class="ppt-theme-skin-dots" aria-hidden="true">
            <span class="ppt-skin-dot dot-bg"></span>
            <span class="ppt-skin-dot dot-a1"></span>
            <span class="ppt-skin-dot dot-a2"></span>
          </span>
          <span class="ppt-theme-skin-name">${escapeHtml(t(cfg.labelKey))}</span>
        </button>
      `;
    }).join('');

    const masterBarHtml = this.masterBarOpen
      ? `
        <div class="ppt-master-bar">
          <div class="ppt-master-row">
            <div class="ppt-master-item">
              <span class="ppt-master-label">${escapeHtml(t('ppt.theme.panelTitle'))}</span>
              <div class="ppt-theme-skin-strip" id="ppt-theme-skin-strip">
                ${themeSkinCardsHtml}
              </div>
            </div>
          </div>
          <div class="ppt-master-row">
            <label class="ppt-master-item">
              <span class="ppt-master-label">${escapeHtml(t('ppt.master.layout'))}</span>
              <select id="ppt-master-layout-select" class="soft-select ppt-master-select">
                ${layoutOptions.map((name) => `<option value="${escapeHtml(name)}"${name === activeLayout ? ' selected' : ''}>${escapeHtml(name)}</option>`).join('')}
              </select>
            </label>
            <label class="ppt-master-item">
              <span class="ppt-master-label">${escapeHtml(t('ppt.master.fonts'))}</span>
              <select id="ppt-master-font-select" class="soft-select ppt-master-select">
                ${fontOptions.map((name) => `<option value="${escapeHtml(name)}"${name === activeFont ? ' selected' : ''}>${escapeHtml(name)}</option>`).join('')}
              </select>
            </label>
            <div class="ppt-master-item">
              <span class="ppt-master-label">${escapeHtml(t('ppt.master.palette'))}</span>
              <span class="ppt-master-swatches">
                ${paletteEntries.map(([k, hex]) => `<button type="button" class="ppt-master-swatch" data-master-color="${hex}" title="${k}: ${hex}" style="background:${hex};"></button>`).join('')}
              </span>
            </div>
            <div class="ppt-master-actions">
              <button type="button" class="soft-btn" id="btn-ppt-new-from-layout">${escapeHtml(t('ppt.master.newFromLayout'))}</button>
            </div>
          </div>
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
            <button type="button" id="btn-ppt-shape-front" class="btn-pdf">${escapeHtml(t('ppt.bringFront'))}</button>
            <button type="button" id="btn-ppt-shape-back" class="btn-pdf">${escapeHtml(t('ppt.sendBack'))}</button>
            <button type="button" id="btn-ppt-shape-delete" class="btn-rev-reject">${escapeHtml(t('ppt.deleteShape'))}</button>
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
              <div class="ppt-slide-stage" id="ppt-slide-stage" style="aspect-ratio:${ratio.toFixed(4)};${stageBgStyle}${stageFontCss ? `font-family:${stageFontCss};` : ''}">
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
                <button id="btn-ppt-save-notes" class="btn-pdf" type="button">${escapeHtml(t('ppt.saveNotes'))}</button>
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
    let consoleMode = true;
    let blackout = false;
    let timerRunning = true;
    let totalSeconds = 0;
    let slideSeconds = 0;
    const fontSizeClasses = ['ppt-notes-sz-sm', 'ppt-notes-sz-md', 'ppt-notes-sz-lg', 'ppt-notes-sz-xl'];
    let notesSizeIdx = 1;
    let editingNotes = false;

    const overlay = document.createElement('div');
    overlay.className = 'ppt-present-overlay';
    overlay.id = 'ppt-present-overlay';
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-modal', 'true');
    overlay.setAttribute('aria-label', t('ppt.presenter.title'));

    const updateTimerDisplays = () => {
      const totalEl = overlay.querySelector('#ppt-pres-timer-total');
      const slideEl = overlay.querySelector('#ppt-pres-timer-slide');
      if (totalEl) totalEl.textContent = formatDurationMmSs(totalSeconds);
      if (slideEl) slideEl.textContent = formatDurationMmSs(slideSeconds);
    };

    const goToSlide = (nextIdx) => {
      const clamped = Math.max(0, Math.min(slides.length - 1, nextIdx));
      if (clamped === curIdx) return;
      curIdx = clamped;
      slideSeconds = 0;
      editingNotes = false;
      this.activeSlideNumber = curIdx + 1;
      renderSlide();
    };

    const savePresenterNotes = async () => {
      const editor = overlay.querySelector('#ppt-pres-notes-textarea');
      if (!editor) return;
      const nextNotes = editor.value;
      const targetSlide = slides[curIdx];
      const saveBtn = overlay.querySelector('[data-pres="save-notes"]');
      if (saveBtn) saveBtn.disabled = true;

      try {
        const res = await fetch('/api/ppt/edit', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId: this.workspaceId,
            branchId: this.branchId,
            documentId: this.documentId,
            slideNumber: targetSlide.slideNumber,
            notesText: nextNotes,
            author: 'human:studio'
          })
        });
        const payload = await res.json();
        if (!res.ok) {
          this.onToast(t('wb.toast.failed', { error: payload?.error || res.status }), 'error');
          return;
        }
        targetSlide.notes = nextNotes;
        if (payload.track?.projection) {
          this.projection = payload.track.projection;
          if (this.projection.slides?.[curIdx]) {
            slides[curIdx] = this.projection.slides[curIdx];
          }
        }
        editingNotes = false;
        this.onToast(t('ppt.presenter.notesSaved'), 'success');
        await this.onMutated(payload);
        renderSlide();
      } catch (err) {
        this.onToast(t('wb.toast.failed', { error: err?.message || 'network' }), 'error');
      } finally {
        if (saveBtn) saveBtn.disabled = false;
      }
    };

    const toggleFullscreen = async () => {
      try {
        if (!document.fullscreenElement) {
          await overlay.requestFullscreen?.();
        } else {
          await document.exitFullscreen?.();
        }
      } catch {
        // Headless or browser-blocked fullscreen safely falls back to fixed full-viewport overlay
      }
    };

    const renderSlide = () => {
      const s = slides[curIdx];
      const nextSlide = curIdx < slides.length - 1 ? slides[curIdx + 1] : null;
      const slideWidthPt = this.projection.slideWidthPt || 960;
      const bgStyle = this._buildStageBgStyle(s);
      const shapesHtml = this._buildStageShapesHtml(s, slideWidthPt, null, false);

      const nextPreviewHtml = nextSlide
        ? `
          <div class="ppt-pres-next-stage-wrap">
            <div class="ppt-slide-stage ppt-pres-next-stage" data-next-slide="${nextSlide.slideNumber}">
              ${this._buildStageShapesHtml(nextSlide, slideWidthPt, null, false)}
            </div>
          </div>
          <div class="ppt-pres-next-title">#${nextSlide.slideNumber} · ${escapeHtml(nextSlide.title || `Slide ${nextSlide.slideNumber}`)}</div>
        `
        : `<div class="ppt-pres-end-card">${escapeHtml(t('ppt.presenter.endOfDeck'))}</div>`;

      const notesText = s.notes || '';
      const notesSizeClass = fontSizeClasses[notesSizeIdx] || 'ppt-notes-sz-md';

      overlay.classList.toggle('is-console', consoleMode);
      overlay.classList.toggle('is-audience', !consoleMode);

      overlay.innerHTML = `
        <div class="ppt-pres-workspace">
          <div class="ppt-pres-primary">
            <div class="ppt-pres-header">
              <div class="ppt-pres-title-group">
                <span class="ppt-pres-badge">${escapeHtml(t('ppt.presenter.title'))}</span>
                <span class="ppt-pres-slide-title">#${s.slideNumber} · ${escapeHtml(s.title || `Slide ${s.slideNumber}`)}</span>
              </div>
              <div class="ppt-pres-header-actions">
                <button type="button" class="ppt-present-btn${consoleMode ? ' active' : ''}" data-pres="toggle-console">${escapeHtml(consoleMode ? t('ppt.presenter.audienceView') : t('ppt.presenter.consoleView'))}</button>
                <button type="button" class="ppt-present-btn" data-pres="fullscreen">${escapeHtml(t('ppt.presenter.fullscreen'))}</button>
                <button type="button" class="ppt-present-btn${blackout ? ' active' : ''}" data-pres="blackout">${escapeHtml(t('ppt.presenter.blackout'))}</button>
                <button type="button" class="ppt-present-btn exit" data-pres="exit">${escapeHtml(t('ppt.presentExit'))}</button>
              </div>
            </div>

            <div class="ppt-present-stage-wrap">
              <div class="ppt-slide-stage ppt-present-stage" id="ppt-present-stage-canvas">
                ${shapesHtml}
              </div>
            </div>

            <div class="ppt-present-bar">
              <button type="button" class="ppt-present-btn" data-pres="prev"${curIdx === 0 ? ' disabled' : ''}>‹</button>
              <span class="ppt-present-counter" id="ppt-pres-counter">${curIdx + 1} / ${slides.length}</span>
              <button type="button" class="ppt-present-btn" data-pres="next"${curIdx === slides.length - 1 ? ' disabled' : ''}>›</button>
              <span class="ppt-pres-shortcuts">${escapeHtml(t('ppt.presenter.shortcutsHint'))}</span>
            </div>
          </div>

          ${consoleMode ? `
            <aside class="ppt-pres-sidebar" aria-label="${escapeHtml(t('ppt.presenter.consoleView'))}">
              <div class="ppt-pres-card ppt-pres-timer-card">
                <div class="ppt-pres-timers-grid">
                  <div class="ppt-pres-timer-box">
                    <span class="ppt-pres-timer-label">${escapeHtml(t('ppt.presenter.timerTotal'))}</span>
                    <span class="ppt-pres-timer-val tabular-nums" id="ppt-pres-timer-total">${formatDurationMmSs(totalSeconds)}</span>
                  </div>
                  <div class="ppt-pres-timer-box">
                    <span class="ppt-pres-timer-label">${escapeHtml(t('ppt.presenter.timerSlide'))}</span>
                    <span class="ppt-pres-timer-val tabular-nums" id="ppt-pres-timer-slide">${formatDurationMmSs(slideSeconds)}</span>
                  </div>
                </div>
                <div class="ppt-pres-timer-actions">
                  <button type="button" class="ppt-present-btn${timerRunning ? ' active' : ''}" data-pres="timer-toggle">${escapeHtml(timerRunning ? t('ppt.presenter.timerPause') : t('ppt.presenter.timerStart'))}</button>
                  <button type="button" class="ppt-present-btn" data-pres="timer-reset">${escapeHtml(t('ppt.presenter.timerReset'))}</button>
                </div>
              </div>

              <div class="ppt-pres-card ppt-pres-next-card">
                <div class="ppt-pres-card-head">
                  <span class="ppt-pres-card-title">${escapeHtml(t('ppt.presenter.nextSlide'))}</span>
                </div>
                ${nextPreviewHtml}
              </div>

              <div class="ppt-pres-card ppt-pres-notes-card">
                <div class="ppt-pres-card-head">
                  <span class="ppt-pres-card-title">${escapeHtml(t('ppt.presenter.teleprompter'))}</span>
                  <div class="ppt-pres-notes-tools">
                    <button type="button" class="ppt-present-btn ppt-pres-mini-btn" data-pres="font-dec" title="${escapeHtml(t('ppt.presenter.fontSmaller'))}"${notesSizeIdx === 0 ? ' disabled' : ''}>A-</button>
                    <button type="button" class="ppt-present-btn ppt-pres-mini-btn" data-pres="font-inc" title="${escapeHtml(t('ppt.presenter.fontLarger'))}"${notesSizeIdx === fontSizeClasses.length - 1 ? ' disabled' : ''}>A+</button>
                    ${editingNotes
                      ? `<button type="button" class="ppt-present-btn active ppt-pres-mini-btn" data-pres="save-notes">${escapeHtml(t('ppt.presenter.saveNotes'))}</button>`
                      : `<button type="button" class="ppt-present-btn ppt-pres-mini-btn" data-pres="edit-notes">${escapeHtml(t('ppt.presenter.editNotes'))}</button>`}
                  </div>
                </div>
                ${editingNotes
                  ? `<textarea id="ppt-pres-notes-textarea" class="ppt-pres-notes-textarea ${notesSizeClass}" placeholder="${escapeHtml(t('ppt.notesEmpty'))}">${escapeHtml(notesText)}</textarea>`
                  : `<div id="ppt-pres-notes-body" class="ppt-pres-notes-body ${notesSizeClass}">${escapeHtml(notesText || t('ppt.notesEmpty'))}</div>`}
              </div>
            </aside>
          ` : ''}
        </div>

        ${blackout ? `<div class="ppt-pres-blackout" data-pres="unblackout"><span>${escapeHtml(t('ppt.presenter.blackoutHint'))}</span></div>` : ''}
      `;

      // Apply slide background via DOM style property (not inline HTML style attribute)
      const stageCanvas = overlay.querySelector('#ppt-present-stage-canvas');
      if (stageCanvas && bgStyle) {
        const bgHex = sanitizeHex6(s.backgroundColorHex);
        if (bgHex) stageCanvas.style.backgroundColor = bgHex;
      }
      const nextStageEl = overlay.querySelector('.ppt-pres-next-stage');
      if (nextStageEl && nextSlide) {
        const nextBg = sanitizeHex6(nextSlide.backgroundColorHex);
        if (nextBg) nextStageEl.style.backgroundColor = nextBg;
        nextStageEl.addEventListener('click', () => goToSlide(curIdx + 1));
      }

      overlay.querySelector('[data-pres="prev"]')?.addEventListener('click', () => goToSlide(curIdx - 1));
      overlay.querySelector('[data-pres="next"]')?.addEventListener('click', () => goToSlide(curIdx + 1));
      overlay.querySelector('[data-pres="toggle-console"]')?.addEventListener('click', () => {
        consoleMode = !consoleMode;
        renderSlide();
      });
      overlay.querySelector('[data-pres="fullscreen"]')?.addEventListener('click', () => void toggleFullscreen());
      overlay.querySelector('[data-pres="blackout"]')?.addEventListener('click', () => {
        blackout = !blackout;
        renderSlide();
      });
      overlay.querySelector('[data-pres="unblackout"]')?.addEventListener('click', () => {
        blackout = false;
        renderSlide();
      });
      overlay.querySelector('[data-pres="timer-toggle"]')?.addEventListener('click', () => {
        timerRunning = !timerRunning;
        renderSlide();
      });
      overlay.querySelector('[data-pres="timer-reset"]')?.addEventListener('click', () => {
        totalSeconds = 0;
        slideSeconds = 0;
        updateTimerDisplays();
      });
      overlay.querySelector('[data-pres="font-dec"]')?.addEventListener('click', () => {
        if (notesSizeIdx > 0) {
          notesSizeIdx--;
          renderSlide();
        }
      });
      overlay.querySelector('[data-pres="font-inc"]')?.addEventListener('click', () => {
        if (notesSizeIdx < fontSizeClasses.length - 1) {
          notesSizeIdx++;
          renderSlide();
        }
      });
      overlay.querySelector('[data-pres="edit-notes"]')?.addEventListener('click', () => {
        editingNotes = true;
        renderSlide();
        overlay.querySelector('#ppt-pres-notes-textarea')?.focus();
      });
      overlay.querySelector('[data-pres="save-notes"]')?.addEventListener('click', () => void savePresenterNotes());
      overlay.querySelector('[data-pres="exit"]')?.addEventListener('click', () => this.closePresentationMode());
    };

    this._presentKeyHandler = (e) => {
      const targetTag = e.target?.tagName;
      const isEditingInput = targetTag === 'TEXTAREA' || targetTag === 'INPUT';
      if (e.key === 'Escape') {
        if (blackout) {
          blackout = false;
          renderSlide();
        } else if (isEditingInput) {
          editingNotes = false;
          renderSlide();
        } else {
          this.closePresentationMode();
        }
        return;
      }
      if (isEditingInput) return;

      if (e.key === 'ArrowRight' || e.key === 'PageDown' || e.key === ' ') {
        e.preventDefault();
        goToSlide(curIdx + 1);
      } else if (e.key === 'ArrowLeft' || e.key === 'PageUp') {
        e.preventDefault();
        goToSlide(curIdx - 1);
      } else if (e.key === 'Home') {
        e.preventDefault();
        goToSlide(0);
      } else if (e.key === 'End') {
        e.preventDefault();
        goToSlide(slides.length - 1);
      } else if (e.key === 'b' || e.key === 'B') {
        e.preventDefault();
        blackout = !blackout;
        renderSlide();
      }
    };

    this._presentTimerId = window.setInterval(() => {
      if (!timerRunning) return;
      totalSeconds++;
      slideSeconds++;
      updateTimerDisplays();
    }, 1000);

    document.addEventListener('keydown', this._presentKeyHandler);
    document.body.appendChild(overlay);
    this._presentOverlay = overlay;
    renderSlide();
    // Attempt Fullscreen API gracefully without failing if blocked in headless/sandbox environments
    try {
      const maybePromise = overlay.requestFullscreen?.();
      if (maybePromise && typeof maybePromise.catch === 'function') {
        maybePromise.catch(() => {});
      }
    } catch { /* fallback to fixed overlay */ }
  }

  closePresentationMode() {
    if (this._presentTimerId) {
      clearInterval(this._presentTimerId);
      this._presentTimerId = null;
    }
    if (this._presentKeyHandler) {
      document.removeEventListener('keydown', this._presentKeyHandler);
      this._presentKeyHandler = null;
    }
    if (this._presentFullscreenHandler) {
      document.removeEventListener('fullscreenchange', this._presentFullscreenHandler);
      this._presentFullscreenHandler = null;
    }
    if (document.fullscreenElement && this._presentOverlay && document.fullscreenElement === this._presentOverlay) {
      try {
        document.exitFullscreen?.().catch?.(() => {});
      } catch { /* ignore */ }
    }
    if (this._presentOverlay) {
      this._presentOverlay.remove();
      this._presentOverlay = null;
      if (this.projection) {
        this.render(this.projection);
      }
    }
  }

  async applyMasterThemePreset(presetId, overrides = {}) {
    if (this._themeApplying) return null;
    this._themeApplying = true;
    try {
      const body = {
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        action: presetId ? 'apply_preset' : 'set_custom',
        presetId: presetId || undefined,
        applyToSlides: true,
        author: 'human:studio',
        ...overrides
      };
      const res = await fetch('/api/ppt/theme', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body)
      });
      const payload = await res.json();
      if (!res.ok) {
        this.onTrace('ppt.theme.err', payload);
        this.onToast(t('wb.toast.failed', { error: payload?.error || res.status }), 'error');
        return null;
      }

      if (presetId) {
        this.selectedMasterPalette = presetId;
        const presetCfg = MASTER_PALETTE_PRESETS[presetId];
        if (presetCfg) {
          this.selectedMasterFont = `${presetCfg.majorFont} / ${presetCfg.minorFont}`;
        }
      }

      this.onTrace('ppt.theme.apply', {
        presetId: payload.result?.appliedPresetId,
        slidesUpdated: payload.result?.slidesUpdated
      });

      if (payload.track?.projection) {
        this.render(payload.track.projection);
      }

      if (presetId) {
        const label = t(`ppt.theme.preset.${presetId}`);
        this.onToast(t('ppt.theme.applied', { name: label, count: payload.result?.slidesUpdated ?? 0 }), 'success');
      } else if (overrides.majorFont || overrides.minorFont) {
        this.onToast(t('ppt.theme.fontSaved', { name: `${overrides.majorFont || ''} / ${overrides.minorFont || ''}` }), 'success');
      }

      await this.onMutated(payload);
      return payload;
    } finally {
      this._themeApplying = false;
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

    this.container.querySelector('#btn-ppt-new-slide')?.addEventListener('click', () => void this._createNewSlide(this.selectedMasterLayout || slide.layoutName || null));
    this.container.querySelector('#btn-ppt-new-from-layout')?.addEventListener('click', () => void this._createNewSlide(this.selectedMasterLayout || slide.layoutName || null));

    this.container.querySelector('#btn-ppt-master')?.addEventListener('click', () => {
      this.masterBarOpen = !this.masterBarOpen;
      this.render(this.projection);
    });

    this.container.querySelector('#ppt-master-layout-select')?.addEventListener('change', (e) => {
      const nextLayout = e.target.value;
      this.selectedMasterLayout = nextLayout || null;
      this.onToast(t('ppt.master.layoutSelected', { name: nextLayout }), 'success');
    });

    this.container.querySelectorAll('[data-theme-preset]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const presetId = btn.getAttribute('data-theme-preset');
        if (!presetId) return;
        await this.applyMasterThemePreset(presetId);
      });
    });

    this.container.querySelector('#ppt-master-font-select')?.addEventListener('change', async (e) => {
      const nextFont = e.target.value;
      this.selectedMasterFont = nextFont || null;
      const parts = String(nextFont || '').split('/').map((s) => s.trim()).filter(Boolean);
      const majorFont = parts[0] || 'Microsoft YaHei';
      const minorFont = parts[1] || majorFont;
      await this.applyMasterThemePreset(null, { majorFont, minorFont });
    });

    this.container.querySelectorAll('[data-master-color]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const hex = btn.getAttribute('data-master-color');
        if (!hex) return;
        if (!selectedShape) {
          this.onToast(t('ppt.master.swatchSelectHint'), 'info');
          return;
        }
        await this._callShapeApi({
          slideNumber: slide.slideNumber,
          action: 'style',
          shapeId: selectedShape.shapeId,
          fillColorHex: hex,
          textColorHex: pickReadableTextHex(hex)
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
