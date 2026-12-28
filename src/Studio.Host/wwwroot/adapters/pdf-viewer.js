// src/Studio.Host/wwwroot/adapters/pdf-viewer.js
import { init as initPdfium } from '../vendor/embedpdf/pdfium.browser.mjs';

const FPDF_BITMAP_BGRA = 4;
const FPDF_ANNOT = 0x01;
const FPDF_REVERSE_BYTE_ORDER = 0x10;
const BASE_DPI_SCALE = 1.5;
const MAX_TEXT_LAYER_PAGES = 50;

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
    this.outlineOpen = false;
    this.selectedHighlightId = null;
    this.pdfBytes = null;
    this.structure = null;
    this.overlay = null;
    this.focusState = null; // { pageNumber, bboxes, statusLabel }
    this.pageElements = new Map(); // pageNumber -> { wrapperEl, frameEl, canvasEl, textLayerEl, overlayEl, focusEl, widthPt, heightPt, baseWidthPx, rendered }
    this.pageTextBlocks = new Map(); // pageNumber -> blocks[]
    this.isLoaded = false;
    this._loadSeq = 0;
    this._observer = null;
    this._pdfSession = null; // { pdfium, wasm, dataPtr, docHandle, totalPages }
    this._renderQueue = Promise.resolve();
    this._selectionBtn = null;
  }

  setDocument(documentId) {
    if (this.documentId !== documentId) {
      this._teardownResources();
      this.documentId = documentId;
      this.pdfBytes = null;
      this.pageTextBlocks.clear();
      this.selectedHighlightId = null;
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
    if (this._selectionBtn) {
      this._selectionBtn.remove();
      this._selectionBtn = null;
    }
    for (const entry of this.pageElements.values()) {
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
    if (!this.pdfBytes) {
      throw new Error('PDF bytes are not loaded.');
    }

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

      // 非阻塞加载轻量级文本层坐标（支持划词复制与快捷高亮）
      void this._loadTextLayerBlocks(mySeq);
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

      const result = await this._enqueueRender(async () => {
        const { pdfium, wasm, docHandle } = session;
        const pageHandle = pdfium.FPDF_LoadPage(docHandle, pageNum - 1);
        if (!pageHandle) {
          throw new Error(`PDFium failed to open page ${pageNum}.`);
        }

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

      return result;
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      return {
        status: 'error',
        page_number: pageNum,
        fallback_hint: msg
      };
    }
  }

  async renderShellAndPages() {
    const pageCount = this.structure?.pageCount ?? this.overlay?.pageCount ?? 1;
    const zoomPct = Math.round(this.zoom * 100);
    const bookmarkCount = this.structure?.bookmarks?.length ?? 0;

    this.container.innerHTML = `
      <div class="pdf-shell">
        <div class="pdf-toolbar">
          <div class="pdf-toolbar-title">
            <strong>PDF 离线阅读画布 (EmbedPDF)</strong>
            <span class="pdf-muted"> · <code>${escapeHtml(this.documentId)}.pdf</code> · ${pageCount} 页</span>
          </div>
          <div class="pdf-toolbar-actions">
            <button class="btn-pdf${this.outlineOpen ? ' active' : ''}" id="btn-pdf-outline" title="显示或隐藏书签大纲">目录 (${bookmarkCount})</button>
            <button class="btn-pdf${this.drawMode ? ' active' : ''}" id="btn-pdf-draw" title="开启后在页面上拖框即可添加持久高亮">框选高亮</button>
            <button class="btn-pdf" id="btn-pdf-export-baked" title="将页序、高亮、批注和表单烘焙导出为独立 PDF">导出烘焙 PDF</button>
            <button class="btn-pdf" data-pdf-zoom="out">-</button>
            <span class="pdf-zoom-label">${zoomPct}%</span>
            <button class="btn-pdf" data-pdf-zoom="in">+</button>
            <button class="btn-pdf" data-pdf-zoom="reset">100%</button>
            <a class="btn-pdf-link" href="/api/pdf/file?documentId=${encodeURIComponent(this.documentId)}" target="_blank" rel="noopener">下载 .pdf</a>
          </div>
        </div>
        <div class="pdf-body-grid${this.outlineOpen ? ' has-outline' : ''}" id="pdf-body-grid">
          <aside class="pdf-outline-pane${this.outlineOpen ? '' : ' hidden'}" id="pdf-outline-host"></aside>
          <div class="pdf-scroll-stage" id="pdf-pages-host"></div>
          <aside class="pdf-side-pane" id="pdf-side-host"></aside>
        </div>
      </div>
    `;

    this.bindToolbarEvents();
    this.renderOutline();
    this.renderSidebar();
    await this.setupLazyPageFrames();
    this.refreshOverlaysOnly();
    this.renderFocusLayer();
  }

  bindToolbarEvents() {
    const outlineBtn = this.container.querySelector('#btn-pdf-outline');
    outlineBtn?.addEventListener('click', () => {
      this.outlineOpen = !this.outlineOpen;
      outlineBtn.classList.toggle('active', this.outlineOpen);
      const grid = this.container.querySelector('#pdf-body-grid');
      const pane = this.container.querySelector('#pdf-outline-host');
      grid?.classList.toggle('has-outline', this.outlineOpen);
      pane?.classList.toggle('hidden', !this.outlineOpen);
    });

    const drawBtn = this.container.querySelector('#btn-pdf-draw');
    drawBtn?.addEventListener('click', () => {
      this.drawMode = !this.drawMode;
      drawBtn.classList.toggle('active', this.drawMode);
      for (const { frameEl } of this.pageElements.values()) {
        frameEl.classList.toggle('draw-mode', this.drawMode);
      }
    });

    const exportBtn = this.container.querySelector('#btn-pdf-export-baked');
    exportBtn?.addEventListener('click', async () => {
      exportBtn.disabled = true;
      const oldText = exportBtn.textContent;
      exportBtn.textContent = '烘焙中...';
      try {
        const res = await fetch('/api/pdf/export-baked', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ documentId: this.documentId })
        });
        const data = await res.json();
        if (!res.ok) {
          throw new Error(data.error || `HTTP ${res.status}`);
        }
        this.onTrace('pdf.export_baked', data);
        if (data.downloadUrl) {
          const link = document.createElement('a');
          link.href = data.downloadUrl;
          link.download = `${this.documentId}.baked.pdf`;
          document.body.appendChild(link);
          link.click();
          link.remove();
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : String(err);
        window.alert(`导出烘焙 PDF 失败：${msg}`);
      } finally {
        exportBtn.disabled = false;
        exportBtn.textContent = oldText;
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

  renderOutline() {
    const host = this.container.querySelector('#pdf-outline-host');
    if (!host) return;

    const bookmarks = this.structure?.bookmarks ?? [];
    if (bookmarks.length === 0) {
      host.innerHTML = `
        <div class="pdf-section-title">文档目录</div>
        <div class="pdf-muted">该 PDF 未包含书签大纲</div>
      `;
      return;
    }

    const itemsHtml = bookmarks.map((b) => {
      const indent = Math.min(48, Math.max(0, (Number(b.level) || 0) * 12));
      const pageNum = Number(b.pageNumber) || 0;
      return `
        <button class="pdf-outline-item" data-outline-page="${pageNum}" style="padding-left:${8 + indent}px">
          <span class="pdf-outline-title">${escapeHtml(b.title)}</span>
          ${pageNum > 0 ? `<span class="pdf-muted">P.${pageNum}</span>` : ''}
        </button>
      `;
    }).join('');

    host.innerHTML = `
      <div class="pdf-section-title">文档目录 (${bookmarks.length})</div>
      <div class="pdf-outline-list">${itemsHtml}</div>
    `;

    host.querySelectorAll('[data-outline-page]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const p = Number(btn.getAttribute('data-outline-page'));
        if (p > 0) this.scrollToPage(p);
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
        await this._createHighlight(pageNum, { x0, y0, x1, y1 }, note);
      };

      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
    });

    // 支持划选轻量级文本层后一键高亮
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

  _showSelectionQuickBtn(selRect, pageNum, bbox, snippet) {
    this._hideSelectionQuickBtn();
    const btn = document.createElement('button');
    btn.className = 'pdf-quick-hl-btn';
    btn.textContent = '高亮选中';
    btn.style.left = `${Math.max(8, Math.round(selRect.left + selRect.width / 2 - 36))}px`;
    btn.style.top = `${Math.max(8, Math.round(selRect.top - 32))}px`;
    btn.addEventListener('mousedown', (e) => e.preventDefault());
    btn.addEventListener('click', async () => {
      this._hideSelectionQuickBtn();
      window.getSelection()?.removeAllRanges();
      const note = snippet.length > 60 ? `${snippet.slice(0, 60)}...` : snippet;
      await this._createHighlight(pageNum, bbox, note);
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

  async _createHighlight(pageNum, bbox, note) {
    const res = await fetch('/api/pdf/highlights', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        pageNumber: pageNum,
        bbox,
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
      this.onTrace('pdf.highlight.manual', { pageNumber: pageNum, bbox });
      await this.onMutated(payload);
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
      window.alert(`删除高亮失败：${payload.error || res.status}`);
      return;
    }
    if (payload.track?.overlayState) {
      this.overlay = payload.track.overlayState;
      if (this.selectedHighlightId === highlightId) {
        this.selectedHighlightId = null;
      }
      this.refreshOverlaysOnly();
      this.renderSidebar();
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
    if (!bufPtr) {
      throw new Error(`PDFium WASM out of memory while allocating ${pixelW}x${pixelH} bitmap.`);
    }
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
    if (!entry || entry.rendered) return;
    const session = this._pdfSession;
    if (!session) return;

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

      const displayBaseW = Math.max(320, Math.round(widthPt * 1.05));
      const wrapper = document.createElement('div');
      wrapper.className = 'pdf-page-wrapper';
      wrapper.dataset.pageNumber = String(pageNum);

      const caption = document.createElement('div');
      caption.className = 'pdf-page-caption';
      caption.textContent = `第 ${pageNum} / ${totalPages} 页 (${Math.round(widthPt)} × ${Math.round(heightPt)} pt)`;

      const frame = document.createElement('div');
      frame.className = `pdf-page-frame${this.drawMode ? ' draw-mode' : ''}`;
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

      frame.appendChild(canvas);
      frame.appendChild(textLayer);
      frame.appendChild(overlayLayer);
      frame.appendChild(focusLayer);
      wrapper.appendChild(caption);
      wrapper.appendChild(frame);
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

    // 使用 IntersectionObserver 按需渲染可见页，远离视口后释放离屏 canvas 内存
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
      },
      {
        root: pagesHost,
        rootMargin: '600px 0px'
      }
    );

    for (const entry of this.pageElements.values()) {
      this._observer.observe(entry.wrapperEl);
    }

    // 立即渲染前 2 页避免首屏等待 observer 帧延迟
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
    } catch {
      // 文本层为可选增强，失败不阻塞主画布
    }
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

      if (hl.note) {
        box.title = `${hl.author || 'agent'}: ${hl.note}`;
      }

      box.addEventListener('click', (e) => {
        e.stopPropagation();
        this.selectedHighlightId = hl.id || null;
        this.refreshOverlaysOnly();
        this.renderSidebar();
      });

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
                  <span class="pdf-muted">P.${h.pageNumber} · ${escapeHtml(h.author || '')}</span>
                  ${h.id ? `<button class="pdf-hl-del-btn" data-delete-hl="${escapeHtml(h.id)}" title="删除该高亮/批注">×</button>` : ''}
                </span>
              </div>
              <div class="pdf-card-body">${escapeHtml(h.note || '无附加说明')}</div>
            </div>
          `;
        }).join('');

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
  }

  scrollToPage(pageNumber) {
    const entry = this.pageElements.get(pageNumber);
    if (!entry) return;
    entry.wrapperEl?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    entry.isVisible = true;
    void this._renderPageCanvas(pageNumber);
  }
}
