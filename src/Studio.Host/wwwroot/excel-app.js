// src/Studio.Host/wwwroot/excel-app.js
// Standalone ExcelAgent Workbench powered by Studio.Web.Core (zero Word/PDF/PPT dependencies)

import {
  createUniver,
  LocaleType,
  mergeLocales,
  UniverSheetsCorePreset,
  UniverPresetSheetsCoreZhCN
} from './vendor/univer-sheets-bundle.mjs';
import { UniverCanvasBridge } from './univer-bridge.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  t,
  el
} from './web-core/index.js?v=2.1.1';

registerMessages({
  'zh-CN': {
    'excel.defaultWorkbookName': 'Q4 财务销售汇总',
    'excel.defaultSheetName': 'Sales',
    'excel.exportFailed': '导出表格失败',
    'excel.exportSuccess': '✓ 已导出 {name}.xlsx',
    'excel.exportMessage': '导出 Excel {docId}'
  },
  'en-US': {
    'excel.defaultWorkbookName': 'Q4 Financial Sales Summary',
    'excel.defaultSheetName': 'Sales',
    'excel.exportFailed': 'Failed to export workbook',
    'excel.exportSuccess': '✓ Exported {name}.xlsx',
    'excel.exportMessage': 'Export Excel {docId}'
  }
});

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'excel-main';
const initialDocId = params.get('doc') || 'fin-model-01';
const initialBranchId = params.get('branch') || 'main';

let univerAPI = null;
let bridge = null;
let shellCtx = null;

async function loadExcelWorkbookForBranch(docId, targetBranch) {
  if (!bridge) return false;
  try {
    const qs = new URLSearchParams({
      documentId: docId,
      workspaceId,
      branchId: targetBranch
    });
    const res = await fetch(`/api/excel/snapshot?${qs}`);
    if (!res.ok) return false;
    const data = await res.json();
    if (data?.snapshotJson) {
      await bridge.applySnapshotFlickerFree(data.snapshotJson);
      return true;
    }
  } catch (err) {
    shellCtx?.appendTrace('excel.loadBranch.err', { error: err instanceof Error ? err.message : String(err) });
  }
  return false;
}

mountStudioShell({
  container: document.getElementById('studio-root'),
  workspaceId,
  documentId: initialDocId,
  branchId: initialBranchId,
  enableRealtime: false,
  adapter: {
    kind: 'excel',
    defaultDocId: 'fin-model-01',

    async mount(container, ctx) {
      shellCtx = ctx;
      const host = el('div', { id: 'univer-app', className: 'univer-host' });
      container.appendChild(host);

      const created = createUniver({
        locale: LocaleType.ZH_CN,
        locales: { [LocaleType.ZH_CN]: mergeLocales(UniverPresetSheetsCoreZhCN) },
        presets: [UniverSheetsCorePreset({ container: 'univer-app' })]
      });
      univerAPI = created.univerAPI;
      univerAPI.createWorkbook({
        id: ctx.documentId,
        name: t('excel.defaultWorkbookName'),
        sheetOrder: ['sheet-1'],
        sheets: {
          'sheet-1': {
            id: 'sheet-1',
            name: t('excel.defaultSheetName'),
            cellData: {
              0: { 0: { v: 'Region' }, 1: { v: 'Q3 Sales' }, 2: { v: 'Q4 Sales' }, 3: { v: 'QoQ Growth' } },
              1: { 0: { v: 'North' }, 1: { v: 1200 }, 2: { v: 1560 }, 3: { f: '=(C2-B2)/B2' } },
              2: { 0: { v: 'South' }, 1: { v: 980 }, 2: { v: 1120 }, 3: { f: '=(C3-B3)/B3' } }
            }
          }
        }
      });

      bridge = new UniverCanvasBridge({
        workspaceId,
        univerAPI,
        onStatusChange: (online, text) => {
          ctx.setSyncState(
            online ? 'online' : text === 'Connecting...' ? 'connecting' : 'reconnecting'
          );
        },
        onTrace: (tag, detail) => ctx.appendTrace(tag, detail),
        onCursorChange: (cursorEvt) => ctx.animateLivePointer(cursorEvt),
        onCursorsSync: (payload) => ctx.syncCursors(payload?.cursors ?? []),
        onSnapshotCommitted: () => ctx.refreshTimeline(),
        onApprovalRequested: () => ctx.refreshApprovals()
      });
      bridge.connect();

      const graph = await ctx.refreshTimeline();
      const hasCommits = Boolean(graph?.commits && graph.commits.length > 0);
      const loaded = hasCommits
        ? await loadExcelWorkbookForBranch(ctx.documentId, ctx.branchId)
        : false;
      if (!loaded && !hasCommits) {
        await ctx.saveCheckpoint('Initial workbook', true);
      }
    },

    unmount() {
      bridge?.dispose?.();
      bridge = null;
      univerAPI = null;
    },

    async loadDocument(docId, branchId) {
      await loadExcelWorkbookForBranch(docId, branchId);
    },

    async applySnapshot(snapshotJson, options = {}) {
      if (!bridge || !snapshotJson) return;
      await bridge.applySnapshotFlickerFree(snapshotJson, {
        focusSheetName: options?.focusSheetName || null
      });
    },

    getSnapshot() {
      const wb = univerAPI?.getActiveWorkbook();
      return wb ? JSON.stringify(wb.save()) : null;
    },

    getActiveSheetName() {
      return univerAPI?.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null;
    },

    jumpToAnchor(anchor, cursor) {
      const wb = univerAPI?.getActiveWorkbook();
      if (!wb) return;
      if (cursor?.sheetName) {
        const targetSheet = wb.getSheetByName(cursor.sheetName);
        if (targetSheet && wb.getActiveSheet()?.getSheetId() !== targetSheet.getSheetId()) {
          wb.setActiveSheet(targetSheet);
        }
      }
      const activeSheet = wb.getActiveSheet();
      if (activeSheet && anchor) {
        try {
          activeSheet.getRange(anchor).activate();
        } catch { /* ignore */ }
      }
    },

    async exportDocument(docId) {
      const wb = univerAPI?.getActiveWorkbook();
      if (!wb) return;
      const res = await fetch('/api/excel/export', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          documentId: docId,
          snapshotJson: JSON.stringify(wb.save()),
          message: t('excel.exportMessage', { docId })
        })
      });
      const payload = await res.json().catch(() => ({}));
      if (!res.ok) {
        shellCtx?.showToast(payload.error || t('excel.exportFailed'), 'error');
        return;
      }
      shellCtx?.showToast(t('excel.exportSuccess', { name: docId }), 'success');
      if (payload.downloadUrl) {
        window.open(payload.downloadUrl, '_blank', 'noopener');
      }
    }
  }
});
