import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { UniverCanvasBridge } from '../src/Studio.Host/wwwroot/univer-bridge.js';
import { AgentMotionReplayEngine } from '../src/Studio.Host/wwwroot/replay-engine.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '..');

function colToLetters(idx) {
  let n = idx + 1;
  let out = '';
  while (n > 0) {
    const rem = (n - 1) % 26;
    out = String.fromCharCode(65 + rem) + out;
    n = Math.floor((n - 1) / 26);
  }
  return out;
}

function lettersToCol(letters) {
  let idx = 0;
  for (const ch of letters.toUpperCase()) {
    idx = idx * 26 + (ch.charCodeAt(0) - 64);
  }
  return idx - 1;
}

function parseRangeSpec(a, b, c, d) {
  if (typeof a === 'number') {
    return { startRow: a, startColumn: b, endRow: a + (c ?? 1) - 1, endColumn: b + (d ?? 1) - 1 };
  }
  const [p1, p2] = String(a).split(':');
  const m1 = /^([A-Za-z]+)([1-9][0-9]*)$/.exec(p1.trim());
  const m2 = p2 ? /^([A-Za-z]+)([1-9][0-9]*)$/.exec(p2.trim()) : m1;
  return {
    startRow: parseInt(m1[2], 10) - 1,
    startColumn: lettersToCol(m1[1]),
    endRow: parseInt(m2[2], 10) - 1,
    endColumn: lettersToCol(m2[1])
  };
}

function createMockUniver() {
  const styles = {
    s_bold: { bl: 1, bg: { rgb: '#F1F5F9' }, cl: { rgb: '#0F172A' }, ht: 2, n: { pattern: '#,##0' }, fs: 12, tb: 3 }
  };

  const sheets = new Map();
  let nextSheetNum = 1;

  function makeSheet(id, name, initialCellData = {}, mergeData = []) {
    const state = {
      id,
      name,
      rowCount: 100,
      columnCount: 26,
      cellData: structuredClone(initialCellData),
      mergeData: structuredClone(mergeData),
      columnWidths: {},
      frozenRows: 0,
      frozenColumns: 0
    };

    const getCell = (r, c) => state.cellData[String(r)]?.[String(c)] ?? null;
    const ensureCell = (r, c) => {
      if (!state.cellData[String(r)]) state.cellData[String(r)] = {};
      if (!state.cellData[String(r)][String(c)]) state.cellData[String(r)][String(c)] = {};
      return state.cellData[String(r)][String(c)];
    };

    const api = {
      getSheetId: () => state.id,
      getSheetName: () => state.name,
      setName: (n) => { state.name = n; },
      setColumnWidth: (c, w) => { state.columnWidths[c] = w; },
      setFrozenRows: (n) => { state.frozenRows = n; },
      setFrozenColumns: (n) => { state.frozenColumns = n; },
      insertRows: (idx, count) => {
        const next = {};
        for (const [rk, row] of Object.entries(state.cellData)) {
          const r = Number(rk);
          next[String(r >= idx ? r + count : r)] = row;
        }
        state.cellData = next;
      },
      deleteRows: (idx, count) => {
        const next = {};
        for (const [rk, row] of Object.entries(state.cellData)) {
          const r = Number(rk);
          if (r >= idx && r < idx + count) continue;
          next[String(r >= idx + count ? r - count : r)] = row;
        }
        state.cellData = next;
      },
      insertColumns: () => {},
      deleteColumns: () => {},
      getRange: (a, b, c, d) => {
        const bounds = parseRangeSpec(a, b, c, d);
        const appliedStyles = [];
        return {
          getRange: () => bounds,
          activate: () => {},
          getValue: () => getCell(bounds.startRow, bounds.startColumn)?.v ?? null,
          getFormula: () => getCell(bounds.startRow, bounds.startColumn)?.f ?? '',
          getValues: () => {
            const out = [];
            for (let r = bounds.startRow; r <= bounds.endRow; r++) {
              const row = [];
              for (let col = bounds.startColumn; col <= bounds.endColumn; col++) {
                row.push(getCell(r, col)?.v ?? null);
              }
              out.push(row);
            }
            return out;
          },
          getFormulas: () => {
            const out = [];
            for (let r = bounds.startRow; r <= bounds.endRow; r++) {
              const row = [];
              for (let col = bounds.startColumn; col <= bounds.endColumn; col++) {
                row.push(getCell(r, col)?.f ?? '');
              }
              out.push(row);
            }
            return out;
          },
          setValue: (v) => {
            const cell = ensureCell(bounds.startRow, bounds.startColumn);
            if (v === null || v === undefined) {
              delete cell.v;
              delete cell.f;
            } else {
              cell.v = v;
              delete cell.f;
            }
          },
          setFormula: (f) => {
            const cell = ensureCell(bounds.startRow, bounds.startColumn);
            cell.f = f;
            cell.v = f;
          },
          setFontWeight: (v) => { appliedStyles.push({ bold: v === 'bold' }); ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), bl: v === 'bold' ? 1 : 0 }; },
          setFontStyle: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), it: v === 'italic' ? 1 : 0 }; },
          setFontColor: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), cl: { rgb: v } }; },
          setBackgroundColor: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), bg: { rgb: v } }; },
          setNumberFormat: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), n: { pattern: v } }; },
          setHorizontalAlignment: (v) => {
            if (v !== 'left' && v !== 'center' && v !== 'normal') {
              throw new Error(`Invalid horizontal alignment: ${v}`);
            }
            ensureCell(bounds.startRow, bounds.startColumn).s = {
              ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}),
              ht: v === 'center' ? 2 : (v === 'normal' ? 3 : 1)
            };
          },
          setWrap: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), tb: v ? 3 : 1 }; },
          setFontSize: (v) => { ensureCell(bounds.startRow, bounds.startColumn).s = { ...(ensureCell(bounds.startRow, bounds.startColumn).s || {}), fs: v }; },
          merge: () => {
            state.mergeData.push({ startRow: bounds.startRow, startColumn: bounds.startColumn, endRow: bounds.endRow, endColumn: bounds.endColumn });
          },
          breakApart: () => {
            state.mergeData = state.mergeData.filter((m) => !(m.startRow === bounds.startRow && m.startColumn === bounds.startColumn && m.endRow === bounds.endRow && m.endColumn === bounds.endColumn));
          },
          _appliedStyles: appliedStyles
        };
      },
      _state: state
    };

    sheets.set(id, { state, api });
    return api;
  }

  let activeSheet = makeSheet('s1', 'Sales', {
    0: { 0: { v: 'Region', s: 's_bold' }, 1: { v: 'Q3' }, 2: { v: 'Q4' }, 3: { v: 'Growth' } },
    1: { 0: { v: 'North' }, 1: { v: 100 }, 2: { v: 150 }, 3: { v: 0.5, f: '=(C2-B2)/B2' } },
    2: { 0: { v: 'South' }, 1: { v: 200 }, 2: { v: 240 }, 3: { v: 0.2, f: '=(C3-B3)/B3' } },
    3: { 0: { v: 'Total' }, 1: { v: 300, f: '=SUM(B2:B3)' }, 2: { v: 390, f: '=SUM(C2:C3)' }, 3: { v: '=D4', f: '=D4' } }
  }, [{ startRow: 0, startColumn: 0, endRow: 0, endColumn: 0 }]);

  const wb = {
    getId: () => 'wb-1',
    getActiveSheet: () => activeSheet,
    getSheetByName: (name) => [...sheets.values()].find((x) => x.state.name === name)?.api ?? null,
    getSheetBySheetId: (id) => sheets.get(id)?.api ?? null,
    setActiveSheet: (s) => { activeSheet = s; },
    create: (name) => {
      const id = `s${++nextSheetNum}`;
      const created = makeSheet(id, name);
      activeSheet = created;
      return wb;
    },
    deleteSheet: (s) => { sheets.delete(s.getSheetId()); },
    save: () => {
      const sheetObj = {};
      for (const [id, entry] of sheets.entries()) {
        sheetObj[id] = structuredClone(entry.state);
      }
      return { id: 'wb-1', styles, sheets: sheetObj };
    }
  };

  return {
    getActiveWorkbook: () => wb,
    getFormula: () => null,
    _wb: wb,
    _sheets: sheets
  };
}

const cursorEvents = [];
const syncEvents = [];
const visualEvents = [];
const mockUniver = createMockUniver();
const bridge = new UniverCanvasBridge({
  workspaceId: 'ws-test',
  univerAPI: mockUniver,
  onCursorChange: (e) => cursorEvents.push(e),
  onCursorsSync: (e) => syncEvents.push(e),
  onVisualEffect: (e) => visualEvents.push(e)
});

// 1. inspectWorkbook: sheet_names filter, formula_count, merged_ranges, column_profiles
const inspect = bridge.inspectWorkbook({ detail: 'sample', sheet_names: ['Sales'], max_sample_rows: 3 });
assert.equal(inspect.sheets.length, 1);
assert.equal(inspect.sheets[0].formula_count, 5);
assert.deepEqual(inspect.sheets[0].merged_ranges, ['A1']);
const q3Profile = inspect.sheets[0].column_profiles.find((p) => p.column_letter === 'B');
assert.equal(q3Profile.dominant_type, 'number');
assert.equal(q3Profile.sum, 600);
console.log('[PASS] inspectWorkbook profiles, formula_count, merged_ranges');

// 2. readRange: include_formats & pagination
const page1 = bridge.readRange({ sheet_name: 'Sales', range_a1: 'A1:D4', include_formats: true, page_size: 5 });
assert.equal(page1.total_cells, 16);
assert.equal(page1.cells.length, 5);
assert.equal(page1.truncated, true);
assert.equal(page1.next_cursor, '5');
assert.equal(page1.cells[0].format.bold, true);
assert.equal(page1.cells[0].format.horizontal_align, 'center');
assert.equal(page1.cells[0].format.wrap_text, true);
const page2 = bridge.readRange({ sheet_name: 'Sales', range_a1: 'A1:D4', cursor: page1.next_cursor, page_size: 20 });
assert.equal(page2.cells.length, 11);
assert.equal(page2.truncated, false);
assert.equal(page2.next_cursor, null);
console.log('[PASS] readRange formats & cursor pagination');

// 3. focusViewport multi-cursor forwarding
const fp = bridge.focusViewport({ sheet_name: 'Sales', anchor: 'B2:C3', phase: 'reading', status_label: 'Check', cursor_id: 'agent:alpha', agent_name: 'Alpha', color: '#059669' });
assert.equal(fp.cursor_id, 'agent:alpha');
assert.equal(cursorEvents.at(-1).cursorId, 'agent:alpha');
assert.equal(cursorEvents.at(-1).agentName, 'Alpha');
assert.equal(cursorEvents.at(-1).color, '#059669');
console.log('[PASS] focusViewport multi-cursor metadata');

// 4. auditFormulas: circular reference & precedent/dependent trace
const audit = bridge.auditFormulas({ sheet_name: 'Sales', trace_cell_a1: 'B4' });
assert.ok(audit.circular_references.length >= 1, 'Expected circular reference on D4');
assert.deepEqual(audit.trace.direct_precedents, ['Sales!B2', 'Sales!B3']);
console.log('[PASS] auditFormulas cycle detection & trace');

// 5. applyEdits: range_writes, extra styles, unsafe formula block
const blocked = await bridge.applyEdits({
  sheet_name: 'Sales',
  range_writes: [{ start_a1: 'E1', values: [['=WEBSERVICE("http://evil")']] }]
});
assert.equal(blocked.status, 'blocked_unsafe_formula');

const applied = await bridge.applyEdits({
  sheet_name: 'Sales',
  range_writes: [{ start_a1: 'E1', values: [['Note', 'Flag'], ['ok', true]], style: { wrap_text: true, font_size: 11, horizontal_align: 'right', italic: true } }]
});
assert.equal(applied.status, 'ok');
assert.equal(applied.applied_count, 4);
const e1 = mockUniver._sheets.get('s1').state.cellData['0']['4'];
assert.equal(e1.v, 'Note');
assert.equal(e1.s.tb, 3);
assert.equal(e1.s.fs, 11);
assert.equal(e1.s.ht, 3);
assert.equal(e1.s.it, 1);
console.log('[PASS] applyEdits range_writes, styles & unsafe block');

// 6. modifyStructure: merge_cells, unmerge_cells, copy_sheet, insert_rows formula_warnings
const merged = await bridge.modifyStructure({ action: 'merge_cells', sheet_name: 'Sales', range_a1: 'E1:F1' });
assert.equal(merged.status, 'ok');
assert.ok(mockUniver._sheets.get('s1').state.mergeData.some((m) => m.startRow === 0 && m.startColumn === 4 && m.endColumn === 5));
await bridge.modifyStructure({ action: 'unmerge_cells', sheet_name: 'Sales', range_a1: 'E1:F1' });
assert.ok(!mockUniver._sheets.get('s1').state.mergeData.some((m) => m.startRow === 0 && m.startColumn === 4 && m.endColumn === 5));

const inserted = await bridge.modifyStructure({ action: 'insert_rows', sheet_name: 'Sales', index_1based: 4, count: 1 });
assert.ok(inserted.formula_warnings.length >= 1, 'Expected unexpanded SUM warning');

const copied = await bridge.modifyStructure({ action: 'copy_sheet', sheet_name: 'Sales', target_sheet_name: 'SalesCopy' });
assert.equal(copied.sheet_name, 'SalesCopy');
assert.ok(mockUniver._wb.getSheetByName('SalesCopy'));
console.log('[PASS] modifyStructure merge/unmerge/copy_sheet/formula_warnings');

// 7. searchAndReplace in formulas
const fDry = await bridge.searchAndReplace({ sheet_name: 'Sales', query: 'SUM', replace_with: 'AVERAGE', search_in: 'formulas', dry_run: true });
assert.ok(fDry.total_matches >= 2);
assert.equal(fDry.matches[0].kind, 'formula');
const fApply = await bridge.searchAndReplace({ sheet_name: 'Sales', query: 'SUM', replace_with: 'AVERAGE', search_in: 'formulas', dry_run: false });
assert.ok(fApply.replaced_count >= 2);
console.log('[PASS] searchAndReplace search_in=formulas');

// 8. writeTable with summary_row and auto_fit_columns
const wt = await bridge.writeTable({
  sheet_name: 'Report',
  start_a1: 'A1',
  headers: ['Item', 'Amount', 'Qty'],
  rows: [['Pen', 10, 5], ['Book', 25, 2], ['Pen', 10, 5]],
  summary_row: { label: 'Total', metrics: [{ column: 'Amount', func: 'sum' }, { column: 'Qty', func: 'avg' }] },
  style_header: true,
  auto_fit_columns: true,
  create_sheet_if_missing: true
});
assert.equal(wt.status, 'ok');
assert.equal(wt.written_range_a1, 'A1:C5');
assert.equal(wt.summary_row_a1, 'A5:C5');
assert.equal(wt.evaluated_summary.B5.formula, '=SUM(B2:B4)');
assert.equal(wt.evaluated_summary.C5.formula, '=AVERAGE(C2:C4)');
console.log('[PASS] writeTable with summary_row & auto_fit_columns');

// 9. transformRange: deduplicate, sort, fill_down (formula shift), auto_fit_columns, clear_contents
const dedup = await bridge.transformRange({ sheet_name: 'Report', range_a1: 'A1:C4', operation: 'deduplicate', has_header: true });
assert.equal(dedup.removed_rows, 1);

const sorted = await bridge.transformRange({ sheet_name: 'Report', range_a1: 'A1:C3', operation: 'sort', has_header: true, sort_by: 'Amount', sort_desc: true });
assert.equal(sorted.status, 'ok');
const reportSheet = mockUniver._wb.getSheetByName('Report');
assert.equal(reportSheet.getRange('A2').getValue(), 'Book');

// fill_down with absolute & relative refs
reportSheet.getRange('D2').setFormula('=B2*$C$2');
const fd = await bridge.transformRange({ sheet_name: 'Report', range_a1: 'D2:D4', operation: 'fill_down' });
assert.equal(fd.filled_cells, 2);
assert.equal(reportSheet.getRange('D3').getFormula(), '=B3*$C$2');
assert.equal(reportSheet.getRange('D4').getFormula(), '=B4*$C$2');

await bridge.transformRange({ sheet_name: 'Report', range_a1: 'D2:D4', operation: 'clear_contents' });
assert.equal(reportSheet.getRange('D3').getValue(), null);

await bridge.transformRange({ sheet_name: 'Report', range_a1: 'A1:C3', operation: 'auto_fit_columns' });
assert.ok(reportSheet._state.columnWidths[0] >= 64);
console.log('[PASS] transformRange dedupe/sort/fill_down/clear/auto_fit');

// 10. canvas_cursors_sync push handling
await bridge.handleRawMessage(JSON.stringify({ method: 'canvas_cursors_sync', params: { workspaceId: 'ws-test', cursors: [{ cursorId: 'c1' }] } }));
assert.equal(syncEvents.length, 1);
console.log('[PASS] canvas_cursors_sync WebSocket push handler');

// 11. horizontal_align='right' compatibility fallback for Univer bundle typo ('normal' -> RIGHT)
const alignRes = await bridge.applyEdits({
  sheet_name: 'Report',
  edits: [{ a1: 'B2', style: { horizontal_align: 'right' } }]
});
assert.equal(alignRes.status, 'ok');
assert.equal(reportSheet._state.cellData['1']['1'].s.ht, 3);
console.log('[PASS] horizontal_align=right Univer fallback compatibility');

// 12. analyzeCrossSheetRefs: cross-sheet links, sheet graph, broken refs, visual highlight emission
mockUniver._wb.create('Summary');
const summarySheet = mockUniver._wb.getSheetByName('Summary');
summarySheet.getRange('A1').setValue('KPI');
summarySheet.getRange('B1').setValue('Value');
summarySheet.getRange('A2').setValue('SalesQ3');
summarySheet.getRange('B2').setFormula('=Sales!B2+Sales!B3');
summarySheet.getRange('A3').setValue('Broken');
summarySheet.getRange('B3').setFormula('=MissingSheet!A1+1');

const crossRef = bridge.analyzeCrossSheetRefs({ sheet_name: 'Summary', cell_a1: 'B2' });
assert.equal(crossRef.status, 'ok');
assert.ok(crossRef.cross_sheet_edge_count >= 1);
assert.ok(crossRef.broken_reference_count >= 1);
assert.ok(crossRef.focus_trace.direct_precedents.includes('Sales!B2'));
assert.ok(visualEvents.some((e) => e.type === 'highlight'));
console.log('[PASS] analyzeCrossSheetRefs links, broken refs & visual highlight emission');

// 13. debugFormula: root-cause error tracing & visual_trace emission
summarySheet.getRange('A4').setValue('DivZero');
summarySheet.getRange('B4').setFormula('=Sales!B2/0');
summarySheet._state.cellData['3']['1'].v = '#DIV/0!';
summarySheet.getRange('A5').setValue('Propagated');
summarySheet.getRange('B5').setFormula('=B4*10');
summarySheet._state.cellData['4']['1'].v = '#DIV/0!';

const dbg = bridge.debugFormula({ sheet_name: 'Summary', cell_a1: 'B5' });
assert.equal(dbg.status, 'ok');
assert.ok(dbg.report_count >= 1);
assert.equal(dbg.reports[0].error_code, '#DIV/0!');
assert.ok(dbg.reports[0].root_causes.some((r) => r.sheet_name === 'Summary' && r.a1 === 'B4'));
assert.ok(dbg.reports[0].fix_suggestions.length >= 1);
assert.ok(visualEvents.some((e) => e.type === 'formula_trace'));
console.log('[PASS] debugFormula root-cause chain, suggestions & visual trace emission');

// 14. createPivotSummary: native SUMIFS formulas & grand total
mockUniver._wb.create('Orders');
const ordersSheet = mockUniver._wb.getSheetByName('Orders');
const orderRows = [
  ['Region', 'Quarter', 'Amount'],
  ['North', 'Q1', 100],
  ['North', 'Q2', 150],
  ['South', 'Q1', 200],
  ['South', 'Q2', 250]
];
orderRows.forEach((row, rIdx) => row.forEach((val, cIdx) => ordersSheet.getRange(rIdx, cIdx, 1, 1).setValue(val)));

const pivot = await bridge.createPivotSummary({
  source_sheet_name: 'Orders',
  source_range_a1: 'A1:C5',
  row_field: 'Region',
  column_field: 'Quarter',
  value_fields: [{ column: 'Amount', func: 'sum' }],
  target_sheet_name: 'OrdersPivot',
  include_grand_total_row: true,
  include_grand_total_column: true,
  use_dynamic_formulas: true
});
assert.equal(pivot.status, 'ok');
assert.equal(pivot.target_sheet_name, 'OrdersPivot');
assert.equal(pivot.row_keys.length, 2);
assert.equal(pivot.column_keys.length, 2);
const pivotSheet = mockUniver._wb.getSheetByName('OrdersPivot');
assert.ok(pivotSheet.getRange('B2').getFormula().startsWith('=SUMIFS('));
console.log('[PASS] createPivotSummary native SUMIFS formulas & grand total');

// 15. WebSocket push handlers for excel_visual_highlight & excel_formula_trace
const prevVisualCount = visualEvents.length;
await bridge.handleRawMessage(JSON.stringify({
  method: 'excel_visual_highlight',
  params: { regions: [{ sheet_name: 'Sales', range_a1: 'A1:D4', role: 'source', label: 'Source' }] }
}));
await bridge.handleRawMessage(JSON.stringify({
  method: 'excel_formula_trace',
  params: { trace: { target_sheet: 'Summary', target_a1: 'B5', steps: [], edges: [], cross_sheet_jumps: [] } }
}));
assert.equal(visualEvents.length, prevVisualCount + 2);
assert.equal(visualEvents.at(-2).type, 'highlight');
assert.equal(visualEvents.at(-1).type, 'formula_trace');
console.log('[PASS] excel_visual_highlight & excel_formula_trace WebSocket push handlers');

// 16. AgentMotionReplayEngine visual frame recording & demo frames
const replayedVisuals = [];
const replay = new AgentMotionReplayEngine({
  getActiveKind: () => 'excel',
  onVisualFrame: (v) => replayedVisuals.push(v)
});
replay.recordFrame({
  kind: 'excel',
  sheetName: 'Summary',
  anchor: 'B5',
  phase: 'reading',
  label: 'Trace B5',
  highlights: [{ sheet_name: 'Summary', range_a1: 'B4:B5', role: 'error', label: '#DIV/0!' }],
  formulaTrace: { target_sheet: 'Summary', target_a1: 'B5', steps: [], edges: [], cross_sheet_jumps: [] }
});
assert.equal(replay.recordedFrames.length, 1);
assert.equal(replay.recordedFrames[0].highlights.length, 1);
const demoFrames = replay.buildDemoFrames('excel');
assert.ok(demoFrames.some((f) => Array.isArray(f.highlights) && f.highlights.length > 0));
assert.ok(demoFrames.some((f) => f.formulaTrace && Array.isArray(f.formulaTrace.edges)));
if (replay._pruneTimer) clearInterval(replay._pruneTimer);
console.log('[PASS] AgentMotionReplayEngine visual frame recording & Excel demo frames');

// 17. Static CSP audit & bilingual i18n parity check for Excel v3.0 files
const excelHtml = fs.readFileSync(path.join(REPO_ROOT, 'src/Studio.Host/wwwroot/excel.html'), 'utf8');
const excelVisualJs = fs.readFileSync(path.join(REPO_ROOT, 'src/Studio.Host/wwwroot/excel-visual-effects.js'), 'utf8');
assert.ok(!/\sstyle\s*=\s*["']/.test(excelHtml), 'CSP violation: inline style="..." found in excel.html');
assert.ok(!/\son[a-z]+\s*=\s*["']/i.test(excelHtml), 'CSP violation: inline on* handler found in excel.html');
assert.ok(!/style\s*=\s*["']/.test(excelVisualJs), 'CSP violation: inline style="..." HTML attribute found in excel-visual-effects.js');

const i18nSrc = fs.readFileSync(path.join(REPO_ROOT, 'src/Studio.Host/wwwroot/i18n.js'), 'utf8');
const zhStart = i18nSrc.indexOf("'zh-CN':");
const enStart = i18nSrc.indexOf("'en-US':");
const detectStart = i18nSrc.indexOf('function detectInitialLocale', enStart);
assert.ok(zhStart >= 0 && enStart > zhStart && detectStart > enStart, 'Failed to locate zh-CN and en-US blocks in i18n.js');
const zhBlock = i18nSrc.slice(zhStart, enStart);
const enBlock = i18nSrc.slice(enStart, detectStart);
const extractKeys = (block) => new Set([...block.matchAll(/'(excel\.[a-zA-Z0-9_.-]+)'\s*:/g)].map((m) => m[1]));
const zhExcelKeys = extractKeys(zhBlock);
const enExcelKeys = extractKeys(enBlock);
for (const k of zhExcelKeys) {
  assert.ok(enExcelKeys.has(k), `i18n parity mismatch: '${k}' missing in en-US`);
}
for (const k of enExcelKeys) {
  assert.ok(zhExcelKeys.has(k), `i18n parity mismatch: '${k}' missing in zh-CN`);
}
assert.ok(zhExcelKeys.has('excel.trace.toolbarBtn'), 'Expected excel.trace.toolbarBtn key in i18n.js');
console.log(`[PASS] Static CSP audit & bilingual i18n parity (${zhExcelKeys.size} excel.* keys)`);

console.log('ALL 17 EXCEL BRIDGE UNIT CHECKS PASSED.');
