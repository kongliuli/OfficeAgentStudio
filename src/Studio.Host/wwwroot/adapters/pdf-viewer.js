// src/Studio.Host/wwwroot/adapters/pdf-viewer.js
import { init as initPdfium } from '../vendor/embedpdf/pdfium.browser.mjs';
import { t } from '../i18n.js?v=2.1.1';

const FPDF_BITMAP_BGRA = 4;
const FPDF_ANNOT = 0x01;
const FPDF_REVERSE_BYTE_ORDER = 0x10;
const BASE_DPI_SCALE = 1.5;
const THUMB_DPI_SCALE = 0.28;
const MAX_TEXT_LAYER_PAGES = 50;

const HIGHLIGHT_SWATCHES = [
  { hex: '#FACC15', key: 'pdf.color.yellow' },
  { hex: '#86EFAC', key: 'pdf.color.green' },
  { hex: '#93C5FD', key: 'pdf.color.blue' },
  { hex: '#FDA4AF', key: 'pdf.color.pink' }
];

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
  constructor({ container, workspaceId, branchId, documentId, onTrace, onMutated, onToast }) {
    this.container = container;
    this.workspaceId = workspaceId;
    this.branchId = branchId;
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});
    this.onToast = onToast ?? (() => {});

    this.zoom = 1.0;
    this.activeTool = 'select'; // 'select' | 'highlight' | 'annotate' | 'redact'
    this.activeColor = '#FACC15';
    this.leftNavOpen = true;
    this.leftNavTab = 'thumbnails'; // 'thumbnails' | 'outline'
    this.contextDrawerTab = null; // null | 'annotations' | 'forms' | 'redact' | 'alerts'
    this.currentPage = 1;
    this.selectedHighlightId = null;

    this.pdfBytes = null;
    this.structure = null;
    this.overlay = null;
    this.formInspection = null;
    this.pendingRedactions = []; // [{ id, pageNumber, bBox, label }]
    this.focusState = null;

    this.pageElements = new Map();
    this.thumbElements = new Map();
    this.pageTextBlocks = new Map();
    this.isLoaded = false;
    this._loadSeq = 0;
    this._observer = null;
    this._thumbObserver = null;
    this._pdfSession = null;
    this._renderQueue = Promise.resolve();
    this._selectionBtn = null;
    this._notePopover = null;
  }

  get drawMode() {
    return this.activeTool === 'highlight' || this.activeTool === 'annotate' || this.activeTool === 'redact';
  }

  setDocument(documentId) {
    if (this.documentId !== documentId) {
      this._teardownResources();
      this.documentId = documentId;
      this.pdfBytes = null;
      this.formInspection = null;
      this.pendingRedactions = [];
      this.pageTextBlocks.clear();
      this.selectedHighlightId = null;
      this.currentPage = 1;
      this.isLoaded = false;
    }
  }

  destroy() {
    this._teardownResources();
  }

  _teardownResources() {
    if (this._observer) {
      this._observer.disconnect();
      this._observer = null;
    }
    if (this._thumbObserver) {
      this._thumbObserver.disconnect();
      this._thumbObserver = null;
    }
    this._hideSelectionQuickBtn();
    this._hideNotePopover();
    for (const entry of this.pageElements.values()) {
      if (entry.canvasEl) {
        entry.canvasEl.width = 0;
        entry.canvasEl.height = 0;
      }
      entry.rendered = false;
    }
    for (const entry of this.thumbElements.values()) {
      if (entry.canvasEl) {
        entry.canvasEl.width = 0;
        entry.canvasEl.height = 0;
      }
      entry.rendered = false;
    }
    if (this._pdfSession) {
      const { pdfium, wasm, docHandle, dataPtr } = this._pdfSession;
      this._pdfSession = null;
      try { pdfium.FPDF_CloseDocument(docHandle); } catch { /* ignore */ }
      try { wasm.wasmExports.free(dataPtr); } catch { /* ignore */ }
    }
  }

  async _ensurePdfSession() {
    if (this._pdfSession) return this._pdfSession;
    if (!this.pdfBytes) throw new Error('PDF bytes are not loaded.');

    const pdfium = await getPdfiumModule();
    const wasm = pdfium.pdfium;
    const dataPtr = wasm.wasmExports.malloc(this.pdfBytes.length);
    if (!dataPtr) throw new Error('PDFium WASM out of memory while allocating PDF buffer.');
    wasm.HEAPU8.set(this.pdfBytes, dataPtr);

    const docHandle = pdfium.FPDF_LoadMemDocument(dataPtr, this.pdfBytes.length, '');
    if (!docHandle) {
      wasm.wasmExports.free(dataPtr);
      throw new Error('PDFium failed to load PDF bytes.');
    }

    const totalPages = pdfium.FPDF_GetPageCount(docHandle);
    this._pdfSession = { pdfium, wasm, dataPtr, docHandle, totalPages };
    return this._pdfSession;
  }

  async load(forceReload = false) {
    if (this.isLoaded && !forceReload && this.pdfBytes) {
      this.refreshOverlaysOnly();
      return;
    }

    const mySeq = ++this._loadSeq;
    this._teardownResources();
    this.container.innerHTML = `<div class="pdf-loading">${escapeHtml(t('pdf.loading'))}</div>`;

    try {
      const qs = new URLSearchParams({ documentId: this.documentId });
      const [fileRes, overlayRes, structRes, formRes] = await Promise.all([
        fetch(`/api/pdf/file?${qs}`),
        fetch(`/api/pdf/overlay?${qs}`),
        fetch(`/api/pdf/structure?${qs}`),
        fetch(`/api/pdf/forms?${qs}`)
      ]);

      if (mySeq !== this._loadSeq) return;
      if (!fileRes.ok) {
        throw new Error(t('pdf.loadFailed', { status: fileRes.status }));
      }

      this.pdfBytes = new Uint8Array(await fileRes.arrayBuffer());
      this.overlay = overlayRes.ok ? (await overlayRes.json()).overlay : null;
      this.structure = structRes.ok ? (await structRes.json()).structure : null;
      this.formInspection = formRes.ok ? await formRes.json() : null;
      this.pageTextBlocks.clear();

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

      void this._loadTextLayerBlocks(mySeq);
    } catch (err) {
      if (mySeq !== this._loadSeq) return;
      const msg = err instanceof Error ? err.message : String(err);
      this.container.innerHTML = `<div class="pdf-error">${escapeHtml(msg)}</div>`;
      this.onTrace('pdf.err', { error: msg });
    }
  }

  refreshLocale() {
    if (!this.isLoaded) return;
    void this.renderShellAndPages();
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
      this.renderContextDrawer();
      this.updateThumbBadges();
      this.updateToolbarBadges();
    }
    if (focusPage) {
      this.scrollToPage(focusPage);
    }
  }

  async exportBakedPdf() {
    const res = await fetch('/api/pdf/export-baked', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ documentId: this.documentId })
    });
    const data = await res.json();
    if (!res.ok) {
      const msg = data.error || `HTTP ${res.status}`;
      this.onToast(t('wb.toast.failed', { error: msg }), 'error');
      throw new Error(msg);
    }
    this.onTrace('pdf.export_baked', data);
    this.onToast(t('pdf.tool.bakedDone', {
      highlights: data.appliedHighlights ?? 0,
      forms: data.appliedFormFields ?? 0
    }), 'success');
    if (data.downloadUrl) {
      const link = document.createElement('a');
      link.href = data.downloadUrl;
      link.download = `${this.documentId}.baked.pdf`;
      document.body.appendChild(link);
      link.click();
      link.remove();
    }
    return data;
  }

  async renderPageImageForRpc({ page_number = 1, crop_bbox = null, scale = 1.5 } = {}) {
    const pageNum = Math.max(1, Math.floor(Number(page_number) || 1));
    const clampedScale = Math.max(0.5, Math.min(3.0, Number(scale) || BASE_DPI_SCALE));

    try {
      if (!this.isLoaded || !this.pdfBytes) {
        await this.load();
      }
      const session = await this._ensurePdfSession();
      if (pageNum < 1 || pageNum > session.totalPages) {
        return {
          status: 'error',
          page_number: pageNum,
          fallback_hint: `Page ${pageNum} is out of range (1..${session.totalPages}).`
        };
      }

      return await this._enqueueRender(async () => {
        const { pdfium, wasm, docHandle } = session;
        const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
        if (!pageHandle) throw new Error(`PDFium failed to open page ${pageNum}.`);

        const fullCanvas = document.createElement('canvas');
        const cropCanvas = document.createElement('canvas');
        try {
          const widthPt = pdfium.FPDF_GetPageWidthF(pageHandle);
          const heightPt = pdfium.FPDF_GetPageHeightF(pageHandle);
          const pixelW = Math.max(1, Math.round(widthPt * clampedScale));
          const pixelH = Math.max(1, Math.round(heightPt * clampedScale));
          this._renderHandleToCanvas(pdfium, wasm, pageHandle, fullCanvas, pixelW, pixelH);

          let targetCanvas = fullCanvas;
          let outW = pixelW;
          let outH = pixelH;

          if (crop_bbox && typeof crop_bbox === 'object') {
            const x0 = Math.max(0, Math.min(1, Number(crop_bbox.x0 ?? 0)));
            const y0 = Math.max(0, Math.min(1, Number(crop_bbox.y0 ?? 0)));
            const x1 = Math.max(0, Math.min(1, Number(crop_bbox.x1 ?? 1)));
            const y1 = Math.max(0, Math.min(1, Number(crop_bbox.y1 ?? 1)));
            const sx = Math.floor(Math.min(x0, x1) * pixelW);
            const sy = Math.floor(Math.min(y0, y1) * pixelH);
            const sw = Math.max(1, Math.round(Math.abs(x1 - x0) * pixelW));
            const sh = Math.max(1, Math.round(Math.abs(y1 - y0) * pixelH));
            cropCanvas.width = sw;
            cropCanvas.height = sh;
            const cctx = cropCanvas.getContext('2d');
            cctx.drawImage(fullCanvas, sx, sy, sw, sh, 0, 0, sw, sh);
            targetCanvas = cropCanvas;
            outW = sw;
            outH = sh;
          }

          const dataUrl = targetCanvas.toDataURL('image/png');
          const commaIdx = dataUrl.indexOf(',');
          const imageBase64 = commaIdx >= 0 ? dataUrl.slice(commaIdx + 1) : dataUrl;

          return {
            status: 'ok',
            page_number: pageNum,
            image_base64: imageBase64,
            mime_type: 'image/png',
            width_px: outW,
            height_px: outH
          };
        } finally {
          fullCanvas.width = 0;
          fullCanvas.height = 0;
          cropCanvas.width = 0;
          cropCanvas.height = 0;
          pdfium.FPDF_ClosePage(pageHandle);
        }
      });
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      return { status: 'error', page_number: pageNum, fallback_hint: msg };
    }
  }

  async renderShellAndPages() {
    const pageCount = this.structure?.pageCount ?? this.overlay?.pageCount ?? 1;
    const zoomPct = Math.round(this.zoom * 100);
    const hlCount = this.overlay?.highlights?.length ?? 0;
    const alertCount = this.structure?.securityAlerts?.length ?? 0;
    const formCount = Math.max(
      this.formInspection?.fields?.length ?? 0,
      Object.keys(this.overlay?.formFields ?? {}).length
    );
    const redactCount = this.pendingRedactions.length;

    const swatchesHtml = HIGHLIGHT_SWATCHES.map((sw) => `
      <button
        type="button"
        class="pdf-swatch-btn${this.activeColor === sw.hex ? ' active' : ''}"
        data-pdf-color="${sw.hex}"
        title="${escapeHtml(t(sw.key))}"
        style="background:${sw.hex};"
      ></button>
    `).join('');

    const gridClasses = [
      'pdf-workbench-grid',
      this.leftNavOpen ? 'has-left-nav' : '',
      this.contextDrawerTab ? 'has-context-drawer' : ''
    ].filter(Boolean).join(' ');

    this.container.innerHTML = `
      <div class="pdf-shell">
        <div class="pdf-action-bar">
          <div class="pdf-action-group">
            <button type="button" class="btn-pdf${this.leftNavOpen ? ' active' : ''}" id="btn-pdf-left-toggle" aria-pressed="${this.leftNavOpen ? 'true' : 'false'}" title="${escapeHtml(t('pdf.nav.toggle'))}">☰</button>
            <span class="pdf-bar-sep"></span>
            <button type="button" class="btn-pdf${this.activeTool === 'select' && !this.contextDrawerTab ? ' active' : ''}" data-pdf-tool="select" aria-pressed="${this.activeTool === 'select' && !this.contextDrawerTab ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.selectTitle'))}">${escapeHtml(t('pdf.tool.select'))}</button>
            <button type="button" class="btn-pdf${this.activeTool === 'highlight' ? ' active' : ''}" data-pdf-tool="highlight" aria-pressed="${this.activeTool === 'highlight' ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.highlightTitle'))}">${escapeHtml(t('pdf.tool.highlight'))}</button>
            <span class="pdf-swatch-group">${swatchesHtml}</span>
            <button type="button" class="btn-pdf${this.activeTool === 'annotate' || this.contextDrawerTab === 'annotations' ? ' active' : ''}" data-pdf-tool="annotate" aria-pressed="${this.activeTool === 'annotate' || this.contextDrawerTab === 'annotations' ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.annotateTitle'))}">
              <span class="pdf-btn-label">${escapeHtml(t('pdf.tool.annotate'))}</span>
              <span class="pdf-count-pill" id="pdf-hl-count">${hlCount}</span>
            </button>
            <button type="button" class="btn-pdf${this.contextDrawerTab === 'forms' ? ' active' : ''}" id="btn-pdf-forms" aria-pressed="${this.contextDrawerTab === 'forms' ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.formTitle'))}">
              <span class="pdf-btn-label">${escapeHtml(t('pdf.tool.form'))}</span>
              ${formCount > 0 ? `<span class="pdf-count-pill">${formCount}</span>` : ''}
            </button>
            <button type="button" class="btn-pdf${this.activeTool === 'redact' || this.contextDrawerTab === 'redact' ? ' active' : ''}" data-pdf-tool="redact" aria-pressed="${this.activeTool === 'redact' || this.contextDrawerTab === 'redact' ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.redactTitle'))}">
              <span class="pdf-btn-label">${escapeHtml(t('pdf.tool.redact'))}</span>
              ${redactCount > 0 ? `<span class="pdf-count-pill warn" id="pdf-redact-count">${redactCount}</span>` : `<span class="pdf-count-pill warn" id="pdf-redact-count" hidden>0</span>`}
            </button>
          </div>

          <div class="pdf-action-group">
            <button type="button" class="btn-pdf" id="btn-pdf-prev-page" title="${escapeHtml(t('pdf.tool.prevPage'))}">‹</button>
            <span class="pdf-page-indicator" id="pdf-page-indicator">${escapeHtml(t('pdf.pageCounter', { cur: this.currentPage, total: pageCount }))}</span>
            <button type="button" class="btn-pdf" id="btn-pdf-next-page" title="${escapeHtml(t('pdf.tool.nextPage'))}">›</button>
            <span class="pdf-bar-sep"></span>
            <button type="button" class="btn-pdf" data-pdf-zoom="out" title="${escapeHtml(t('pdf.tool.zoomOut'))}">−</button>
            <span class="pdf-zoom-label">${zoomPct}%</span>
            <button type="button" class="btn-pdf" data-pdf-zoom="in" title="${escapeHtml(t('pdf.tool.zoomIn'))}">+</button>
            <button type="button" class="btn-pdf" data-pdf-zoom="reset" title="${escapeHtml(t('pdf.tool.zoomReset'))}">100%</button>
            ${alertCount > 0 ? `<button type="button" class="btn-pdf pdf-alert-btn${this.contextDrawerTab === 'alerts' ? ' active' : ''}" id="btn-pdf-alerts" aria-pressed="${this.contextDrawerTab === 'alerts' ? 'true' : 'false'}" title="${escapeHtml(t('pdf.tool.alerts'))}">⚠ ${alertCount}</button>` : ''}
            <button type="button" class="btn-pdf pdf-baked-btn" id="btn-pdf-export-baked" title="${escapeHtml(t('pdf.tool.exportBakedTitle'))}">${escapeHtml(t('pdf.tool.exportBaked'))}</button>
          </div>
        </div>

        <div class="${gridClasses}" id="pdf-body-grid">
          <aside class="pdf-left-nav${this.leftNavOpen ? '' : ' hidden'}" id="pdf-left-nav">
            <div class="pdf-left-tabs" role="tablist">
              <button type="button" class="pdf-left-tab${this.leftNavTab === 'thumbnails' ? ' active' : ''}" data-pdf-nav-tab="thumbnails">${escapeHtml(t('pdf.nav.thumbnails'))}</button>
              <button type="button" class="pdf-left-tab${this.leftNavTab === 'outline' ? ' active' : ''}" data-pdf-nav-tab="outline">${escapeHtml(t('pdf.nav.outline'))}</button>
            </div>
            <div class="pdf-left-body" id="pdf-thumbs-host"${this.leftNavTab === 'thumbnails' ? '' : ' hidden'}></div>
            <div class="pdf-left-body" id="pdf-outline-host"${this.leftNavTab === 'outline' ? '' : ' hidden'}></div>
          </aside>

          <div class="pdf-scroll-stage" id="pdf-pages-host"></div>

          <aside class="pdf-context-drawer${this.contextDrawerTab ? '' : ' hidden'}" id="pdf-side-host"></aside>
        </div>
      </div>
    `;

    this.bindToolbarEvents();
    this.renderOutline();
    this.renderContextDrawer();
    await this.setupLazyPageFrames();
    this.setupThumbnailsRail();
    this.refreshOverlaysOnly();
    this.renderFocusLayer();
  }

  _syncGridClasses() {
    const grid = this.container.querySelector('#pdf-body-grid');
    const leftNav = this.container.querySelector('#pdf-left-nav');
    const drawer = this.container.querySelector('#pdf-side-host');
    grid?.classList.toggle('has-left-nav', this.leftNavOpen);
    grid?.classList.toggle('has-context-drawer', Boolean(this.contextDrawerTab));
    leftNav?.classList.toggle('hidden', !this.leftNavOpen);
    drawer?.classList.toggle('hidden', !this.contextDrawerTab);
  }

  _syncToolbarStates() {
    const isAnnotate = this.activeTool === 'annotate' || this.contextDrawerTab === 'annotations';
    const isRedact = this.activeTool === 'redact' || this.contextDrawerTab === 'redact';
    const isForms = this.contextDrawerTab === 'forms';
    const isAlerts = this.contextDrawerTab === 'alerts';
    const isHighlight = this.activeTool === 'highlight' && !isForms && !isAlerts;
    const isSelect = this.activeTool === 'select' && !isAnnotate && !isRedact && !isForms && !isAlerts;

    const setBtn = (el, pressed) => {
      if (!el) return;
      el.classList.toggle('active', Boolean(pressed));
      el.setAttribute('aria-pressed', pressed ? 'true' : 'false');
    };

    setBtn(this.container.querySelector('#btn-pdf-left-toggle'), this.leftNavOpen);
    setBtn(this.container.querySelector('[data-pdf-tool="select"]'), isSelect);
    setBtn(this.container.querySelector('[data-pdf-tool="highlight"]'), isHighlight);
    setBtn(this.container.querySelector('[data-pdf-tool="annotate"]'), isAnnotate);
    setBtn(this.container.querySelector('#btn-pdf-forms'), isForms);
    setBtn(this.container.querySelector('[data-pdf-tool="redact"]'), isRedact);
    setBtn(this.container.querySelector('#btn-pdf-alerts'), isAlerts);

    for (const { frameEl } of this.pageElements.values()) {
      frameEl.classList.toggle('draw-mode', this.drawMode);
      frameEl.classList.toggle('redact-mode', this.activeTool === 'redact');
    }
  }

  _setActiveTool(tool) {
    this.activeTool = tool;
    if (tool === 'annotate') {
      this.contextDrawerTab = 'annotations';
    } else if (tool === 'redact') {
      this.contextDrawerTab = 'redact';
    } else if (this.contextDrawerTab === 'annotations' || this.contextDrawerTab === 'redact' || this.contextDrawerTab === 'forms') {
      this.contextDrawerTab = null;
    }
    this._syncToolbarStates();
    this._syncGridClasses();
    this.renderContextDrawer();
  }

  updateToolbarBadges() {
    const hlBadge = this.container.querySelector('#pdf-hl-count');
    if (hlBadge) hlBadge.textContent = String(this.overlay?.highlights?.length ?? 0);
    const redactBadge = this.container.querySelector('#pdf-redact-count');
    if (redactBadge) {
      redactBadge.textContent = String(this.pendingRedactions.length);
      redactBadge.hidden = this.pendingRedactions.length === 0;
    }
  }

  _updatePageIndicator() {
    const total = this.structure?.pageCount ?? this.overlay?.pageCount ?? this.pageElements.size ?? 1;
    const ind = this.container.querySelector('#pdf-page-indicator');
    if (ind) ind.textContent = t('pdf.pageCounter', { cur: this.currentPage, total });
    this.container.querySelectorAll('.pdf-thumb-card').forEach((card) => {
      card.classList.toggle('active', Number(card.dataset.thumbPage) === this.currentPage);
    });
  }

  _syncCurrentPageFromScroll(pagesHost) {
    if (!pagesHost || this.pageElements.size === 0) return;
    const hostRect = pagesHost.getBoundingClientRect();
    if (hostRect.height <= 0) return;
    let bestPage = this.currentPage;
    let bestOverlap = -1;
    for (const [pageNum, entry] of this.pageElements.entries()) {
      const r = entry.wrapperEl.getBoundingClientRect();
      const overlap = Math.max(0, Math.min(r.bottom, hostRect.bottom) - Math.max(r.top, hostRect.top));
      if (overlap > bestOverlap) {
        bestOverlap = overlap;
        bestPage = pageNum;
      }
    }
    if (bestOverlap > 0 && bestPage !== this.currentPage) {
      this.currentPage = bestPage;
      this._updatePageIndicator();
    }
  }

  bindToolbarEvents() {
    this.container.querySelector('#btn-pdf-left-toggle')?.addEventListener('click', () => {
      this.leftNavOpen = !this.leftNavOpen;
      this._syncToolbarStates();
      this._syncGridClasses();
    });

    this.container.querySelectorAll('[data-pdf-nav-tab]').forEach((tabBtn) => {
      tabBtn.addEventListener('click', () => {
        const nextTab = tabBtn.getAttribute('data-pdf-nav-tab');
        if (!nextTab) return;
        this.leftNavTab = nextTab;
        this.container.querySelectorAll('[data-pdf-nav-tab]').forEach((b) => {
          b.classList.toggle('active', b.getAttribute('data-pdf-nav-tab') === nextTab);
        });
        const thumbsHost = this.container.querySelector('#pdf-thumbs-host');
        const outlineHost = this.container.querySelector('#pdf-outline-host');
        if (thumbsHost) thumbsHost.hidden = nextTab !== 'thumbnails';
        if (outlineHost) outlineHost.hidden = nextTab !== 'outline';
      });
    });

    this.container.querySelectorAll('[data-pdf-tool]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const tool = btn.getAttribute('data-pdf-tool');
        if (!tool) return;
        if (tool === 'annotate' && this.activeTool === 'annotate' && this.contextDrawerTab === 'annotations') {
          this.contextDrawerTab = null;
          this._syncGridClasses();
          this._setActiveTool('select');
          return;
        }
        if (tool === 'redact' && this.activeTool === 'redact' && this.contextDrawerTab === 'redact') {
          this.contextDrawerTab = null;
          this._syncGridClasses();
          this._setActiveTool('select');
          return;
        }
        this._setActiveTool(tool);
      });
    });

    this.container.querySelectorAll('[data-pdf-color]').forEach((btn) => {
      btn.addEventListener('click', () => {
        this.activeColor = sanitizeHexColor(btn.getAttribute('data-pdf-color'));
        this.container.querySelectorAll('[data-pdf-color]').forEach((b) => {
          b.classList.toggle('active', b.getAttribute('data-pdf-color') === this.activeColor);
        });
        if (this.activeTool === 'select') {
          this._setActiveTool('highlight');
        }
      });
    });

    this.container.querySelector('#btn-pdf-forms')?.addEventListener('click', () => {
      const opening = this.contextDrawerTab !== 'forms';
      this.contextDrawerTab = opening ? 'forms' : null;
      if (opening && (this.activeTool === 'annotate' || this.activeTool === 'redact')) {
        this.activeTool = 'select';
      }
      this._syncToolbarStates();
      this._syncGridClasses();
      this.renderContextDrawer();
    });

    this.container.querySelector('#btn-pdf-alerts')?.addEventListener('click', () => {
      const opening = this.contextDrawerTab !== 'alerts';
      this.contextDrawerTab = opening ? 'alerts' : null;
      if (opening && (this.activeTool === 'annotate' || this.activeTool === 'redact')) {
        this.activeTool = 'select';
      }
      this._syncToolbarStates();
      this._syncGridClasses();
      this.renderContextDrawer();
    });

    const exportBtn = this.container.querySelector('#btn-pdf-export-baked');
    exportBtn?.addEventListener('click', async () => {
      exportBtn.disabled = true;
      const oldText = exportBtn.textContent;
      exportBtn.textContent = t('pdf.tool.baking');
      try {
        await this.exportBakedPdf();
      } catch {
        /* toast already emitted */
      } finally {
        exportBtn.disabled = false;
        exportBtn.textContent = oldText;
      }
    });

    this.container.querySelector('#btn-pdf-prev-page')?.addEventListener('click', () => {
      const target = Math.max(1, this.currentPage - 1);
      this.scrollToPage(target);
    });
    this.container.querySelector('#btn-pdf-next-page')?.addEventListener('click', () => {
      const maxPage = this.structure?.pageCount ?? this.overlay?.pageCount ?? this.pageElements.size ?? 1;
      const target = Math.min(maxPage, this.currentPage + 1);
      this.scrollToPage(target);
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

  renderOutline() {
    const host = this.container.querySelector('#pdf-outline-host');
    if (!host) return;

    const bookmarks = this.structure?.bookmarks ?? [];
    if (bookmarks.length === 0) {
      host.innerHTML = `<div class="pdf-muted pdf-nav-empty">${escapeHtml(t('pdf.nav.noBookmarks'))}</div>`;
      return;
    }

    const itemsHtml = bookmarks.map((b) => {
      const indent = Math.min(48, Math.max(0, (Number(b.level) || 0) * 12));
      const pageNum = Number(b.pageNumber) || 0;
      return `
        <button type="button" class="pdf-outline-item" data-outline-page="${pageNum}" style="padding-left:${8 + indent}px">
          <span class="pdf-outline-title">${escapeHtml(b.title)}</span>
          ${pageNum > 0 ? `<span class="pdf-muted">P.${pageNum}</span>` : ''}
        </button>
      `;
    }).join('');

    host.innerHTML = `<div class="pdf-outline-list">${itemsHtml}</div>`;
    host.querySelectorAll('[data-outline-page]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const p = Number(btn.getAttribute('data-outline-page'));
        if (p > 0) this.scrollToPage(p);
      });
    });
  }

  setupThumbnailsRail() {
    const thumbsHost = this.container.querySelector('#pdf-thumbs-host');
    if (!thumbsHost) return;

    thumbsHost.innerHTML = '';
    this.thumbElements.clear();
    if (this._thumbObserver) {
      this._thumbObserver.disconnect();
      this._thumbObserver = null;
    }

    const hlByPage = new Map();
    for (const h of (this.overlay?.highlights ?? [])) {
      hlByPage.set(h.pageNumber, (hlByPage.get(h.pageNumber) ?? 0) + 1);
    }

    for (const [pageNum, entry] of this.pageElements.entries()) {
      const card = document.createElement('button');
      card.type = 'button';
      card.className = `pdf-thumb-card${pageNum === this.currentPage ? ' active' : ''}`;
      card.dataset.thumbPage = String(pageNum);

      const frame = document.createElement('div');
      frame.className = 'pdf-thumb-frame';
      frame.style.aspectRatio = `${entry.widthPt} / ${entry.heightPt}`;

      const canvas = document.createElement('canvas');
      canvas.className = 'pdf-thumb-canvas';
      frame.appendChild(canvas);

      const meta = document.createElement('div');
      meta.className = 'pdf-thumb-meta';
      const hlCount = hlByPage.get(pageNum) ?? 0;
      meta.innerHTML = `
        <span>${escapeHtml(t('pdf.nav.pageLabel', { n: pageNum }))}</span>
        <span class="pdf-thumb-hl-badge" data-thumb-hl="${pageNum}"${hlCount > 0 ? '' : ' hidden'}>${hlCount}</span>
      `;

      card.append(frame, meta);
      card.addEventListener('click', () => this.scrollToPage(pageNum));
      thumbsHost.appendChild(card);

      this.thumbElements.set(pageNum, {
        cardEl: card,
        canvasEl: canvas,
        widthPt: entry.widthPt,
        heightPt: entry.heightPt,
        rendered: false
      });
    }

    this._thumbObserver = new IntersectionObserver(
      (entries) => {
        for (const io of entries) {
          if (!io.isIntersecting) continue;
          const p = Number(io.target.dataset.thumbPage);
          void this._renderThumbCanvas(p);
        }
      },
      { root: thumbsHost, rootMargin: '200px 0px' }
    );

    for (const entry of this.thumbElements.values()) {
      this._thumbObserver.observe(entry.cardEl);
    }

    // Eagerly render first 4 thumbnails
    let count = 0;
    for (const p of this.thumbElements.keys()) {
      if (count++ >= 4) break;
      void this._renderThumbCanvas(p);
    }
  }

  updateThumbBadges() {
    const hlByPage = new Map();
    for (const h of (this.overlay?.highlights ?? [])) {
      hlByPage.set(h.pageNumber, (hlByPage.get(h.pageNumber) ?? 0) + 1);
    }
    this.container.querySelectorAll('[data-thumb-hl]').forEach((badge) => {
      const p = Number(badge.getAttribute('data-thumb-hl'));
      const c = hlByPage.get(p) ?? 0;
      badge.textContent = String(c);
      badge.hidden = c === 0;
    });
  }

  async _renderThumbCanvas(pageNum) {
    const entry = this.thumbElements.get(pageNum);
    if (!entry || entry.rendered || !this._pdfSession) return;
    await this._enqueueRender(async () => {
      if (!this._pdfSession || entry.rendered) return;
      const { pdfium, wasm, docHandle } = this._pdfSession;
      const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
      if (!pageHandle) return;
      try {
        const pixelW = Math.max(40, Math.round(entry.widthPt * THUMB_DPI_SCALE));
        const pixelH = Math.max(50, Math.round(entry.heightPt * THUMB_DPI_SCALE));
        this._renderHandleToCanvas(pdfium, wasm, pageHandle, entry.canvasEl, pixelW, pixelH);
        entry.rendered = true;
      } finally {
        pdfium.FPDF_ClosePage(pageHandle);
      }
    });
  }

  bindPageDrawHighlight(frameEl, pageNum) {
    frameEl.addEventListener('mousedown', (e) => {
      if (!this.drawMode || e.button !== 0) return;
      e.preventDefault();
      this._hideNotePopover();

      const rect = frameEl.getBoundingClientRect();
      const startX = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      const startY = Math.max(0, Math.min(1, (e.clientY - rect.top) / rect.height));

      const marquee = document.createElement('div');
      marquee.className = this.activeTool === 'redact' ? 'pdf-marquee-box redact' : 'pdf-marquee-box';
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

      const onUp = async (upEv) => {
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
        marquee.remove();

        const x0 = Number(Math.min(startX, curX).toFixed(4));
        const y0 = Number(Math.min(startY, curY).toFixed(4));
        const x1 = Number(Math.max(startX, curX).toFixed(4));
        const y1 = Number(Math.max(startY, curY).toFixed(4));
        if (x1 - x0 < 0.015 || y1 - y0 < 0.01) return;

        if (this.activeTool === 'redact') {
          this.pendingRedactions.push({
            id: `rd-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
            pageNumber: pageNum,
            bBox: { x0, y0, x1, y1 },
            label: ''
          });
          this.contextDrawerTab = 'redact';
          this._syncGridClasses();
          this.refreshOverlaysOnly();
          this.renderContextDrawer();
          this.updateToolbarBadges();
          return;
        }

        if (this.activeTool === 'annotate') {
          this._showNotePopover(upEv.clientX, upEv.clientY, pageNum, { x0, y0, x1, y1 }, 'annotation');
        } else {
          await this._createHighlight(pageNum, { x0, y0, x1, y1 }, '', 'highlight');
        }
      };

      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
    });

    frameEl.addEventListener('mouseup', () => {
      if (this.drawMode) return;
      const sel = window.getSelection();
      if (!sel || sel.isCollapsed || !sel.toString().trim()) {
        this._hideSelectionQuickBtn();
        return;
      }

      const range = sel.rangeCount > 0 ? sel.getRangeAt(0) : null;
      if (!range || !frameEl.contains(range.commonAncestorContainer)) {
        this._hideSelectionQuickBtn();
        return;
      }

      const selRect = range.getBoundingClientRect();
      const frameRect = frameEl.getBoundingClientRect();
      if (selRect.width < 2 || selRect.height < 2) return;

      const bbox = {
        x0: Number(Math.max(0, Math.min(1, (selRect.left - frameRect.left) / frameRect.width)).toFixed(4)),
        y0: Number(Math.max(0, Math.min(1, (selRect.top - frameRect.top) / frameRect.height)).toFixed(4)),
        x1: Number(Math.max(0, Math.min(1, (selRect.right - frameRect.left) / frameRect.width)).toFixed(4)),
        y1: Number(Math.max(0, Math.min(1, (selRect.bottom - frameRect.top) / frameRect.height)).toFixed(4))
      };

      this._showSelectionQuickBtn(selRect, pageNum, bbox, sel.toString().trim());
    });
  }

  _showNotePopover(clientX, clientY, pageNum, bbox, kind) {
    this._hideNotePopover();
    const pop = document.createElement('div');
    pop.className = 'pdf-note-popover';
    const left = Math.max(12, Math.min(window.innerWidth - 280, clientX - 120));
    const top = Math.max(60, Math.min(window.innerHeight - 140, clientY + 8));
    pop.style.left = `${left}px`;
    pop.style.top = `${top}px`;

    pop.innerHTML = `
      <textarea class="pdf-note-input" rows="2" placeholder="${escapeHtml(t('pdf.popover.notePlaceholder'))}"></textarea>
      <div class="pdf-note-actions">
        <button type="button" class="soft-btn" data-pop="cancel">${escapeHtml(t('common.cancel'))}</button>
        <button type="button" class="primary-btn" data-pop="confirm">${escapeHtml(kind === 'annotation' ? t('pdf.popover.confirmAnnotate') : t('pdf.popover.confirmHighlight'))}</button>
      </div>
    `;

    const input = pop.querySelector('.pdf-note-input');
    pop.querySelector('[data-pop="cancel"]')?.addEventListener('click', () => this._hideNotePopover());
    pop.querySelector('[data-pop="confirm"]')?.addEventListener('click', async () => {
      const note = input?.value?.trim() || '';
      this._hideNotePopover();
      await this._createHighlight(pageNum, bbox, note, kind);
    });

    document.body.appendChild(pop);
    this._notePopover = pop;
    input?.focus();
  }

  _hideNotePopover() {
    if (this._notePopover) {
      this._notePopover.remove();
      this._notePopover = null;
    }
  }

  _showSelectionQuickBtn(selRect, pageNum, bbox, snippet) {
    this._hideSelectionQuickBtn();
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'pdf-quick-hl-btn';
    btn.textContent = t('pdf.quickHighlight');
    btn.style.left = `${Math.max(8, Math.round(selRect.left + selRect.width / 2 - 36))}px`;
    btn.style.top = `${Math.max(8, Math.round(selRect.top - 32))}px`;
    btn.addEventListener('mousedown', (e) => e.preventDefault());
    btn.addEventListener('click', async () => {
      this._hideSelectionQuickBtn();
      window.getSelection()?.removeAllRanges();
      const note = snippet.length > 60 ? `${snippet.slice(0, 60)}...` : snippet;
      await this._createHighlight(pageNum, bbox, note, 'highlight');
    });
    document.body.appendChild(btn);
    this._selectionBtn = btn;
  }

  _hideSelectionQuickBtn() {
    if (this._selectionBtn) {
      this._selectionBtn.remove();
      this._selectionBtn = null;
    }
  }

  async _createHighlight(pageNum, bbox, note, kind = 'highlight') {
    const res = await fetch('/api/pdf/highlights', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        pageNumber: pageNum,
        bbox,
        kind,
        color: this.activeColor,
        note,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (res.ok && payload.track?.overlayState) {
      this.overlay = payload.track.overlayState;
      this.refreshOverlaysOnly();
      this.renderContextDrawer();
      this.updateThumbBadges();
      this.updateToolbarBadges();
      this.onTrace('pdf.highlight.manual', { pageNumber: pageNum, bbox, kind });
      this.onToast(t('wb.toast.saved'), 'success');
      await this.onMutated(payload);
    } else if (!res.ok) {
      this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
    }
  }

  async deleteHighlight(highlightId) {
    if (!highlightId) return;
    const qs = new URLSearchParams({
      workspaceId: this.workspaceId,
      branchId: this.branchId,
      documentId: this.documentId,
      highlightId
    });
    const res = await fetch(`/api/pdf/overlay/highlight?${qs}`, { method: 'DELETE' });
    const payload = await res.json();
    if (!res.ok) {
      this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
      return;
    }
    if (payload.track?.overlayState) {
      this.overlay = payload.track.overlayState;
      if (this.selectedHighlightId === highlightId) this.selectedHighlightId = null;
      this.refreshOverlaysOnly();
      this.renderContextDrawer();
      this.updateThumbBadges();
      this.updateToolbarBadges();
      this.onTrace('pdf.highlight.deleted', { highlightId });
      await this.onMutated(payload);
    }
  }

  applyZoomToFrames() {
    for (const { frameEl, baseWidthPx } of this.pageElements.values()) {
      frameEl.style.width = `${Math.round(baseWidthPx * this.zoom)}px`;
    }
  }

  _enqueueRender(task) {
    const next = this._renderQueue.then(task, task);
    this._renderQueue = next.catch(() => {});
    return next;
  }

  _renderHandleToCanvas(pdfium, wasm, pageHandle, canvas, pixelW, pixelH) {
    const bufSize = pixelW * pixelH * 4;
    const bufPtr = wasm.wasmExports.malloc(bufSize);
    if (!bufPtr) throw new Error(`PDFium WASM out of memory while allocating ${pixelW}x${pixelH} bitmap.`);
    const bitmap = pdfium.FPDFBitmap_CreateEx(pixelW, pixelH, FPDF_BITMAP_BGRA, bufPtr, pixelW * 4);
    if (!bitmap) {
      wasm.wasmExports.free(bufPtr);
      throw new Error('PDFium failed to create page bitmap.');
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
      canvas.width = pixelW;
      canvas.height = pixelH;
      const ctx2d = canvas.getContext('2d');
      ctx2d.putImageData(new ImageData(new Uint8ClampedArray(rgba), pixelW, pixelH), 0, 0);
    } finally {
      pdfium.FPDFBitmap_Destroy(bitmap);
      wasm.wasmExports.free(bufPtr);
    }
  }

  async _renderPageCanvas(pageNum) {
    const entry = this.pageElements.get(pageNum);
    if (!entry || entry.rendered || !this._pdfSession) return;

    await this._enqueueRender(async () => {
      if (!this._pdfSession || entry.rendered || !entry.isVisible) return;
      const { pdfium, wasm, docHandle } = this._pdfSession;
      const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
      if (!pageHandle) return;
      try {
        const pixelW = Math.max(1, Math.round(entry.widthPt * BASE_DPI_SCALE));
        const pixelH = Math.max(1, Math.round(entry.heightPt * BASE_DPI_SCALE));
        this._renderHandleToCanvas(pdfium, wasm, pageHandle, entry.canvasEl, pixelW, pixelH);
        entry.rendered = true;
      } finally {
        pdfium.FPDF_ClosePage(pageHandle);
      }
    });
  }

  _releasePageCanvas(pageNum) {
    const entry = this.pageElements.get(pageNum);
    if (!entry || !entry.rendered) return;
    entry.canvasEl.width = 0;
    entry.canvasEl.height = 0;
    entry.rendered = false;
  }

  async setupLazyPageFrames() {
    const pagesHost = this.container.querySelector('#pdf-pages-host');
    if (!pagesHost || !this.pdfBytes) return;

    pagesHost.innerHTML = '';
    this.pageElements.clear();

    const session = await this._ensurePdfSession();
    const { pdfium, docHandle, totalPages } = session;
    const order = this.overlay?.pageOrder?.length
      ? this.overlay.pageOrder.filter((p) => p >= 1 && p <= totalPages)
      : Array.from({ length: totalPages }, (_, i) => i + 1);

    for (const pageNum of order) {
      const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
      if (!pageHandle) continue;

      let widthPt = 595;
      let heightPt = 842;
      try {
        widthPt = pdfium.FPDF_GetPageWidthF(pageHandle) || 595;
        heightPt = pdfium.FPDF_GetPageHeightF(pageHandle) || 842;
      } finally {
        pdfium.FPDF_ClosePage(pageHandle);
      }

      const displayBaseW = Math.max(360, Math.round(widthPt * 1.1));
      const wrapper = document.createElement('div');
      wrapper.className = 'pdf-page-wrapper';
      wrapper.dataset.pageNumber = String(pageNum);

      const caption = document.createElement('div');
      caption.className = 'pdf-page-caption';
      caption.textContent = t('pdf.pageCaption', {
        cur: pageNum,
        total: totalPages,
        w: Math.round(widthPt),
        h: Math.round(heightPt)
      });

      const frame = document.createElement('div');
      frame.className = `pdf-page-frame${this.drawMode ? ' draw-mode' : ''}${this.activeTool === 'redact' ? ' redact-mode' : ''}`;
      frame.style.width = `${Math.round(displayBaseW * this.zoom)}px`;
      frame.style.aspectRatio = `${widthPt} / ${heightPt}`;

      const canvas = document.createElement('canvas');
      canvas.className = 'pdf-page-canvas';

      const textLayer = document.createElement('div');
      textLayer.className = 'pdf-text-layer';

      const overlayLayer = document.createElement('div');
      overlayLayer.className = 'pdf-overlay-layer';

      const focusLayer = document.createElement('div');
      focusLayer.className = 'pdf-focus-layer';

      frame.append(canvas, textLayer, overlayLayer, focusLayer);
      wrapper.append(caption, frame);
      pagesHost.appendChild(wrapper);
      this.bindPageDrawHighlight(frame, pageNum);

      this.pageElements.set(pageNum, {
        wrapperEl: wrapper,
        frameEl: frame,
        canvasEl: canvas,
        textLayerEl: textLayer,
        overlayEl: overlayLayer,
        focusEl: focusLayer,
        widthPt,
        heightPt,
        baseWidthPx: displayBaseW,
        rendered: false,
        isVisible: false
      });
    }

    this._observer = new IntersectionObserver(
      (entries) => {
        for (const ioEntry of entries) {
          const pageNum = Number(ioEntry.target.dataset.pageNumber);
          const pageEntry = this.pageElements.get(pageNum);
          if (!pageEntry) continue;
          if (ioEntry.isIntersecting) {
            pageEntry.isVisible = true;
            void this._renderPageCanvas(pageNum);
          } else {
            pageEntry.isVisible = false;
            if (order.length > 6) {
              this._releasePageCanvas(pageNum);
            }
          }
        }
        this._syncCurrentPageFromScroll(pagesHost);
      },
      { root: pagesHost, rootMargin: '600px 0px', threshold: [0.01, 0.35] }
    );

    pagesHost.addEventListener('scroll', () => {
      this._syncCurrentPageFromScroll(pagesHost);
    }, { passive: true });

    for (const entry of this.pageElements.values()) {
      this._observer.observe(entry.wrapperEl);
    }

    const eagerPages = order.slice(0, 2);
    for (const p of eagerPages) {
      const entry = this.pageElements.get(p);
      if (entry) {
        entry.isVisible = true;
        await this._renderPageCanvas(p);
      }
    }
  }

  async _loadTextLayerBlocks(mySeq) {
    const totalPages = this.structure?.pageCount ?? this.overlay?.pageCount ?? 1;
    const endPage = Math.min(totalPages, MAX_TEXT_LAYER_PAGES);
    try {
      const qs = new URLSearchParams({
        documentId: this.documentId,
        startPage: '1',
        endPage: String(endPage),
        stripHiddenText: 'true'
      });
      const res = await fetch(`/api/pdf/pages?${qs}`);
      if (!res.ok || mySeq !== this._loadSeq) return;
      const data = await res.json();
      const pages = data.result?.pages ?? [];
      for (const page of pages) {
        this.pageTextBlocks.set(page.pageNumber, page.blocks ?? []);
        this._renderTextLayerForPage(page.pageNumber);
      }
    } catch { /* optional */ }
  }

  _renderTextLayerForPage(pageNum) {
    const entry = this.pageElements.get(pageNum);
    const blocks = this.pageTextBlocks.get(pageNum);
    if (!entry || !blocks || !entry.textLayerEl) return;

    const frag = document.createDocumentFragment();
    for (const blk of blocks) {
      const b = blk.bbox ?? blk.bBox;
      if (!b) continue;
      const span = document.createElement('span');
      span.className = 'pdf-text-span';
      span.textContent = blk.text || '';
      span.style.left = `${(b.x0 * 100).toFixed(3)}%`;
      span.style.top = `${(b.y0 * 100).toFixed(3)}%`;
      span.style.width = `${Math.max(1, (b.x1 - b.x0) * 100).toFixed(3)}%`;
      span.style.height = `${Math.max(1, (b.y1 - b.y0) * 100).toFixed(3)}%`;
      frag.appendChild(span);
    }
    entry.textLayerEl.innerHTML = '';
    entry.textLayerEl.appendChild(frag);
  }

  refreshOverlaysOnly() {
    for (const { overlayEl } of this.pageElements.values()) {
      overlayEl.innerHTML = '';
    }

    const highlights = this.overlay?.highlights ?? [];
    for (const hl of highlights) {
      const entry = this.pageElements.get(hl.pageNumber);
      if (!entry || (!hl.bBox && !hl.bbox)) continue;
      const b = hl.bbox ?? hl.bBox;

      const box = document.createElement('div');
      const isSelected = this.selectedHighlightId && this.selectedHighlightId === hl.id;
      box.className = `pdf-hl-box pdf-hl-${hl.kind || 'highlight'}${isSelected ? ' selected' : ''}`;
      box.dataset.hlId = hl.id || '';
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

      if (hl.note) box.title = `${hl.author || 'agent'}: ${hl.note}`;

      box.addEventListener('click', (e) => {
        e.stopPropagation();
        this.selectedHighlightId = hl.id || null;
        this.contextDrawerTab = 'annotations';
        this._syncGridClasses();
        this.refreshOverlaysOnly();
        this.renderContextDrawer();
      });

      entry.overlayEl.appendChild(box);
    }

    // Pending redaction preview boxes
    for (const rd of this.pendingRedactions) {
      const entry = this.pageElements.get(rd.pageNumber);
      if (!entry) continue;
      const b = rd.bBox;
      const box = document.createElement('div');
      box.className = 'pdf-redact-preview';
      box.style.left = `${(b.x0 * 100).toFixed(3)}%`;
      box.style.top = `${(b.y0 * 100).toFixed(3)}%`;
      box.style.width = `${Math.max(0.4, (b.x1 - b.x0) * 100).toFixed(3)}%`;
      box.style.height = `${Math.max(0.4, (b.y1 - b.y0) * 100).toFixed(3)}%`;
      box.textContent = rd.label || 'REDACTED';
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

    for (const b of (this.focusState.bboxes ?? [])) {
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

  renderContextDrawer() {
    const sideHost = this.container.querySelector('#pdf-side-host');
    if (!sideHost || !this.contextDrawerTab) return;

    const closeBtnHtml = `<button type="button" class="icon-close" id="btn-pdf-close-drawer" title="${escapeHtml(t('common.close'))}">✕</button>`;

    if (this.contextDrawerTab === 'annotations') {
      const highlights = this.overlay?.highlights ?? [];
      const hlHtml = highlights.length === 0
        ? `<div class="pdf-muted">${escapeHtml(t('pdf.noAnnotations'))}</div>`
        : highlights.map((h) => {
            const isSelected = this.selectedHighlightId && this.selectedHighlightId === h.id;
            return `
              <div class="pdf-card clickable${isSelected ? ' selected' : ''}" data-jump-page="${h.pageNumber}" data-card-hl-id="${escapeHtml(h.id || '')}">
                <div class="pdf-card-head">
                  <span class="pdf-card-head-left">
                    <span class="pdf-dot-swatch" style="background:${sanitizeHexColor(h.color)}"></span>
                    <strong>${escapeHtml(h.kind || 'highlight')}</strong>
                  </span>
                  <span class="pdf-card-head-right">
                    <span class="pdf-muted">P.${h.pageNumber}</span>
                    ${h.id ? `<button type="button" class="pdf-hl-del-btn" data-delete-hl="${escapeHtml(h.id)}" title="${escapeHtml(t('pdf.drawer.deleteHl'))}">×</button>` : ''}
                  </span>
                </div>
                <div class="pdf-card-body">${escapeHtml(h.note || t('pdf.drawer.noNote'))}</div>
              </div>
            `;
          }).join('');

      sideHost.innerHTML = `
        <div class="pdf-drawer-head">
          <div class="pdf-section-title">${escapeHtml(t('pdf.drawer.annotationsTitle', { count: highlights.length }))}</div>
          ${closeBtnHtml}
        </div>
        <div class="pdf-card-stack">${hlHtml}</div>
      `;

      sideHost.querySelectorAll('[data-jump-page]').forEach((card) => {
        card.addEventListener('click', () => {
          const hlId = card.getAttribute('data-card-hl-id') || null;
          this.selectedHighlightId = hlId;
          this.refreshOverlaysOnly();
          const p = Number(card.getAttribute('data-jump-page'));
          if (p) this.scrollToPage(p);
          sideHost.querySelectorAll('[data-card-hl-id]').forEach((c) => {
            c.classList.toggle('selected', c.getAttribute('data-card-hl-id') === hlId);
          });
        });
      });

      sideHost.querySelectorAll('[data-delete-hl]').forEach((btn) => {
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          const id = btn.getAttribute('data-delete-hl');
          if (id) void this.deleteHighlight(id);
        });
      });
    } else if (this.contextDrawerTab === 'forms') {
      const inspectedFields = this.formInspection?.fields ?? [];
      const overlayFields = this.overlay?.formFields ?? {};
      const merged = new Map();
      for (const f of inspectedFields) {
        merged.set(f.name, overlayFields[f.name] ?? f.value ?? '');
      }
      for (const [k, v] of Object.entries(overlayFields)) {
        if (!merged.has(k)) merged.set(k, v);
      }

      const rowsHtml = Array.from(merged.entries()).map(([name, val]) => `
        <div class="pdf-form-row">
          <input type="text" class="pdf-form-input" data-form-key value="${escapeHtml(name)}" placeholder="${escapeHtml(t('pdf.drawer.formFieldName'))}" />
          <input type="text" class="pdf-form-input" data-form-val value="${escapeHtml(val)}" placeholder="${escapeHtml(t('pdf.drawer.formFieldValue'))}" />
        </div>
      `).join('');

      sideHost.innerHTML = `
        <div class="pdf-drawer-head">
          <div class="pdf-section-title">${escapeHtml(t('pdf.drawer.formsTitle', { count: merged.size }))}</div>
          ${closeBtnHtml}
        </div>
        ${merged.size === 0 ? `<div class="pdf-muted" style="margin-bottom:8px;">${escapeHtml(t('pdf.drawer.formsEmpty'))}</div>` : ''}
        <div id="pdf-form-rows" class="pdf-form-stack">${rowsHtml}</div>
        <div class="pdf-drawer-footer">
          <button type="button" class="soft-btn" id="btn-pdf-form-add">${escapeHtml(t('pdf.drawer.formAddField'))}</button>
          <button type="button" class="primary-btn flex-1" id="btn-pdf-form-save">${escapeHtml(t('pdf.drawer.formSave'))}</button>
        </div>
      `;

      sideHost.querySelector('#btn-pdf-form-add')?.addEventListener('click', () => {
        const rowsHost = sideHost.querySelector('#pdf-form-rows');
        if (!rowsHost) return;
        const row = document.createElement('div');
        row.className = 'pdf-form-row';
        row.innerHTML = `
          <input type="text" class="pdf-form-input" data-form-key placeholder="${escapeHtml(t('pdf.drawer.formFieldName'))}" />
          <input type="text" class="pdf-form-input" data-form-val placeholder="${escapeHtml(t('pdf.drawer.formFieldValue'))}" />
        `;
        rowsHost.appendChild(row);
        row.querySelector('[data-form-key]')?.focus();
      });

      sideHost.querySelector('#btn-pdf-form-save')?.addEventListener('click', async () => {
        const fields = {};
        sideHost.querySelectorAll('.pdf-form-row').forEach((row) => {
          const k = row.querySelector('[data-form-key]')?.value?.trim();
          const v = row.querySelector('[data-form-val]')?.value ?? '';
          if (k) fields[k] = v;
        });
        const res = await fetch('/api/pdf/organize', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            workspaceId: this.workspaceId,
            branchId: this.branchId,
            documentId: this.documentId,
            action: 'fill_form',
            formFields: fields,
            author: 'human:studio'
          })
        });
        const payload = await res.json();
        if (!res.ok) {
          this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
          return;
        }
        if (payload.track?.overlayState) {
          this.overlay = payload.track.overlayState;
        }
        this.onToast(t('pdf.drawer.formSaved', { count: Object.keys(fields).length }), 'success');
        this.renderContextDrawer();
        await this.onMutated(payload);
      });
    } else if (this.contextDrawerTab === 'redact') {
      const itemsHtml = this.pendingRedactions.map((rd, idx) => `
        <div class="pdf-card">
          <div class="pdf-card-head">
            <strong>#${idx + 1} · P.${rd.pageNumber}</strong>
            <button type="button" class="pdf-hl-del-btn" data-remove-rd="${escapeHtml(rd.id)}">×</button>
          </div>
          <input type="text" class="pdf-form-input" data-rd-label="${escapeHtml(rd.id)}" value="${escapeHtml(rd.label)}" placeholder="${escapeHtml(t('pdf.drawer.redactLabelPh'))}" />
        </div>
      `).join('');

      sideHost.innerHTML = `
        <div class="pdf-drawer-head">
          <div class="pdf-section-title">${escapeHtml(t('pdf.drawer.redactTitle', { count: this.pendingRedactions.length }))}</div>
          ${closeBtnHtml}
        </div>
        <div class="pdf-muted" style="margin-bottom:8px;">${escapeHtml(t('pdf.drawer.redactHint'))}</div>
        <div class="pdf-card-stack">${itemsHtml}</div>
        <div class="pdf-drawer-footer">
          <button type="button" class="soft-btn" id="btn-pdf-redact-clear"${this.pendingRedactions.length === 0 ? ' disabled' : ''}>${escapeHtml(t('pdf.drawer.redactClear'))}</button>
          <button type="button" class="primary-btn pdf-danger-btn flex-1" id="btn-pdf-redact-apply"${this.pendingRedactions.length === 0 ? ' disabled' : ''}>${escapeHtml(t('pdf.drawer.redactApply'))}</button>
        </div>
      `;

      sideHost.querySelectorAll('[data-rd-label]').forEach((inp) => {
        inp.addEventListener('input', () => {
          const id = inp.getAttribute('data-rd-label');
          const item = this.pendingRedactions.find((r) => r.id === id);
          if (item) {
            item.label = inp.value;
            this.refreshOverlaysOnly();
          }
        });
      });

      sideHost.querySelectorAll('[data-remove-rd]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const id = btn.getAttribute('data-remove-rd');
          this.pendingRedactions = this.pendingRedactions.filter((r) => r.id !== id);
          this.refreshOverlaysOnly();
          this.renderContextDrawer();
          this.updateToolbarBadges();
        });
      });

      sideHost.querySelector('#btn-pdf-redact-clear')?.addEventListener('click', () => {
        this.pendingRedactions = [];
        this.refreshOverlaysOnly();
        this.renderContextDrawer();
        this.updateToolbarBadges();
      });

      const applyBtn = sideHost.querySelector('#btn-pdf-redact-apply');
      applyBtn?.addEventListener('click', async () => {
        if (this.pendingRedactions.length === 0) return;
        applyBtn.disabled = true;
        applyBtn.textContent = t('pdf.drawer.redactApplying');
        try {
          const res = await fetch('/api/pdf/manage-pages', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              workspaceId: this.workspaceId,
              branchId: this.branchId,
              documentId: this.documentId,
              action: 'redact',
              overwrite: true,
              redactRegions: this.pendingRedactions.map((r) => ({
                pageNumber: r.pageNumber,
                bBox: r.bBox,
                label: r.label || 'REDACTED'
              })),
              author: 'human:studio'
            })
          });
          const payload = await res.json();
          if (!res.ok) {
            this.onToast(t('wb.toast.failed', { error: payload.error || res.status }), 'error');
            return;
          }
          this.pendingRedactions = [];
          this.onToast(t('pdf.drawer.redactDone'), 'success');
          await this.load(true);
          await this.onMutated(payload);
        } finally {
          applyBtn.disabled = false;
          applyBtn.textContent = t('pdf.drawer.redactApply');
        }
      });
    } else if (this.contextDrawerTab === 'alerts') {
      const alerts = this.structure?.securityAlerts ?? [];
      const alertsHtml = alerts.length === 0
        ? `<div class="pdf-muted">${escapeHtml(t('pdf.tool.alertsClean'))}</div>`
        : alerts.map((a) => `
            <div class="pdf-card pdf-card-alert clickable" data-alert-page="${a.pageNumber}">
              <div class="pdf-card-head"><strong>⚠ ${escapeHtml(a.reason)}</strong><span>P.${a.pageNumber}</span></div>
              <div class="pdf-card-body">${escapeHtml(a.sampleText)}</div>
            </div>
          `).join('');

      sideHost.innerHTML = `
        <div class="pdf-drawer-head">
          <div class="pdf-section-title">${escapeHtml(t('pdf.drawer.alertsTitle', { count: alerts.length }))}</div>
          ${closeBtnHtml}
        </div>
        <div class="pdf-card-stack">${alertsHtml}</div>
      `;
      sideHost.querySelectorAll('[data-alert-page]').forEach((card) => {
        card.addEventListener('click', () => {
          const p = Number(card.getAttribute('data-alert-page'));
          if (p) this.scrollToPage(p);
        });
      });
    }

    sideHost.querySelector('#btn-pdf-close-drawer')?.addEventListener('click', () => {
      if ((this.contextDrawerTab === 'annotations' && this.activeTool === 'annotate') ||
          (this.contextDrawerTab === 'redact' && this.activeTool === 'redact')) {
        this.activeTool = 'select';
      }
      this.contextDrawerTab = null;
      this._syncToolbarStates();
      this._syncGridClasses();
    });
  }

  refreshLocale() {
    const q = (sel) => this.container.querySelector(sel);
    const setText = (sel, val) => { const el = q(sel); if (el) el.textContent = val; };
    const setTitle = (sel, val) => { const el = q(sel); if (el) el.title = val; };

    setTitle('#btn-pdf-left-toggle', t('pdf.nav.toggle'));
    setText('[data-pdf-tool="select"]', t('pdf.tool.select'));
    setTitle('[data-pdf-tool="select"]', t('pdf.tool.selectTitle'));
    setText('[data-pdf-tool="highlight"]', t('pdf.tool.highlight'));
    setTitle('[data-pdf-tool="highlight"]', t('pdf.tool.highlightTitle'));
    setText('[data-pdf-tool="annotate"] .pdf-btn-label', t('pdf.tool.annotate'));
    setTitle('[data-pdf-tool="annotate"]', t('pdf.tool.annotateTitle'));
    setText('#btn-pdf-forms .pdf-btn-label', t('pdf.tool.form'));
    setTitle('#btn-pdf-forms', t('pdf.tool.formTitle'));
    setText('[data-pdf-tool="redact"] .pdf-btn-label', t('pdf.tool.redact'));
    setTitle('[data-pdf-tool="redact"]', t('pdf.tool.redactTitle'));
    setTitle('#btn-pdf-prev-page', t('pdf.tool.prevPage'));
    setTitle('#btn-pdf-next-page', t('pdf.tool.nextPage'));
    setTitle('[data-pdf-zoom="out"]', t('pdf.tool.zoomOut'));
    setTitle('[data-pdf-zoom="in"]', t('pdf.tool.zoomIn'));
    setTitle('[data-pdf-zoom="reset"]', t('pdf.tool.zoomReset'));
    setTitle('#btn-pdf-alerts', t('pdf.tool.alerts'));
    setText('#btn-pdf-export-baked', t('pdf.tool.exportBaked'));
    setTitle('#btn-pdf-export-baked', t('pdf.tool.exportBakedTitle'));
    setText('[data-pdf-nav-tab="thumbnails"]', t('pdf.nav.thumbnails'));
    setText('[data-pdf-nav-tab="outline"]', t('pdf.nav.outline'));

    const colorKeys = ['#FACC15', '#4ADE80', '#60A5FA', '#F472B6'];
    const colorI18n = ['pdf.color.yellow', 'pdf.color.green', 'pdf.color.blue', 'pdf.color.pink'];
    colorKeys.forEach((hex, idx) => {
      const sw = q(`[data-pdf-color="${hex}"]`);
      if (sw) sw.title = t(colorI18n[idx]);
    });

    this.container.querySelectorAll('.pdf-thumb-label').forEach((lbl) => {
      const p = Number(lbl.closest('.pdf-thumb-card')?.dataset?.thumbPage);
      if (p) lbl.textContent = t('pdf.nav.pageLabel', { n: p });
    });

    const total = this.structure?.pageCount ?? this.overlay?.pageCount ?? this.pageElements.size ?? 1;
    for (const [pageNum, entry] of this.pageElements.entries()) {
      const cap = entry.wrapperEl?.querySelector('.pdf-page-caption');
      if (cap && entry.widthPt && entry.heightPt) {
        cap.textContent = t('pdf.pageCaption', {
          cur: pageNum,
          total,
          w: Math.round(entry.widthPt),
          h: Math.round(entry.heightPt)
        });
      }
    }

    this._updatePageIndicator();
    this._syncToolbarStates();
    this.renderOutline();
    this.renderContextDrawer();
  }

  scrollToPage(pageNumber) {
    const entry = this.pageElements.get(pageNumber);
    if (!entry) return;
    this.currentPage = pageNumber;
    this._updatePageIndicator();
    entry.wrapperEl?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    entry.isVisible = true;
    void this._renderPageCanvas(pageNumber);
  }
}
