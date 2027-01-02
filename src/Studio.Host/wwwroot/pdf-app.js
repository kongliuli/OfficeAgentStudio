// src/Studio.Host/wwwroot/pdf-app.js
// Standalone PdfAgent Workbench powered by Studio.Web.Core (zero Excel/Word/PPT dependencies)

import { PdfCanvasViewer } from './adapters/pdf-viewer.js?v=2.1.1';
import { setLocale as setLegacyLocale, t as tLegacy } from './i18n.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  getLocale,
  t,
  el
} from './web-core/index.js?v=2.1.1';

registerMessages({
  'zh-CN': {
    'pdf.topbar.bakedExport': '物理烘焙导出',
    'pdf.topbar.downloadRaw': '下载原件',
    'pdf.topbar.baking': '烘焙中…'
  },
  'en-US': {
    'pdf.topbar.bakedExport': 'Baked Export',
    'pdf.topbar.downloadRaw': 'Original',
    'pdf.topbar.baking': 'Baking…'
  }
});

setLegacyLocale(getLocale());

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'pdf-main';
const initialDocId = params.get('doc') || 'filing-q4-01';
const initialBranchId = params.get('branch') || 'main';

let pdfViewer = null;
let shellCtx = null;

mountStudioShell({
  container: document.getElementById('studio-root'),
  workspaceId,
  documentId: initialDocId,
  branchId: initialBranchId,
  adapter: {
    kind: 'pdf',
    defaultDocId: 'filing-q4-01',

    getExportLabel() {
      return t('pdf.topbar.bakedExport');
    },

    renderTopbarExtras(ctx) {
      const btnHandoff = el('button', {
        id: 'btn-pdf-handoff-export',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'handoff.exportBtn',
        'data-i18n-title': 'handoff.exportTitle',
        text: t('handoff.exportBtn'),
        title: t('handoff.exportTitle'),
        on: {
          click: async () => {
            try {
              const docId = ctx?.documentId || shellCtx?.documentId || initialDocId;
              const data = await (ctx?.apiClient || shellCtx?.apiClient).exportHandoff('pdf', {
                documentId: docId,
                workspaceId: ctx?.workspaceId || workspaceId,
                branchId: ctx?.branchId || initialBranchId
              });
              const artifact = data?.artifact ?? data;
              const blob = new Blob([JSON.stringify(artifact, null, 2)], { type: 'application/json' });
              const url = URL.createObjectURL(blob);
              const a = el('a', { href: url, download: `${docId}.handoff.json` });
              a.click();
              URL.revokeObjectURL(url);
              shellCtx?.showToast(t('handoff.exportSuccess', { name: docId }), 'success');
              shellCtx?.appendTrace('pdf.handoff.export', { documentId: docId, schemaVersion: artifact?.schemaVersion });
            } catch (err) {
              shellCtx?.showToast(err instanceof Error ? err.message : t('handoff.exportFailed'), 'error');
            }
          }
        }
      });
      const btnRaw = el('button', {
        type: 'button',
        className: 'oas-btn',
        'data-i18n': 'pdf.topbar.downloadRaw',
        text: t('pdf.topbar.downloadRaw'),
        on: {
          click: () => {
            window.open(`/api/pdf/file?documentId=${encodeURIComponent(ctx.documentId)}`, '_blank', 'noopener');
          }
        }
      });
      return { right: [btnHandoff, btnRaw] };
    },

    async mount(container, ctx) {
      shellCtx = ctx;
      const pdfHost = el('div', { id: 'pdf-app', className: 'pdf-stage-host' });
      container.appendChild(pdfHost);

      pdfViewer = new PdfCanvasViewer({
        container: pdfHost,
        workspaceId: ctx.workspaceId,
        branchId: ctx.branchId,
        documentId: ctx.documentId,
        onTrace: (tag, detail) => ctx.appendTrace(tag, detail),
        onMutated: () => ctx.refreshTimeline(),
        onToast: (msg, tone) => ctx.showToast(msg, tone)
      });

      await pdfViewer.load();
    },

    async loadDocument(docId, branchId) {
      if (!pdfViewer) return;
      pdfViewer.branchId = branchId;
      pdfViewer.setDocument(docId);
      await pdfViewer.load(true);
    },

    async applySnapshot(snapshotJson) {
      if (!pdfViewer || !snapshotJson) return;
      try {
        const overlay = JSON.parse(snapshotJson);
        await pdfViewer.applyOverlayUpdate({
          documentId: shellCtx?.documentId || initialDocId,
          overlay
        });
      } catch { /* ignore */ }
    },

    jumpToAnchor(anchor, meta) {
      if (!pdfViewer) return;
      const m = /(?:page|p\.?|第)\s*(\d+)/i.exec(String(anchor || ''));
      const p = m ? Number(m[1]) : Number(meta?.pageNumber);
      if (p && p >= 1) pdfViewer.scrollToPage(p);
    },

    async exportDocument() {
      if (!pdfViewer) return;
      await pdfViewer.exportBakedPdf();
    },

    onLocaleChange(locale) {
      setLegacyLocale(locale);
      pdfViewer?.refreshLocale?.();
    },

    async onRealtimeMessage(msg) {
      const method = msg?.method || msg?.type;
      const payload = msg?.params ?? msg?.payload ?? {};
      if (!pdfViewer) return undefined;

      if (method === 'pdf_focus_highlight') {
        if (payload?.documentId) shellCtx?.setDocumentId(payload.documentId);
        await pdfViewer.applyFocusHighlight(payload);
        shellCtx?.animateLivePointer({
          visible: true,
          phase: 'reading',
          label: payload.statusLabel || tLegacy('replay.demo.pdf1')
        });
        return undefined;
      }

      if (method === 'pdf_render_overlay') {
        if (payload?.documentId) shellCtx?.setDocumentId(payload.documentId);
        await pdfViewer.applyOverlayUpdate(payload);
        shellCtx?.animateLivePointer({
          visible: true,
          phase: 'executing',
          label: tLegacy('replay.demo.pdf3')
        });
        setTimeout(() => shellCtx?.animateLivePointer({ visible: false }), 1200);
        await shellCtx?.refreshTimeline();
        return undefined;
      }

      if (method === 'pdf_render_page_image') {
        if (typeof pdfViewer.renderPageImageForRpc !== 'function') {
          return {
            status: 'canvas_unavailable',
            page_number: payload?.page_number ?? 1,
            fallback_hint: 'Open PdfAgent in the browser to capture a page image.'
          };
        }
        return await pdfViewer.renderPageImageForRpc(payload);
      }

      return undefined;
    }
  }
});
