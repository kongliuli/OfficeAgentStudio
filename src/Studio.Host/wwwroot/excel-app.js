// src/Studio.Host/wwwroot/excel-app.js
// Standalone ExcelAgent Workbench powered by Studio.Web.Core + Univer + v3.0 Formula Trace & Visual Effects

import {
  createUniver,
  LocaleType,
  mergeLocales,
  UniverSheetsCorePreset,
  UniverPresetSheetsCoreZhCN
} from './vendor/univer-sheets-bundle.mjs';
import { UniverCanvasBridge } from './univer-bridge.js?v=2.1.1';
import { ExcelVisualEffectsController } from './excel-visual-effects.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  t,
  el
} from './web-core/index.js?v=2.1.1';

registerMessages({
  'zh-CN': {
    'excel.defaultWorkbookName': 'Q4 财务销售汇总',
    'excel.defaultSheetName': '销售统计',
    'excel.exportFailed': '导出表格失败',
    'excel.exportSuccess': '✓ 已导出 {name}.xlsx',
    'excel.exportMessage': '导出表格 {docId}',
    'excel.trace.toolbarBtn': '公式溯源',
    'excel.trace.toolbarBtn.title': '可视化追踪当前工作表公式前驱/后继与错误根因',
    'excel.trace.title': '公式溯源：{cell} · {detail}',
    'excel.trace.errorTitle': '错误溯源：{cell}（{code}）· {detail}',
    'excel.trace.stepInfo': '第 {step}/{total} 步 · {cell}',
    'excel.trace.prev': '◀ 上一步',
    'excel.trace.next': '下一步 ▶',
    'excel.trace.play': '▶ 动画播放',
    'excel.trace.pause': '⏸ 暂停',
    'excel.trace.crossSheetHint': '跨表跳转：',
    'excel.trace.noFormulaToast': '当前工作表未检测到公式单元格',
    'excel.trace.startedToast': '已启动公式溯源动画：{cell}',
    'excel.highlight.source': '源数据区',
    'excel.highlight.target': '目标区域',
    'excel.highlight.pivot': '动态透视表',
    'excel.highlight.error': '错误根因',
    'excel.demo.traceLabel': '溯源增长率公式 D2 ← B2, C2'
  },
  'en-US': {
    'excel.defaultWorkbookName': 'Q4 Financial Sales Summary',
    'excel.defaultSheetName': 'Sales',
    'excel.exportFailed': 'Failed to export workbook',
    'excel.exportSuccess': '✓ Exported {name}.xlsx',
    'excel.exportMessage': 'Export Excel {docId}',
    'excel.trace.toolbarBtn': 'Formula Trace',
    'excel.trace.toolbarBtn.title': 'Visualize formula precedents, dependents, and root-cause error paths',
    'excel.trace.title': 'Formula Trace: {cell} · {detail}',
    'excel.trace.errorTitle': 'Error Trace: {cell} ({code}) · {detail}',
    'excel.trace.stepInfo': 'Step {step}/{total} · {cell}',
    'excel.trace.prev': '◀ Prev',
    'excel.trace.next': 'Next ▶',
    'excel.trace.play': '▶ Animate',
    'excel.trace.pause': '⏸ Pause',
    'excel.trace.crossSheetHint': 'Cross-sheet jump:',
    'excel.trace.noFormulaToast': 'No formula cells detected on the active worksheet',
    'excel.trace.startedToast': 'Formula trace animation started: {cell}',
    'excel.highlight.source': 'Source Range',
    'excel.highlight.target': 'Target Range',
    'excel.highlight.pivot': 'Dynamic Pivot Table',
    'excel.highlight.error': 'Error Root Cause',
    'excel.demo.traceLabel': 'Trace growth formula D2 ← B2, C2'
  }
});

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'excel-main';
const initialDocId = params.get('doc') || 'fin-model-01';
const initialBranchId = params.get('branch') || 'main';

let univerAPI = null;
let bridge = null;
let visualEffects = null;
let shellCtx = null;
let onResizeVisuals = null;

function switchSheetAndFocus(sheetName, anchor = 'A1') {
  const wb = univerAPI?.getActiveWorkbook();
  if (!wb) return;
  if (sheetName) {
    const targetSheet = wb.getSheetByName(sheetName);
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
  shellCtx?.replayEngine?.refreshCursorPositions();
  visualEffects?.refreshLayout();
}

function runToolbarFormulaTrace() {
  const wb = univerAPI?.getActiveWorkbook();
  if (!wb || !bridge) return;
  const activeSheetName = wb.getActiveSheet()?.getSheetName() || null;
  const debugRes = bridge.debugFormula({ sheet_name: activeSheetName });
  if (debugRes?.visual_trace) {
    shellCtx?.showToast(
      t('excel.trace.startedToast', { cell: `${debugRes.visual_trace.target_sheet}!${debugRes.visual_trace.target_a1}` }),
      'warn'
    );
    return;
  }

  const snap = wb.save();
  const sheetSnap = Object.values(snap.sheets ?? {}).find((s) => s.name === activeSheetName)
    ?? Object.values(snap.sheets ?? {})[0];
  let firstFormulaA1 = null;
  if (sheetSnap?.cellData) {
    outer: for (const [rk, rowObj] of Object.entries(sheetSnap.cellData)) {
      for (const [ck, cell] of Object.entries(rowObj ?? {})) {
        if (typeof cell?.f === 'string' && cell.f.trim().startsWith('=')) {
          let n = Number(ck) + 1;
          let letters = '';
          while (n > 0) {
            const rem = (n - 1) % 26;
            letters = String.fromCharCode(65 + rem) + letters;
            n = Math.floor((n - 1) / 26);
          }
          firstFormulaA1 = `${letters}${Number(rk) + 1}`;
          break outer;
        }
      }
    }
  }

  if (!firstFormulaA1) {
    shellCtx?.showToast(t('excel.trace.noFormulaToast'), 'warn');
    return;
  }
  const traceRes = bridge.analyzeCrossSheetRefs({ sheet_name: sheetSnap.name, cell_a1: firstFormulaA1 });
  if (traceRes?.focus_trace) {
    shellCtx?.showToast(t('excel.trace.startedToast', { cell: `${sheetSnap.name}!${firstFormulaA1}` }), 'success');
  }
}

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

    renderTopbarExtras(ctx) {
      const btnTrace = el('button', {
        id: 'btn-formula-trace',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'excel.trace.toolbarBtn',
        'data-i18n-title': 'excel.trace.toolbarBtn.title',
        text: t('excel.trace.toolbarBtn'),
        title: t('excel.trace.toolbarBtn.title'),
        on: { click: () => runToolbarFormulaTrace() }
      });
      const btnHandoff = el('button', {
        id: 'btn-excel-handoff-export',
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
              const data = await (ctx?.apiClient || shellCtx?.apiClient).exportHandoff('excel', {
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
              shellCtx?.appendTrace('excel.handoff.export', { documentId: docId, schemaVersion: artifact?.schemaVersion });
            } catch (err) {
              shellCtx?.showToast(err instanceof Error ? err.message : t('handoff.exportFailed'), 'error');
            }
          }
        }
      });
      return { right: [btnTrace, btnHandoff] };
    },

    async mount(container, ctx) {
      shellCtx = ctx;
      const host = el('div', { id: 'univer-app', className: 'univer-host' });
      const visualLayerEl = el('div', { id: 'excel-visual-layer', className: 'excel-visual-layer', 'aria-hidden': 'true' });
      const traceBarEl = el('div', { id: 'excel-trace-bar', className: 'excel-trace-bar', role: 'region' });
      container.appendChild(host);
      container.appendChild(visualLayerEl);
      container.appendChild(traceBarEl);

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

      visualEffects = new ExcelVisualEffectsController({
        stageEl: container,
        layerEl: visualLayerEl,
        traceBarEl,
        resolveRect: (frame) => ctx.replayEngine?.resolveStageRect?.(frame) ?? null,
        getActiveSheetName: () => univerAPI?.getActiveWorkbook()?.getActiveSheet()?.getSheetName() ?? null,
        onSwitchSheet: (sheetName, a1) => switchSheetAndFocus(sheetName, a1)
      });

      onResizeVisuals = () => visualEffects?.refreshLayout();
      window.addEventListener('resize', onResizeVisuals);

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
        onApprovalRequested: () => ctx.refreshApprovals(),
        onVisualEffect: (evt) => {
          if (!evt || !visualEffects) return;
          if (evt.type === 'highlight' && Array.isArray(evt.regions)) {
            visualEffects.showHighlights(evt.regions);
          } else if (evt.type === 'formula_trace' && evt.trace) {
            visualEffects.showFormulaTrace(evt.trace);
          }
        }
      });
      bridge.connect();

      window.__excelWorkbench = {
        bridge,
        replayEngine: ctx.replayEngine,
        visualEffects,
        switchSheetAndFocus
      };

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
      if (onResizeVisuals) {
        window.removeEventListener('resize', onResizeVisuals);
        onResizeVisuals = null;
      }
      visualEffects?.clearAll();
      visualEffects = null;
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
      switchSheetAndFocus(cursor?.sheetName || null, anchor);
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
