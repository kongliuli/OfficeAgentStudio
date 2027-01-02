// src/Studio.Host/wwwroot/pdf-app.js
// Standalone 智办 PDF (PdfAgent) workbench entrypoint
import { PdfCanvasViewer } from './adapters/pdf-viewer.js?v=2.1.1';
import { createStandaloneWorkbench } from './workbench-shell.js?v=2.1.1';
import { t } from './i18n.js?v=2.1.1';

const pdfHost = document.getElementById('pdf-app');
const btnExportBakedTop = document.getElementById('btn-export-baked-top');
const btnExportRawTop = document.getElementById('btn-export-raw-top');

let pdfViewer = null;

const wb = createStandaloneWorkbench({
  kind: 'pdf',
  onLoadDocument: async (docId, forceReload) => {
    if (!pdfViewer) return;
    pdfViewer.setDocument(docId);
    await pdfViewer.load(Boolean(forceReload));
  },
  onApplySnapshotPreview: async (snapshotJson) => {
    if (!pdfViewer) return;
    try {
      const overlay = JSON.parse(snapshotJson);
      await pdfViewer.applyOverlayUpdate({
        documentId: wb.getState().documentId,
        overlay
      });
    } catch { /* ignore */ }
  },
  onBranchChanged: (nextBranchId) => {
    if (pdfViewer) pdfViewer.branchId = nextBranchId;
  },
  onLocaleChanged: () => {
    pdfViewer?.refreshLocale?.();
  },
  onReplayNavigate: (frame) => {
    if (!pdfViewer) return;
    const m = /(?:page|p\.?|第)\s*(\d+)/i.exec(String(frame?.targetAnchor || frame?.anchor || ''));
    const p = m ? Number(m[1]) : Number(frame?.pageNumber);
    if (p && p >= 1) pdfViewer.scrollToPage(p);
  },
  onWsEvents: {
    onPdfFocus: async (payload) => {
      if (!pdfViewer) return;
      if (payload?.documentId) wb.setDocumentId(payload.documentId);
      await pdfViewer.applyFocusHighlight(payload);
      wb.replayEngine.animateLivePointer({
        visible: true,
        phase: 'reading',
        label: payload.statusLabel || t('replay.demo.pdf1')
      });
    },
    onPdfOverlay: async (payload) => {
      if (!pdfViewer) return;
      if (payload?.documentId) wb.setDocumentId(payload.documentId);
      await pdfViewer.applyOverlayUpdate(payload);
      wb.replayEngine.animateLivePointer({
        visible: true,
        phase: 'executing',
        label: t('replay.demo.pdf3')
      });
      setTimeout(() => wb.replayEngine.animateLivePointer({ visible: false }), 1200);
      await wb.refreshTimeline();
    },
    onPdfRenderPageImage: async (payload) => {
      if (!pdfViewer || typeof pdfViewer.renderPageImageForRpc !== 'function') {
        return {
          status: 'canvas_unavailable',
          page_number: payload?.page_number ?? 1,
          fallback_hint: 'Open PdfAgent in the browser to capture a page image.'
        };
      }
      return await pdfViewer.renderPageImageForRpc(payload);
    }
  }
});

const initialState = wb.getState();
pdfViewer = new PdfCanvasViewer({
  container: pdfHost,
  workspaceId: initialState.workspaceId,
  branchId: initialState.branchId,
  documentId: initialState.documentId,
  onTrace: wb.appendTrace,
  onMutated: () => wb.refreshTimeline(),
  onToast: wb.showToast
});

btnExportBakedTop?.addEventListener('click', async () => {
  if (!pdfViewer) return;
  btnExportBakedTop.disabled = true;
  const oldLabel = btnExportBakedTop.textContent;
  btnExportBakedTop.textContent = t('pdf.tool.baking');
  try {
    await pdfViewer.exportBakedPdf();
  } finally {
    btnExportBakedTop.disabled = false;
    btnExportBakedTop.textContent = oldLabel;
  }
});

btnExportRawTop?.addEventListener('click', () => {
  const docId = wb.getState().documentId;
  window.open(`/api/pdf/file?documentId=${encodeURIComponent(docId)}`, '_blank', 'noopener');
});

(async () => {
  await pdfViewer.load();
  await wb.refreshDocumentCatalog();
  await wb.refreshTimeline();
})();
