// src/Studio.Host/wwwroot/adapters/pdf-viewer.js
import { init as initPdfium } from '../vendor/embedpdf/pdfium.browser.mjs';

const FPDF_BITMAP_BGRA = 4;
const FPDF_ANNOT = 0x01;
const FPDF_REVERSE_BYTE_ORDER = 0x10;
const BASE_DPI_SCALE = 1.5;

let sharedPdfiumPromise = null;

async function getPdfiumModule() {
  if (!sharedPdfiumPromise) {
    sharedPdfiumPromise = (async () => {
      const wasmUrl = new URL('../vendor/embedpdf/pdfium.wasm', import.meta.url);
      const resp = await fetch(wasmUrl);
      if (!resp.ok) {
        throw new Error(`Failed to fetch offline pdfium.wasm (HTTP ${resp.status}).`);
      }
      const wasmBinary = await resp.arrayBuffer();
      const mod = await initPdfium({ wasmBinary });
      mod.PDFiumExt_Init();
      return mod;
    })().catch((err) => {
      sharedPdfiumPromise = null;
      throw err;
    });
  }
  return sharedPdfiumPromise;
}

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function sanitizeHexColor(hex, fallback = '#FACC15') {
  const s = String(hex ?? '').trim();
  return /^#[0-9a-fA-F]{6}$/.test(s) ? s : fallback;
}

function hexToRgba(hex, alpha = 0.32) {
  const clean = sanitizeHexColor(hex).slice(1);
  const r = parseInt(clean.slice(0, 2), 16);
  const g = parseInt(clean.slice(2, 4), 16);
  const b = parseInt(clean.slice(4, 6), 16);
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

export class PdfCanvasViewer {
  constructor({ container, workspaceId, branchId, documentId, onTrace, onMutated }) {
    this.container = container;
    this.workspaceId = workspaceId;
    this.branchId = branchId;
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});

    this.zoom = 1.0;
    this.drawMode = false;
    this.pdfBytes = null;
    this.structure = null;
    this.overlay = null;
    this.focusState = null; // { pageNumber, bboxes, statusLabel }
    this.pageElements = new Map(); // pageNumber -> { frameEl, overlayEl, focusEl }
    this.isLoaded = false;
    this._loadSeq = 0;
  }

  setDocument(documentId) {
    if (this.documentId !== documentId) {
      this.documentId = documentId;
      this.pdfBytes = null;
      this.isLoaded = false;
    }
  }

  async load(forceReload = false) {
    if (this.isLoaded && !forceReload && this.pdfBytes) {
      this.refreshOverlaysOnly();
      return;
    }

    const mySeq = ++this._loadSeq;
    this.container.innerHTML = '<div class="pdf-loading">正在离线加载 EmbedPDF (PDFium WASM) 与文档...</div>';

    try {
      const qs = new URLSearchParams({ documentId: this.documentId });
      const [fileRes, overlayRes, structRes] = await Promise.all([
        fetch(`/api/pdf/file?${qs}`),
        fetch(`/api/pdf/overlay?${qs}`),
        fetch(`/api/pdf/structure?${qs}`)
      ]);

      if (mySeq !== this._loadSeq) return;

      if (!fileRes.ok) {
        throw new Error(`加载 PDF 文件失败（HTTP ${fileRes.status}）`);
      }

      this.pdfBytes = new Uint8Array(await fileRes.arrayBuffer());
      this.overlay = overlayRes.ok ? (await overlayRes.json()).overlay : null;
      this.structure = structRes.ok ? (await structRes.json()).structure : null;

      if (mySeq !== this._loadSeq) return;
      await this.renderShellAndPages();
      if (mySeq !== this._loadSeq) return;
      this.isLoaded = true;
      this.onTrace('pdf.loaded', {
        documentId: this.documentId,
        pages: this.structure?.pageCount ?? this.overlay?.pageCount ?? 0,
        highlights: this.overlay?.highlights?.length ?? 0,
        alerts: this.structure?.securityAlerts?.length ?? 0
      });
    } catch (err) {
      if (mySeq !== this._loadSeq) return;
      const msg = err instanceof Error ? err.message : String(err);
      this.container.innerHTML = `<div class="pdf-error">PDF 视图加载失败：${escapeHtml(msg)}</div>`;
      this.onTrace('pdf.err', { error: msg });
    }
  }

  async applyFocusHighlight({ documentId, pageNumber, bboxes = [], statusLabel = '' }) {
    if (documentId && documentId !== this.documentId) {
      this.setDocument(documentId);
    }
    this.focusState = { pageNumber, bboxes, statusLabel };
    if (!this.isLoaded) {
      await this.load();
    } else {
      this.renderFocusLayer();
    }
    this.scrollToPage(pageNumber);
  }

  async applyOverlayUpdate({ documentId, overlay, focusPage }) {
    if (documentId && documentId !== this.documentId) {
      this.setDocument(documentId);
    }
    if (overlay) {
      this.overlay = overlay;
    }
    if (!this.isLoaded) {
      await this.load();
    } else {
      this.refreshOverlaysOnly();
      this.renderSidebar();
    }
    if (focusPage) {
      this.scrollToPage(focusPage);
    }
  }

  async renderShellAndPages() {
    const pageCount = this.structure?.pageCount ?? this.overlay?.pageCount ?? 1;
    const zoomPct = Math.round(this.zoom * 100);

    this.container.innerHTML = `
      <div class="pdf-shell">
        <div class="pdf-toolbar">
          <div class="pdf-toolbar-title">
            <strong>PDF 离线阅读画布 (EmbedPDF)</strong>
            <span class="pdf-muted"> · <code>${escapeHtml(this.documentId)}.pdf</code> · ${pageCount} 页</span>
          </div>
          <div class="pdf-toolbar-actions">
            <button class="btn-pdf${this.drawMode ? ' active' : ''}" id="btn-pdf-draw" title="开启后在页面上拖框即可添加持久高亮">框选高亮</button>
            <button class="btn-pdf" data-pdf-zoom="out">-</button>
            <span class="pdf-zoom-label">${zoomPct}%</span>
            <button class="btn-pdf" data-pdf-zoom="in">+</button>
            <button class="btn-pdf" data-pdf-zoom="reset">100%</button>
            <a class="btn-pdf-link" href="/api/pdf/file?documentId=${encodeURIComponent(this.documentId)}" target="_blank" rel="noopener">下载 .pdf</a>
          </div>
        </div>
        <div class="pdf-body-grid">
          <div class="pdf-scroll-stage" id="pdf-pages-host"></div>
          <aside class="pdf-side-pane" id="pdf-side-host"></aside>
        </div>
      </div>
    `;

    this.bindToolbarEvents();
    this.renderSidebar();
    await this.renderPagesWithPdfium();
    this.refreshOverlaysOnly();
    this.renderFocusLayer();
  }

  bindToolbarEvents() {
    const drawBtn = this.container.querySelector('#btn-pdf-draw');
    drawBtn?.addEventListener('click', () => {
      this.drawMode = !this.drawMode;
      drawBtn.classList.toggle('active', this.drawMode);
      for (const { frameEl } of this.pageElements.values()) {
        frameEl.classList.toggle('draw-mode', this.drawMode);
      }
    });

    this.container.querySelectorAll('[data-pdf-zoom]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const op = btn.getAttribute('data-pdf-zoom');
        if (op === 'in') this.zoom = Math.min(2.0, Number((this.zoom + 0.25).toFixed(2)));
        else if (op === 'out') this.zoom = Math.max(0.5, Number((this.zoom - 0.25).toFixed(2)));
        else this.zoom = 1.0;

        const label = this.container.querySelector('.pdf-zoom-label');
        if (label) label.textContent = `${Math.round(this.zoom * 100)}%`;
        this.applyZoomToFrames();
      });
    });
  }

  bindPageDrawHighlight(frameEl, pageNum) {
    frameEl.addEventListener('mousedown', (e) => {
      if (!this.drawMode || e.button !== 0) return;
      e.preventDefault();

      const rect = frameEl.getBoundingClientRect();
      const startX = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      const startY = Math.max(0, Math.min(1, (e.clientY - rect.top) / rect.height));

      const marquee = document.createElement('div');
      marquee.className = 'pdf-marquee-box';
      frameEl.appendChild(marquee);

      let curX = startX;
      let curY = startY;

      const updateBox = () => {
        const x0 = Math.min(startX, curX);
        const y0 = Math.min(startY, curY);
        const x1 = Math.max(startX, curX);
        const y1 = Math.max(startY, curY);
        marquee.style.left = `${(x0 * 100).toFixed(2)}%`;
        marquee.style.top = `${(y0 * 100).toFixed(2)}%`;
        marquee.style.width = `${((x1 - x0) * 100).toFixed(2)}%`;
        marquee.style.height = `${((y1 - y0) * 100).toFixed(2)}%`;
      };

      const onMove = (ev) => {
        curX = Math.max(0, Math.min(1, (ev.clientX - rect.left) / rect.width));
        curY = Math.max(0, Math.min(1, (ev.clientY - rect.top) / rect.height));
        updateBox();
      };

      const onUp = async () => {
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
        marquee.remove();

        const x0 = Number(Math.min(startX, curX).toFixed(4));
        const y0 = Number(Math.min(startY, curY).toFixed(4));
        const x1 = Number(Math.max(startX, curX).toFixed(4));
        const y1 = Number(Math.max(startY, curY).toFixed(4));
        if (x1 - x0 < 0.015 || y1 - y0 < 0.01) return;

        const note = window.prompt('输入高亮批注说明（可留空）：', '重点核对') ?? '';
        const res = await fetch('/api/pdf/highlights', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId: this.workspaceId,
            branchId: this.branchId,
            documentId: this.documentId,
            pageNumber: pageNum,
            bbox: { x0, y0, x1, y1 },
            kind: 'highlight',
            color: '#FACC15',
            note,
            author: 'human:studio'
          })
        });
        const payload = await res.json();
        if (res.ok && payload.track?.overlayState) {
          this.overlay = payload.track.overlayState;
          this.refreshOverlaysOnly();
          this.renderSidebar();
          this.onTrace('pdf.highlight.manual', { pageNumber: pageNum, bbox: { x0, y0, x1, y1 } });
          await this.onMutated(payload);
        }
      };

      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
    });
  }

  applyZoomToFrames() {
    for (const { frameEl, baseWidthPx } of this.pageElements.values()) {
      frameEl.style.width = `${Math.round(baseWidthPx * this.zoom)}px`;
    }
  }

  async renderPagesWithPdfium() {
    const pagesHost = this.container.querySelector('#pdf-pages-host');
    if (!pagesHost || !this.pdfBytes) return;

    pagesHost.innerHTML = '';
    this.pageElements.clear();

    const pdfium = await getPdfiumModule();
    const wasm = pdfium.pdfium;
    const dataPtr = wasm.wasmExports.malloc(this.pdfBytes.length);
    if (!dataPtr) {
      throw new Error('PDFium WASM out of memory while allocating PDF buffer.');
    }
    wasm.HEAPU8.set(this.pdfBytes, dataPtr);

    const docHandle = pdfium.FPDF_LoadMemDocument(dataPtr, this.pdfBytes.length, '');
    if (!docHandle) {
      wasm.wasmExports.free(dataPtr);
      throw new Error('PDFium failed to load PDF bytes.');
    }

    try {
      const totalPages = pdfium.FPDF_GetPageCount(docHandle);
      const order = this.overlay?.pageOrder?.length
        ? this.overlay.pageOrder.filter((p) => p >= 1 && p <= totalPages)
        : Array.from({ length: totalPages }, (_, i) => i + 1);

      for (const pageNum of order) {
        const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
        if (!pageHandle) continue;

        try {
          const widthPt = pdfium.FPDF_GetPageWidthF(pageHandle);
          const heightPt = pdfium.FPDF_GetPageHeightF(pageHandle);
          const pixelW = Math.max(1, Math.round(widthPt * BASE_DPI_SCALE));
          const pixelH = Math.max(1, Math.round(heightPt * BASE_DPI_SCALE));
          const displayBaseW = Math.max(320, Math.round(widthPt * 1.05));

          const bufSize = pixelW * pixelH * 4;
          const bufPtr = wasm.wasmExports.malloc(bufSize);
          if (!bufPtr) {
            throw new Error(`PDFium WASM out of memory while rendering page ${pageNum}.`);
          }
          const bitmap = pdfium.FPDFBitmap_CreateEx(pixelW, pixelH, FPDF_BITMAP_BGRA, bufPtr, pixelW * 4);
          if (!bitmap) {
            wasm.wasmExports.free(bufPtr);
            throw new Error(`PDFium failed to create bitmap for page ${pageNum}.`);
          }

          try {
            pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, pixelW, pixelH, 0xFFFFFFFF);
            pdfium.FPDF_RenderPageBitmap(
              bitmap,
              pageHandle,
              0,
              0,
              pixelW,
              pixelH,
              0,
              FPDF_ANNOT | FPDF_REVERSE_BYTE_ORDER
            );

            const rgba = new Uint8ClampedArray(wasm.HEAPU8.buffer, bufPtr, bufSize);
            const canvas = document.createElement('canvas');
            canvas.width = pixelW;
            canvas.height = pixelH;
            canvas.className = 'pdf-page-canvas';

            const ctx2d = canvas.getContext('2d');
            ctx2d.putImageData(new ImageData(new Uint8ClampedArray(rgba), pixelW, pixelH), 0, 0);

            const wrapper = document.createElement('div');
            wrapper.className = 'pdf-page-wrapper';
            wrapper.dataset.pageNumber = String(pageNum);

            const caption = document.createElement('div');
            caption.className = 'pdf-page-caption';
            caption.textContent = `第 ${pageNum} / ${totalPages} 页 (${Math.round(widthPt)} × ${Math.round(heightPt)} pt)`;

            const frame = document.createElement('div');
            frame.className = 'pdf-page-frame';
            frame.style.width = `${Math.round(displayBaseW * this.zoom)}px`;

            const overlayLayer = document.createElement('div');
            overlayLayer.className = 'pdf-overlay-layer';

            const focusLayer = document.createElement('div');
            focusLayer.className = 'pdf-focus-layer';

            frame.appendChild(canvas);
            frame.appendChild(overlayLayer);
            frame.appendChild(focusLayer);
            wrapper.appendChild(caption);
            wrapper.appendChild(frame);
            pagesHost.appendChild(wrapper);
            this.bindPageDrawHighlight(frame, pageNum);

            this.pageElements.set(pageNum, {
              wrapperEl: wrapper,
              frameEl: frame,
              overlayEl: overlayLayer,
              focusEl: focusLayer,
              baseWidthPx: displayBaseW
            });
          } finally {
            pdfium.FPDFBitmap_Destroy(bitmap);
            wasm.wasmExports.free(bufPtr);
          }
        } finally {
          pdfium.FPDF_ClosePage(pageHandle);
        }
      }
    } finally {
      pdfium.FPDF_CloseDocument(docHandle);
      wasm.wasmExports.free(dataPtr);
    }
  }

  refreshOverlaysOnly() {
    for (const { overlayEl } of this.pageElements.values()) {
      overlayEl.innerHTML = '';
    }

    const highlights = this.overlay?.highlights ?? [];
    for (const hl of highlights) {
      const entry = this.pageElements.get(hl.pageNumber);
      if (!entry || !hl.bBox && !hl.bbox) continue;
      const b = hl.bbox ?? hl.bBox;

      const box = document.createElement('div');
      box.className = `pdf-hl-box pdf-hl-${hl.kind || 'highlight'}`;
      box.style.left = `${(b.x0 * 100).toFixed(3)}%`;
      box.style.top = `${(b.y0 * 100).toFixed(3)}%`;
      box.style.width = `${Math.max(0.4, (b.x1 - b.x0) * 100).toFixed(3)}%`;
      box.style.height = `${Math.max(0.4, (b.y1 - b.y0) * 100).toFixed(3)}%`;

      const safeColor = sanitizeHexColor(hl.color);
      if (hl.kind === 'underline') {
        box.style.borderBottom = `2px solid ${safeColor}`;
        box.style.background = 'transparent';
      } else {
        box.style.background = hexToRgba(safeColor, 0.34);
        box.style.border = `1px solid ${safeColor}`;
      }

      if (hl.note) {
        box.title = `${hl.author || 'agent'}: ${hl.note}`;
      }
      entry.overlayEl.appendChild(box);
    }
  }

  renderFocusLayer() {
    for (const { focusEl } of this.pageElements.values()) {
      focusEl.innerHTML = '';
    }

    if (!this.focusState) return;
    const entry = this.pageElements.get(this.focusState.pageNumber);
    if (!entry) return;

    const boxes = this.focusState.bboxes ?? [];
    for (const b of boxes) {
      const el = document.createElement('div');
      el.className = 'pdf-reading-box';
      el.style.left = `${(b.x0 * 100).toFixed(3)}%`;
      el.style.top = `${(b.y0 * 100).toFixed(3)}%`;
      el.style.width = `${Math.max(0.5, (b.x1 - b.x0) * 100).toFixed(3)}%`;
      el.style.height = `${Math.max(0.5, (b.y1 - b.y0) * 100).toFixed(3)}%`;
      entry.focusEl.appendChild(el);
    }

    if (this.focusState.statusLabel) {
      const pill = document.createElement('div');
      pill.className = 'pdf-reading-pill';
      pill.textContent = this.focusState.statusLabel;
      entry.focusEl.appendChild(pill);
    }
  }

  renderSidebar() {
    const sideHost = this.container.querySelector('#pdf-side-host');
    if (!sideHost) return;

    const alerts = this.structure?.securityAlerts ?? [];
    const highlights = this.overlay?.highlights ?? [];
    const formEntries = Object.entries(this.overlay?.formFields ?? {});

    const alertsHtml = alerts.length === 0
      ? '<div class="pdf-muted">未检测到隐写或越界文本</div>'
      : alerts.map((a) => `
          <div class="pdf-card pdf-card-alert">
            <div class="pdf-card-head"><strong>⚠ ${escapeHtml(a.reason)}</strong><span>P.${a.pageNumber}</span></div>
            <div class="pdf-card-body">${escapeHtml(a.sampleText)}</div>
          </div>
        `).join('');

    const hlHtml = highlights.length === 0
      ? '<div class="pdf-muted">暂无高亮或批注</div>'
      : highlights.map((h) => `
          <div class="pdf-card clickable" data-jump-page="${h.pageNumber}">
            <div class="pdf-card-head">
              <span class="pdf-dot-swatch" style="background:${sanitizeHexColor(h.color)}"></span>
              <strong>${escapeHtml(h.kind || 'highlight')}</strong>
              <span class="pdf-muted">P.${h.pageNumber} · ${escapeHtml(h.author || '')}</span>
            </div>
            <div class="pdf-card-body">${escapeHtml(h.note || '无附加说明')}</div>
          </div>
        `).join('');

    const formHtml = formEntries.length === 0
      ? '<div class="pdf-muted">暂无表单字段值</div>'
      : formEntries.map(([k, v]) => `
          <div class="pdf-card">
            <div class="pdf-card-head"><strong>${escapeHtml(k)}</strong></div>
            <div class="pdf-card-body">${escapeHtml(v)}</div>
          </div>
        `).join('');

    sideHost.innerHTML = `
      <div class="pdf-section-title">高亮与批注 (${highlights.length})</div>
      <div class="pdf-card-stack">${hlHtml}</div>
      <div class="pdf-section-title" style="margin-top:14px;">安全隐写扫描 (${alerts.length})</div>
      <div class="pdf-card-stack">${alertsHtml}</div>
      <div class="pdf-section-title" style="margin-top:14px;">表单状态 (${formEntries.length})</div>
      <div class="pdf-card-stack">${formHtml}</div>
    `;

    sideHost.querySelectorAll('[data-jump-page]').forEach((card) => {
      card.addEventListener('click', () => {
        const p = Number(card.getAttribute('data-jump-page'));
        if (p) this.scrollToPage(p);
      });
    });
  }

  scrollToPage(pageNumber) {
    const entry = this.pageElements.get(pageNumber);
    entry?.wrapperEl?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }
}
