// src/Studio.Host/wwwroot/adapters/ppt-viewer.js
import { t } from '../i18n.js?v=0.9.0';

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

    const warnSet = new Set((slide.layoutWarnings ?? []).map((w) => w.shapeId).filter(Boolean));
    const selectedShape = (slide.shapes ?? []).find((s) => s.shapeId === this.selectedShapeId)
      ?? (slide.shapes ?? [])[0]
      ?? null;
    if (selectedShape && !this.selectedShapeId) {
      this.selectedShapeId = selectedShape.shapeId;
    }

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
      const fillHex = sanitizeHex6(sh.fillHex);
      const isTransparentText = sh.kind === 'textbox' && !fillHex && !sh.imagePath && Boolean(sh.text);
      const cls = [
        'ppt-shape',
        sh.kind === 'picture' ? 'ppt-shape-pic' : '',
        isTransparentText ? 'ppt-shape-textflow' : '',
        sh.shapeId === this.selectedShapeId ? 'selected' : '',
        sh.shapeId === this.focusedShapeId ? 'focused' : '',
        this.showAuditOverlay && warnSet.has(sh.shapeId) ? 'has-warning' : ''
      ].filter(Boolean).join(' ');

      const fillStyle = fillHex ? `background-color:${fillHex};` : '';
      const heightStyle = isTransparentText
        ? `min-height:${heightPct.toFixed(2)}%;`
        : `height:${heightPct.toFixed(2)}%;`;
      const style = `left:${(b.x0 * 100).toFixed(2)}%;top:${(b.y0 * 100).toFixed(2)}%;width:${widthPct.toFixed(2)}%;${heightStyle}${fillStyle}`;

      let inner = '';
      if (sh.imagePath) {
        const imgUrl = `/api/ppt/media?documentId=${encodeURIComponent(this.documentId)}&part=${encodeURIComponent(sh.imagePath)}`;
        inner += `<img class="ppt-picture" src="${imgUrl}" alt="${escapeHtml(sh.name)}" loading="lazy" draggable="false" />`;
      }

      if (sh.kind === 'table' && Array.isArray(sh.tableRows)) {
        const rowsHtml = sh.tableRows.map((row) => `<tr>${row.map((c) => `<td>${escapeHtml(c)}</td>`).join('')}</tr>`).join('');
        inner += `<table class="ppt-table">${rowsHtml}</table>`;
      } else if (sh.text) {
        const fontSizeCqw = (((sh.fontSizePt || 14) / slideWidthPt) * 100).toFixed(4);
        const fw = sh.bold ? '700' : '400';
        const txtColor = sanitizeHex6(sh.textColorHex);
        const colorStyle = txtColor ? `color:${txtColor};` : '';
        const alignStyle = sh.textAlign ? `text-align:${sh.textAlign};` : '';
        inner += `<div class="ppt-shape-text" style="font-size:${fontSizeCqw}cqw;font-weight:${fw};${colorStyle}${alignStyle}">${escapeHtml(sh.text)}</div>`;
      }

      return `
        <div class="${cls}" style="${style}" data-shape-id="${escapeHtml(sh.shapeId)}" title="${escapeHtml(sh.name)}">
          <span class="ppt-shape-tag">${escapeHtml(sh.shapeId)}</span>
          ${inner}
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

    const inlineEditorBar = selectedShape && selectedShape.kind === 'textbox' && selectedShape.text
      ? `
        <div class="ppt-inline-editor">
          <div class="ppt-inline-editor-head">
            <strong>${escapeHtml(t('ppt.editTextTitle'))}</strong>
            <span class="pdf-muted">${selectedShape.fontSizePt || 14}pt</span>
          </div>
          <textarea id="ppt-shape-editor" class="ppt-textarea">${escapeHtml(selectedShape.text)}</textarea>
          <div class="ppt-inline-editor-actions">
            <button id="btn-ppt-save-shape" class="btn-rev-accept" type="button">${escapeHtml(t('ppt.saveChanges'))}</button>
            <button id="btn-ppt-close-editor" class="btn-rev-reject" type="button">${escapeHtml(t('common.close'))}</button>
          </div>
        </div>
      `
      : '';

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
          </div>
          <div class="ppt-toolbar-actions">
            <button id="btn-ppt-clone" class="btn-pdf" type="button">${escapeHtml(t('ppt.cloneSlide'))}</button>
            <button id="btn-ppt-audit" class="btn-pdf${this.showAuditOverlay ? ' active' : ''}" type="button">${escapeHtml(t('ppt.audit'))}${totalWarnings > 0 ? ` (${totalWarnings})` : ''}</button>
          </div>
        </div>
        <div class="ppt-body-grid">
          <aside class="ppt-thumbs">${thumbsHtml}</aside>
          <section class="ppt-stage-wrap">
            <div class="ppt-slide-stage" style="aspect-ratio:${ratio.toFixed(4)};${stageBgParts.join('')}">
              ${shapesHtml}
            </div>
            ${inlineEditorBar}
            ${auditBar}
            <div class="ppt-notes-bar">
              <div class="pdf-section-title" style="margin-bottom:4px;">${escapeHtml(t('ppt.notesTitle'))}</div>
              <div class="ppt-notes-text">${escapeHtml(slide.notes || t('ppt.notesEmpty'))}</div>
            </div>
          </section>
        </div>
      </div>
    `;

    this.bindEvents(slide, selectedShape);
  }

  bindEvents(slide, selectedShape) {
    this.container.querySelectorAll('.ppt-thumb').forEach((el) => {
      el.addEventListener('click', () => {
        this.activeSlideNumber = Number(el.getAttribute('data-slide-num')) || 1;
        this.selectedShapeId = null;
        this.render(this.projection);
      });
    });

    this.container.querySelectorAll('.ppt-shape').forEach((el) => {
      el.addEventListener('click', () => {
        this.selectedShapeId = el.getAttribute('data-shape-id');
        this.render(this.projection);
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
