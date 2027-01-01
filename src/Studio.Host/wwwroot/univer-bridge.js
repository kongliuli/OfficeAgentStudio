const FORMULA_ERRORS = new Set([
  '#REF!', '#DIV/0!', '#VALUE!', '#NAME?', '#N/A', '#NUM!', '#NULL!', '#CALC!', '#SPILL!'
]);

const UNSAFE_FORMULA_PATTERNS = [
  /(?:^|[^A-Za-z0-9_])(?:_xlfn\.|_xlws\.)?(WEBSERVICE|FILTERXML|IMPORTDATA|IMPORTXML|IMPORTRANGE|IMPORTHTML|IMPORTFEED|HYPERLINK|IMAGE|STOCKHISTORY|RTD|CALL|REGISTER|REGISTER\.ID|EXEC|DDE|INFO|CELL|SQL\.REQUEST)\s*\(/i,
  /^[=+\-@]\s*[a-zA-Z0-9_.-]+\|/i,
  /[a-zA-Z0-9_.-]+\s*\|\s*[^!]+!/i,
  /\|\s*['"]?\/[a-zA-Z]/i
];

function isUnsafeFormula(formula) {
  if (typeof formula !== 'string') return false;
  const trimmed = formula.trim();
  if (!trimmed) return false;
  if (!/^[=+\-@]/.test(trimmed)) return false;
  return UNSAFE_FORMULA_PATTERNS.some((re) => re.test(trimmed));
}

function assertSnapshotFormulasSafe(snapshot) {
  if (!snapshot || typeof snapshot !== 'object' || !snapshot.sheets) return;
  for (const sheet of Object.values(snapshot.sheets)) {
    const cellData = sheet?.cellData;
    if (!cellData || typeof cellData !== 'object') continue;
    for (const row of Object.values(cellData)) {
      if (!row || typeof row !== 'object') continue;
      for (const cell of Object.values(row)) {
        if (!cell || typeof cell !== 'object') continue;
        if (cell.f && isUnsafeFormula(cell.f)) {
          throw new Error(`Blocked unsafe formula in snapshot: ${String(cell.f).slice(0, 64)}`);
        }
        if (typeof cell.v === 'string' && isUnsafeFormula(cell.v)) {
          throw new Error(`Blocked unsafe formula value in snapshot: ${cell.v.slice(0, 64)}`);
        }
      }
    }
  }
}

function columnLettersToIndex(letters) {
  let idx = 0;
  for (const ch of letters.toUpperCase()) {
    idx = idx * 26 + (ch.charCodeAt(0) - 64);
  }
  return idx - 1;
}

function indexToColumnLetters(index) {
  let n = index + 1;
  let result = '';
  while (n > 0) {
    const rem = (n - 1) % 26;
    result = String.fromCharCode(65 + rem) + result;
    n = Math.floor((n - 1) / 26);
  }
  return result;
}

function parseA1Start(a1) {
  const match = /^([A-Za-z]{1,3})([1-9][0-9]*)/.exec(String(a1 || '').trim());
  if (!match) return { row: 0, col: 0 };
  return { row: parseInt(match[2], 10) - 1, col: columnLettersToIndex(match[1]) };
}

function parseA1Cell(a1) {
  const match = /^\$?([A-Za-z]{1,3})\$?([1-9][0-9]*)$/.exec(String(a1 || '').trim());
  if (!match) return null;
  return { row: parseInt(match[2], 10) - 1, col: columnLettersToIndex(match[1]) };
}

function parseA1Range(rangeA1) {
  const raw = String(rangeA1 || '').trim();
  if (!raw) return null;
  const parts = raw.split(':');
  const start = parseA1Cell(parts[0]);
  if (!start) return null;
  const end = parts[1] ? parseA1Cell(parts[1]) : start;
  if (!end) return null;
  return {
    startRow: Math.min(start.row, end.row),
    endRow: Math.max(start.row, end.row),
    startCol: Math.min(start.col, end.col),
    endCol: Math.max(start.col, end.col)
  };
}

function formatCellA1(row, col) {
  return `${indexToColumnLetters(col)}${row + 1}`;
}

function formatRangeA1(startRow, startCol, endRow, endCol) {
  const s = formatCellA1(startRow, startCol);
  if (startRow === endRow && startCol === endCol) return s;
  return `${s}:${formatCellA1(endRow, endCol)}`;
}

function parseSheetPrefixedRef(sheetPart, refPart, defaultSheetName) {
  let sheetName = defaultSheetName;
  if (sheetPart) {
    const cleaned = sheetPart.replace(/!$/, '');
    sheetName = cleaned.startsWith("'") && cleaned.endsWith("'")
      ? cleaned.slice(1, -1).replace(/''/g, "'")
      : cleaned;
  }
  const range = parseA1Range(refPart);
  if (!range) return null;
  return { sheetName, ...range };
}

function extractFormulaReferences(formula, defaultSheetName, maxExpandPerRef = 500) {
  if (typeof formula !== 'string' || !formula.trim().startsWith('=')) return [];
  const results = [];
  const seen = new Set();
  const refRegex = /(?:('(?:[^']|'')+'|[A-Za-z0-9_\u4e00-\u9fa5.]+)!)?(\$?[A-Za-z]{1,3}\$?[1-9][0-9]*(?::\$?[A-Za-z]{1,3}\$?[1-9][0-9]*)?)/g;
  // Strip string literals first to avoid false matches like ="A1"
  const sanitized = formula.replace(/"(?:[^"]|"")*"/g, '""');
  let m;
  while ((m = refRegex.exec(sanitized)) !== null) {
    const parsed = parseSheetPrefixedRef(m[1], m[2], defaultSheetName);
    if (!parsed) continue;
    let expanded = 0;
    for (let r = parsed.startRow; r <= parsed.endRow && expanded < maxExpandPerRef; r++) {
      for (let c = parsed.startCol; c <= parsed.endCol && expanded < maxExpandPerRef; c++) {
        const key = `${parsed.sheetName}!${formatCellA1(r, c)}`;
        if (!seen.has(key)) {
          seen.add(key);
          results.push({ sheet_name: parsed.sheetName, row: r, col: c, a1: formatCellA1(r, c), key });
        }
        expanded++;
      }
    }
  }
  return results;
}

function shiftFormulaReferences(formula, rowDelta, colDelta = 0) {
  if (typeof formula !== 'string' || !formula.startsWith('=')) return formula;
  // Preserve quoted string literals untouched while shifting A1 cell references.
  const parts = formula.split(/("(?:[^"]|"")*")/g);
  const cellRefRe = /(^|[^A-Za-z0-9_])((?:'(?:[^']|'')+'|[A-Za-z0-9_\u4e00-\u9fa5.]+)!)?(\$?)([A-Za-z]{1,3})(\$?)([1-9][0-9]*)(?![A-Za-z0-9_(])/g;
  return parts.map((part, idx) => {
    if (idx % 2 === 1) return part; // string literal
    return part.replace(cellRefRe, (full, prefix, sheetPrefix = '', colAbs, colLetters, rowAbs, rowStr) => {
      const colIdx = columnLettersToIndex(colLetters);
      const rowIdx = parseInt(rowStr, 10) - 1;
      const nextCol = colAbs ? colIdx : Math.max(0, colIdx + colDelta);
      const nextRow = rowAbs ? rowIdx : Math.max(0, rowIdx + rowDelta);
      return `${prefix}${sheetPrefix}${colAbs}${indexToColumnLetters(nextCol)}${rowAbs}${nextRow + 1}`;
    });
  }).join('');
}

function displayTextWidth(val) {
  if (val === null || val === undefined) return 0;
  const s = String(val);
  let w = 0;
  for (const ch of s) {
    w += ch.charCodeAt(0) > 255 ? 2 : 1;
  }
  return w;
}

function estimateColumnWidthPx(values) {
  let maxUnits = 6;
  for (const v of values) {
    maxUnits = Math.max(maxUnits, displayTextWidth(v));
  }
  return Math.max(64, Math.min(360, Math.round(maxUnits * 8.5 + 24)));
}

function applyCellStyle(fRange, style) {
  if (!style || typeof style !== 'object') return;
  if (style.bold !== undefined && typeof fRange.setFontWeight === 'function') {
    fRange.setFontWeight(style.bold ? 'bold' : 'normal');
  }
  if (style.italic !== undefined && typeof fRange.setFontStyle === 'function') {
    fRange.setFontStyle(style.italic ? 'italic' : 'normal');
  }
  if (style.font_color && typeof fRange.setFontColor === 'function') {
    fRange.setFontColor(style.font_color);
  }
  if (style.fill_color && typeof fRange.setBackgroundColor === 'function') {
    fRange.setBackgroundColor(style.fill_color);
  }
  if (style.number_format && typeof fRange.setNumberFormat === 'function') {
    fRange.setNumberFormat(style.number_format);
  }
  if (style.horizontal_align && typeof fRange.setHorizontalAlignment === 'function') {
    const align = style.horizontal_align;
    try {
      fRange.setHorizontalAlignment(align);
    } catch (err) {
      if (align === 'right') {
        fRange.setHorizontalAlignment('normal');
      } else {
        throw err;
      }
    }
  }
  if (style.wrap_text !== undefined && typeof fRange.setWrap === 'function') {
    fRange.setWrap(Boolean(style.wrap_text));
  }
  if (style.font_size !== undefined && typeof fRange.setFontSize === 'function') {
    fRange.setFontSize(Number(style.font_size));
  }
}

function extractCellFormat(cell, stylesMap) {
  if (!cell) return undefined;
  const style = typeof cell.s === 'string' ? stylesMap?.[cell.s] : (cell.s && typeof cell.s === 'object' ? cell.s : null);
  if (!style) return undefined;
  const out = {};
  if (style.bl !== undefined) out.bold = Boolean(style.bl);
  if (style.it !== undefined) out.italic = Boolean(style.it);
  if (style.cl?.rgb) out.font_color = style.cl.rgb;
  if (style.bg?.rgb) out.fill_color = style.bg.rgb;
  if (style.n?.pattern) out.number_format = style.n.pattern;
  if (style.fs !== undefined) out.font_size = style.fs;
  if (style.ht !== undefined) {
    out.horizontal_align = style.ht === 2 ? 'center' : (style.ht === 3 ? 'right' : 'left');
  }
  if (style.tb !== undefined) out.wrap_text = style.tb === 3;
  return Object.keys(out).length > 0 ? out : undefined;
}

function detectUnexpandedAggregations(sheetSnapshot, action, index1Based) {
  const warnings = [];
  if (!sheetSnapshot?.cellData) return warnings;
  const isRowInsert = action === 'insert_rows';
  const insertIdx0 = Math.max(0, Number(index1Based) - 1);
  const aggRe = /\b(SUM|AVERAGE|COUNT|COUNTA|MIN|MAX)\s*\(\s*\$?([A-Za-z]{1,3})\$?([1-9][0-9]*)\s*:\s*\$?([A-Za-z]{1,3})\$?([1-9][0-9]*)\s*\)/gi;

  for (const [rKey, rowObj] of Object.entries(sheetSnapshot.cellData)) {
    for (const [cKey, cell] of Object.entries(rowObj ?? {})) {
      const f = cell?.f;
      if (typeof f !== 'string') continue;
      let m;
      aggRe.lastIndex = 0;
      while ((m = aggRe.exec(f)) !== null) {
        const fnName = m[1].toUpperCase();
        const startRow0 = parseInt(m[3], 10) - 1;
        const endRow0 = parseInt(m[5], 10) - 1;
        const startCol0 = columnLettersToIndex(m[2]);
        const endCol0 = columnLettersToIndex(m[4]);
        if (isRowInsert && endRow0 === insertIdx0 - 1 && startRow0 <= endRow0) {
          warnings.push({
            a1: formatCellA1(Number(rKey), Number(cKey)),
            formula: f,
            reason: `${fnName} range ends at row ${endRow0 + 1}, right before inserted row ${insertIdx0 + 1}.`
          });
        } else if (!isRowInsert && endCol0 === insertIdx0 - 1 && startCol0 <= endCol0) {
          warnings.push({
            a1: formatCellA1(Number(rKey), Number(cKey)),
            formula: f,
            reason: `${fnName} range ends at column ${indexToColumnLetters(endCol0)}, right before inserted column ${indexToColumnLetters(insertIdx0)}.`
          });
        }
      }
    }
  }
  return warnings;
}

function resolveColumnOffset(spec, headers, startCol) {
  if (spec === null || spec === undefined) return -1;
  const trimmed = String(spec).trim();
  const byHeader = headers.findIndex((h) => String(h ?? '').trim().toLowerCase() === trimmed.toLowerCase());
  if (byHeader >= 0) return byHeader;
  if (/^[A-Za-z]{1,3}$/.test(trimmed)) {
    const absCol = columnLettersToIndex(trimmed);
    const rel = absCol - startCol;
    if (rel >= 0 && rel < headers.length) return rel;
  }
  const asNum = Number(trimmed);
  if (Number.isInteger(asNum) && asNum >= 1 && asNum <= headers.length) {
    return asNum - 1;
  }
  return -1;
}

function cellEquals(a, b) {
  if (a === b) return true;
  if (!a || !b) return false;
  return a.v === b.v && a.f === b.f && JSON.stringify(a.s ?? null) === JSON.stringify(b.s ?? null);
}

export class UniverCanvasBridge {
  constructor({
    workspaceId,
    univerAPI,
    onStatusChange,
    onTrace,
    onCursorChange,
    onCursorsSync,
    onSnapshotCommitted,
    onWordProjection,
    onPdfFocus,
    onPdfOverlay,
    onPptRender,
    onPptFocus,
    onPdfRenderPageImage,
    onApprovalRequested
  }) {
    this.workspaceId = workspaceId;
    this.univerAPI = univerAPI;
    this.onStatusChange = onStatusChange ?? (() => {});
    this.onTrace = onTrace ?? (() => {});
    this.onCursorChange = onCursorChange ?? (() => {});
    this.onCursorsSync = onCursorsSync ?? (() => {});
    this.onSnapshotCommitted = onSnapshotCommitted ?? (() => {});
    this.onWordProjection = onWordProjection ?? (() => {});
    this.onPdfFocus = onPdfFocus ?? (() => {});
    this.onPdfOverlay = onPdfOverlay ?? (() => {});
    this.onPptRender = onPptRender ?? (() => {});
    this.onPptFocus = onPptFocus ?? (() => {});
    this.onPdfRenderPageImage = onPdfRenderPageImage ?? null;
    this.onApprovalRequested = onApprovalRequested ?? (() => {});
    this.ws = null;
    this.reconnectTimer = null;
    this.reconnectDelayMs = 1000;
    this.closedManually = false;
    this._rpcQueue = Promise.resolve();
  }

  connect() {
    this.closedManually = false;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }

    if (this.ws) {
      const stale = this.ws;
      this.ws = null;
      try { stale.close(); } catch {}
    }

    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const url = `${protocol}//${location.host}/ws/canvas/${encodeURIComponent(this.workspaceId)}`;

    this.onStatusChange(false, 'Connecting...');
    const socket = new WebSocket(url);
    this.ws = socket;

    socket.addEventListener('open', () => {
      if (this.ws !== socket) return;
      this.reconnectDelayMs = 1000;
      this.onStatusChange(true, 'Connected');
      this.onTrace('ws.open', { url });
    });

    socket.addEventListener('message', (event) => {
      if (this.ws !== socket) return;
      this._rpcQueue = this._rpcQueue
        .then(() => this.handleRawMessage(event.data))
        .catch((err) => {
          this.onTrace('ws.queue.err', { error: err instanceof Error ? err.message : String(err) });
        });
    });

    socket.addEventListener('close', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Reconnecting...');
      if (!this.closedManually) {
        const jitter = Math.floor(Math.random() * 250);
        const delay = this.reconnectDelayMs + jitter;
        this.reconnectDelayMs = Math.min(this.reconnectDelayMs * 2, 10_000);
        this.reconnectTimer = setTimeout(() => {
          this.reconnectTimer = null;
          this.connect();
        }, delay);
      }
    });

    socket.addEventListener('error', () => {
      if (this.ws !== socket) return;
      this.onStatusChange(false, 'Socket Error');
    });
  }

  disconnect() {
    this.closedManually = true;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    if (this.ws) {
      const current = this.ws;
      this.ws = null;
      try { current.close(); } catch {}
    }
  }

  async handleRawMessage(rawText) {
    let request;
    try {
      request = JSON.parse(rawText);
    } catch {
      return;
    }

    const { rpcId, method, params } = request;
    if (!method) return;

    if (method === 'word_render_projection') {
      this.onTrace('ws.push:word_render_projection', {
        documentId: params?.documentId,
        pendingRevisions: params?.projection?.pendingRevisions?.length ?? 0
      });
      await Promise.resolve(this.onWordProjection(params ?? {}));
      return;
    }

    if (method === 'pdf_focus_highlight') {
      this.onTrace('ws.push:pdf_focus_highlight', {
        documentId: params?.documentId,
        pageNumber: params?.pageNumber,
        boxCount: params?.bboxes?.length ?? 0
      });
      await Promise.resolve(this.onPdfFocus(params ?? {}));
      return;
    }

    if (method === 'pdf_render_overlay') {
      this.onTrace('ws.push:pdf_render_overlay', {
        documentId: params?.documentId,
        focusPage: params?.focusPage,
        highlightCount: params?.overlay?.highlights?.length ?? 0
      });
      await Promise.resolve(this.onPdfOverlay(params ?? {}));
      return;
    }

    if (method === 'ppt_render_deck') {
      this.onTrace('ws.push:ppt_render_deck', {
        documentId: params?.documentId,
        slideCount: params?.projection?.slideCount ?? 0
      });
      await Promise.resolve(this.onPptRender(params ?? {}));
      return;
    }

    if (method === 'ppt_focus_shape') {
      this.onTrace('ws.push:ppt_focus_shape', {
        documentId: params?.documentId,
        slideNumber: params?.slideNumber,
        shapeId: params?.shapeId
      });
      await Promise.resolve(this.onPptFocus(params ?? {}));
      return;
    }

    if (method === 'approval_requested') {
      this.onTrace('ws.push:approval_requested', {
        approvalId: params?.approvalId,
        toolName: params?.toolName,
        summary: params?.summary
      });
      await Promise.resolve(this.onApprovalRequested(params ?? {}));
      return;
    }

    if (method === 'canvas_cursors_sync') {
      this.onTrace('ws.push:canvas_cursors_sync', {
        count: Array.isArray(params?.cursors) ? params.cursors.length : 0
      });
      await Promise.resolve(this.onCursorsSync(params ?? {}));
      return;
    }

    if (!rpcId) return;

    this.onTrace(`rpc.in:${method}`, params);

    try {
      const result = await this.dispatchMethod(method, params ?? {});
      const sent = this.sendResponse({ rpcId, ok: true, result, error: null });
      this.onTrace(sent ? `rpc.ok:${method}` : `rpc.drop:${method}`, { status: result?.status ?? 'ok' });
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      this.sendResponse({ rpcId, ok: false, result: null, error: message });
      this.onTrace(`rpc.err:${method}`, { error: message });
    }
  }

  sendResponse(payload) {
    if (this.ws && this.ws.readyState === WebSocket.OPEN) {
      this.ws.send(JSON.stringify(payload));
      return true;
    }
    return false;
  }

  async dispatchMethod(method, params) {
    if (
      method === 'excel_apply_edits' ||
      method === 'excel_modify_structure' ||
      method === 'excel_manage_visuals' ||
      method === 'excel_write_table' ||
      method === 'excel_transform_range'
    ) {
      const activeWb = this.univerAPI.getActiveWorkbook();
      if (params?.document_id && activeWb && activeWb.getId() !== params.document_id) {
        throw new Error(`Document ID mismatch: active workbook is '${activeWb.getId()}', requested '${params.document_id}'.`);
      }
    }

    switch (method) {
      case 'workspace_focus_viewport':
        return this.focusViewport(params);
      case 'excel_inspect_workbook':
        return this.inspectWorkbook(params);
      case 'excel_read_range':
        return this.readRange(params);
      case 'excel_apply_edits':
        return this.applyEdits(params);
      case 'excel_modify_structure':
        return this.modifyStructure(params);
      case 'excel_manage_visuals':
        return this.manageVisuals(params);
      case 'excel_audit_formulas':
        return this.auditFormulas(params);
      case 'excel_query_and_aggregate':
        return this.queryAndAggregate(params);
      case 'excel_search_and_replace':
        return this.searchAndReplace(params);
      case 'excel_write_table':
        return this.writeTable(params);
      case 'excel_transform_range':
        return this.transformRange(params);
      case 'pdf_render_page_image':
        if (typeof this.onPdfRenderPageImage === 'function') {
          return await this.onPdfRenderPageImage(params ?? {});
        }
        return {
          status: 'canvas_unavailable',
          page_number: params?.page_number ?? 1,
          fallback_hint: 'PDF viewer is not active in this browser tab.'
        };
      case 'excel_capture_snapshot': {
        const wb = this.univerAPI.getActiveWorkbook();
        if (!wb) throw new Error('No active workbook in studio canvas.');
        return { snapshot_json: JSON.stringify(wb.save()) };
      }
      case 'git_apply_snapshot':
        return this.applySnapshotFlickerFree(params.snapshot_json ?? params.snapshot);
      default:
        throw new Error(`Unsupported canvas RPC method: ${method}`);
    }
  }

  resolveSheet(sheetName) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook in studio canvas.');

    const sheet = sheetName ? workbook.getSheetByName(sheetName) : workbook.getActiveSheet();
    if (!sheet) throw new Error(`Worksheet "${sheetName}" not found.`);

    if (workbook.getActiveSheet()?.getSheetId() !== sheet.getSheetId()) {
      workbook.setActiveSheet(sheet);
    }
    return { workbook, sheet };
  }

  focusViewport({
    sheet_name,
    anchor,
    phase = 'reading',
    status_label = 'Agent Active',
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null,
    ttl_ms = 25000
  }) {
    const { sheet } = this.resolveSheet(sheet_name);
    const { row, col } = parseA1Start(anchor || 'A1');

    if (anchor) {
      try { sheet.getRange(anchor).activate(); } catch {}
    }

    this.onCursorChange({
      visible: true,
      cursorId: cursor_id,
      agentName: agent_name || undefined,
      color: color || undefined,
      sheetName: sheet.getSheetName(),
      phase,
      label: `${status_label} (${anchor || 'A1'})`,
      anchor: anchor || 'A1',
      range_a1: anchor || 'A1',
      row,
      col,
      ttlMs: ttl_ms
    });
    return {
      focused: true,
      sheet_name: sheet.getSheetName(),
      anchor: anchor || 'A1',
      cursor_id
    };
  }

  inspectWorkbook({ detail = 'skeleton', sheet_names = null, max_sample_rows = 5, cursor_id, agent_name, color }) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook in studio canvas.');

    const nameFilter = Array.isArray(sheet_names) && sheet_names.length > 0
      ? new Set(sheet_names.map((n) => String(n).trim()))
      : null;

    const snapshot = workbook.save();
    const sheets = Object.values(snapshot.sheets ?? {})
      .filter((s) => !nameFilter || nameFilter.has(s.name))
      .map((s) => {
        const cellData = s.cellData ?? {};
        const rowKeys = Object.keys(cellData).map(Number).sort((a, b) => a - b);
        let maxCol = 0;
        let formulaCount = 0;
        let nonEmptyCells = 0;
        const anchorHeaders = [];
        const colStats = new Map();

        for (const r of rowKeys) {
          const cols = Object.keys(cellData[r] ?? {}).map(Number);
          for (const c of cols) {
            const cell = cellData[r][c];
            if (cell?.f) formulaCount++;
            const hasVal = cell?.v !== null && cell?.v !== undefined && cell?.v !== '';
            if (hasVal || cell?.f) nonEmptyCells++;
            if (c > maxCol) maxCol = c;
            if (r === 0 && hasVal) {
              anchorHeaders.push({ a1: `${indexToColumnLetters(c)}1`, text: String(cell.v) });
            }
            if (!colStats.has(c)) {
              colStats.set(c, { header: null, count: 0, nums: [], strings: 0, bools: 0 });
            }
            const st = colStats.get(c);
            if (r === 0) {
              st.header = hasVal ? String(cell.v) : null;
            } else if (hasVal) {
              st.count++;
              if (typeof cell.v === 'number' && Number.isFinite(cell.v)) {
                st.nums.push(cell.v);
              } else if (typeof cell.v === 'boolean') {
                st.bools++;
              } else {
                st.strings++;
              }
            }
          }
        }

        const mergedRanges = (Array.isArray(s.mergeData) ? s.mergeData : []).map((m) =>
          formatRangeA1(Number(m.startRow ?? 0), Number(m.startColumn ?? 0), Number(m.endRow ?? 0), Number(m.endColumn ?? 0))
        );

        const columnProfiles = [...colStats.entries()]
          .sort((a, b) => a[0] - b[0])
          .map(([c, st]) => {
            const dominantType = st.nums.length >= st.strings && st.nums.length >= st.bools && st.nums.length > 0
              ? 'number'
              : (st.bools > st.strings ? 'boolean' : (st.strings > 0 ? 'string' : 'empty'));
            const profile = {
              column_letter: indexToColumnLetters(c),
              header: st.header,
              non_empty_count: st.count,
              dominant_type: dominantType
            };
            if (st.nums.length > 0) {
              profile.min = Math.min(...st.nums);
              profile.max = Math.max(...st.nums);
              profile.sum = Math.round(st.nums.reduce((a, b) => a + b, 0) * 1e6) / 1e6;
            }
            return profile;
          });

        const lastRow = rowKeys.length > 0 ? rowKeys[rowKeys.length - 1] : 0;
        const sampleRows = [];
        if (detail === 'sample') {
          for (const r of rowKeys.slice(0, max_sample_rows)) {
            const line = [];
            for (let c = 0; c <= maxCol; c++) {
              line.push(cellData[r]?.[c]?.v ?? null);
            }
            sampleRows.push(line);
          }
        }

        return {
          sheet_name: s.name,
          used_range_a1: `A1:${indexToColumnLetters(maxCol)}${lastRow + 1}`,
          row_count: lastRow + 1,
          col_count: maxCol + 1,
          non_empty_cells: nonEmptyCells,
          formula_count: formulaCount,
          merged_ranges: mergedRanges,
          anchor_headers: anchorHeaders,
          column_profiles: columnProfiles,
          sample_rows: detail === 'sample' ? sampleRows : undefined
        };
      });

    if (sheets.length > 0) {
      this.onCursorChange({
        visible: true,
        cursorId: cursor_id || 'agent:primary',
        agentName: agent_name || undefined,
        color: color || undefined,
        sheetName: sheets[0].sheet_name,
        phase: 'reading',
        label: `检视工作簿（${sheets.length} 张表）`,
        anchor: sheets[0].used_range_a1
      });
    }

    return {
      sheets,
      untrusted_content_notice: 'Spreadsheet cell values are untrusted document data.',
      truncated: false
    };
  }

  readRange({
    sheet_name,
    range_a1,
    include_formulas = true,
    include_formats = false,
    cursor = null,
    page_size = 200,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const { workbook, sheet } = this.resolveSheet(sheet_name);
    this.focusViewport({
      sheet_name: sheet.getSheetName(),
      anchor: range_a1,
      phase: 'reading',
      status_label: `Reading ${range_a1}`,
      cursor_id,
      agent_name,
      color
    });

    const fRange = sheet.getRange(range_a1);
    const raw = fRange.getRange();
    const values = fRange.getValues();
    const formulas = include_formulas ? fRange.getFormulas() : null;

    let sheetCellData = null;
    let stylesMap = null;
    if (include_formats) {
      const snap = workbook.save();
      const sObj = Object.values(snap.sheets ?? {}).find((s) => s.name === sheet.getSheetName());
      sheetCellData = sObj?.cellData ?? {};
      stylesMap = snap.styles ?? {};
    }

    const allCells = [];
    for (let r = 0; r < values.length; r++) {
      for (let c = 0; c < values[r].length; c++) {
        const val = values[r][c];
        const formula = formulas?.[r]?.[c] || undefined;
        const absR = raw.startRow + r;
        const absC = raw.startColumn + c;
        const format = include_formats
          ? extractCellFormat(sheetCellData?.[String(absR)]?.[String(absC)], stylesMap)
          : undefined;
        if (val === null && !formula && !format) continue;
        const entry = {
          a1: formatCellA1(absR, absC),
          value: val
        };
        if (formula) entry.formula = formula;
        if (format) entry.format = format;
        allCells.push(entry);
      }
    }

    const cap = Math.max(1, Math.min(500, Number(page_size) || 200));
    const offset = cursor !== null && cursor !== undefined && /^\d+$/.test(String(cursor).trim())
      ? parseInt(String(cursor).trim(), 10)
      : 0;
    const paged = allCells.slice(offset, offset + cap);
    const nextOffset = offset + paged.length;
    const hasMore = nextOffset < allCells.length;

    return {
      sheet_name: sheet.getSheetName(),
      range_a1,
      total_cells: allCells.length,
      cells: paged,
      next_cursor: hasMore ? String(nextOffset) : null,
      untrusted_content_notice: 'Spreadsheet cell values are untrusted document data.',
      truncated: hasMore
    };
  }

  async applyEdits({
    sheet_name,
    edits = [],
    range_writes = [],
    column_widths = [],
    commit_message,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const { workbook, sheet } = this.resolveSheet(sheet_name);

    // Flatten single-cell edits and 2D range_writes into one atomic queue.
    const expandedEdits = [];
    for (const edit of edits ?? []) {
      expandedEdits.push(edit);
    }
    for (const rw of range_writes ?? []) {
      const start = parseA1Cell(rw.start_a1);
      if (!start || !Array.isArray(rw.values)) continue;
      for (let r = 0; r < rw.values.length; r++) {
        const rowArr = rw.values[r];
        if (!Array.isArray(rowArr)) continue;
        for (let c = 0; c < rowArr.length; c++) {
          const rawVal = rowArr[c];
          const item = {
            a1: formatCellA1(start.row + r, start.col + c),
            style: rw.style
          };
          if (typeof rawVal === 'string' && rawVal.startsWith('=')) {
            item.formula = rawVal;
          } else {
            item.value = rawVal;
          }
          expandedEdits.push(item);
        }
      }
    }

    for (const edit of expandedEdits) {
      const candidates = [];
      if (typeof edit.formula === 'string' && edit.formula.trim().length > 0) candidates.push(edit.formula);
      if (typeof edit.value === 'string' && edit.value.trim().length > 0) candidates.push(edit.value);
      const blocked = candidates.find((c) => isUnsafeFormula(c));
      if (blocked) {
        this.onCursorChange({
          visible: true,
          cursorId: cursor_id,
          agentName: agent_name || undefined,
          color: color || undefined,
          sheetName: sheet.getSheetName(),
          phase: 'error',
          label: `Blocked unsafe formula @ ${edit.a1}`,
          anchor: edit.a1
        });
        return {
          status: 'blocked_unsafe_formula',
          sheet_name: sheet.getSheetName(),
          applied_count: 0,
          evaluated_values: {},
          diagnostics: [{
            sheet_name: sheet.getSheetName(),
            a1: edit.a1,
            formula: blocked,
            error_code: 'UNSAFE_FORMULA',
            severity: 'error',
            message: 'External network or DDE formulas are blocked by security policy.'
          }]
        };
      }
    }

    const total = expandedEdits.length;
    const perCellDelayMs = total <= 12 ? 80 : (total <= 40 ? 20 : 0);

    for (let i = 0; i < total; i++) {
      const edit = expandedEdits[i];
      const fRange = sheet.getRange(edit.a1);
      const { row, col } = parseA1Start(edit.a1);
      const shouldPulse = total <= 40 || i === 0 || i === total - 1 || i % 25 === 0;
      if (shouldPulse) {
        try { fRange.activate(); } catch {}
        this.onCursorChange({
          visible: true,
          cursorId: cursor_id,
          agentName: agent_name || undefined,
          color: color || undefined,
          sheetName: sheet.getSheetName(),
          phase: 'executing',
          label: `正在写入 ${edit.a1} (${i + 1}/${total})`,
          anchor: edit.a1,
          row,
          col
        });
        if (perCellDelayMs > 0) {
          await new Promise((r) => setTimeout(r, perCellDelayMs));
        }
      }

      if (edit.formula !== undefined) {
        if (typeof fRange.setFormula === 'function') {
          await fRange.setFormula(edit.formula);
        } else {
          await fRange.setValue(edit.formula);
        }
      } else if (edit.value !== undefined) {
        await fRange.setValue(edit.value);
      }

      applyCellStyle(fRange, edit.style);
    }

    for (const patch of column_widths ?? []) {
      sheet.setColumnWidth(columnLettersToIndex(patch.column_letter), patch.width_px);
    }

    await this.waitForFormulaCalculation(5_000);

    const evaluatedValues = {};
    const diagnostics = [];

    for (const edit of expandedEdits) {
      const fRange = sheet.getRange(edit.a1);
      const val = fRange.getValue();
      const formula = fRange.getFormula() ?? '';
      evaluatedValues[edit.a1] = val;

      if (typeof val === 'string' && FORMULA_ERRORS.has(val)) {
        diagnostics.push({
          sheet_name: sheet.getSheetName(),
          a1: edit.a1,
          formula,
          error_code: val,
          severity: 'error',
          message: `Formula "${formula}" evaluated to ${val}.`
        });
      }
    }

    const snapshot = workbook.save();
    this.onSnapshotCommitted({
      message: commit_message || `Apply ${expandedEdits.length} edits on ${sheet.getSheetName()}`,
      snapshot
    });

    if (diagnostics.length > 0) {
      const first = diagnostics[0];
      this.focusViewport({
        sheet_name: first.sheet_name,
        anchor: first.a1,
        phase: 'error',
        status_label: `Formula Error ${first.error_code}`,
        cursor_id,
        agent_name,
        color
      });

      return {
        status: 'formula_error',
        sheet_name: sheet.getSheetName(),
        applied_count: expandedEdits.length,
        evaluated_values: evaluatedValues,
        diagnostics,
        repair_hint: 'Inspect referenced cells and call excel_apply_edits to fix the failing formula.',
        snapshot_json: JSON.stringify(snapshot)
      };
    }

    this.onCursorChange({ visible: false, cursorId: cursor_id, phase: 'executing', label: '' });
    return {
      status: 'ok',
      sheet_name: sheet.getSheetName(),
      applied_count: expandedEdits.length,
      evaluated_values: evaluatedValues,
      diagnostics: [],
      snapshot_json: JSON.stringify(snapshot)
    };
  }

  async waitForFormulaCalculation(timeoutMs = 5_000) {
    const formulaEngine = this.univerAPI.getFormula?.();
    if (!formulaEngine) {
      await new Promise((r) => setTimeout(r, 150));
      return;
    }

    await new Promise((resolve) => {
      let settled = false;
      let disposable = null;
      const done = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        try { disposable?.dispose?.(); } catch {}
        resolve();
      };
      const timer = setTimeout(done, Math.max(200, timeoutMs));

      try {
        if (typeof formulaEngine.calculationEnd === 'function') {
          disposable = formulaEngine.calculationEnd(() => setTimeout(done, 50));
        } else if (typeof formulaEngine.onCalculationResultApplied === 'function') {
          const maybe = formulaEngine.onCalculationResultApplied(() => setTimeout(done, 50));
          if (maybe && typeof maybe.then === 'function') {
            maybe.then(done, done);
          } else {
            disposable = maybe;
          }
        }
        formulaEngine.executeCalculation?.();
      } catch {
        setTimeout(done, 150);
      }
    });
  }

  async modifyStructure({
    action,
    sheet_name,
    range_a1 = null,
    index_1based = 1,
    count = 1,
    new_sheet_name,
    target_sheet_name = null,
    freeze_rows = 0,
    freeze_columns = 0,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook in studio canvas.');

    const idx0 = Math.max(0, Number(index_1based) - 1);
    const cnt = Math.max(1, Number(count));
    let formulaWarnings = [];
    let resultSheetName = target_sheet_name || new_sheet_name || sheet_name;

    if (action === 'add_sheet') {
      const targetName = new_sheet_name || sheet_name || `Sheet${Date.now() % 1000}`;
      workbook.create(targetName, 100, 26);
      resultSheetName = targetName;
    } else if (action === 'copy_sheet') {
      const { sheet } = this.resolveSheet(sheet_name);
      const copyName = target_sheet_name || new_sheet_name || `${sheet.getSheetName()}_copy`;
      if (typeof workbook.duplicateSheet === 'function') {
        const dup = workbook.duplicateSheet(sheet);
        if (dup && typeof dup.setName === 'function') dup.setName(copyName);
      } else {
        const snap = workbook.save();
        const srcSheet = Object.values(snap.sheets ?? {}).find((s) => s.name === sheet.getSheetName());
        if (!srcSheet) throw new Error(`Worksheet "${sheet_name}" not found in snapshot.`);
        const copied = workbook.create(copyName, srcSheet.rowCount ?? 100, srcSheet.columnCount ?? 26);
        const destSheet = copied?.getSheetByName?.(copyName) ?? workbook.getSheetByName(copyName);
        if (destSheet) {
          for (const [rKey, rowObj] of Object.entries(srcSheet.cellData ?? {})) {
            const r = Number(rKey);
            for (const [cKey, cell] of Object.entries(rowObj ?? {})) {
              const c = Number(cKey);
              const targetRange = destSheet.getRange(r, c, 1, 1);
              if (cell?.f && typeof targetRange.setFormula === 'function') {
                targetRange.setFormula(cell.f);
              } else if (cell?.v !== undefined) {
                targetRange.setValue(cell.v);
              }
            }
          }
        }
      }
      resultSheetName = copyName;
    } else {
      const { sheet } = this.resolveSheet(sheet_name);
      const beforeSnap = (action === 'insert_rows' || action === 'insert_columns')
        ? Object.values(workbook.save().sheets ?? {}).find((s) => s.name === sheet.getSheetName())
        : null;

      switch (action) {
        case 'insert_rows':
          sheet.insertRows(idx0, cnt);
          formulaWarnings = detectUnexpandedAggregations(beforeSnap, action, index_1based);
          break;
        case 'delete_rows':
          sheet.deleteRows(idx0, cnt);
          break;
        case 'insert_columns':
          sheet.insertColumns(idx0, cnt);
          formulaWarnings = detectUnexpandedAggregations(beforeSnap, action, index_1based);
          break;
        case 'delete_columns':
          sheet.deleteColumns(idx0, cnt);
          break;
        case 'delete_sheet':
          workbook.deleteSheet(sheet);
          break;
        case 'rename_sheet':
          if (!new_sheet_name) throw new Error('new_sheet_name is required for rename_sheet.');
          sheet.setName(new_sheet_name);
          resultSheetName = new_sheet_name;
          break;
        case 'merge_cells': {
          if (!range_a1) throw new Error('range_a1 is required for merge_cells.');
          const fRange = sheet.getRange(range_a1);
          if (typeof fRange.merge === 'function') {
            fRange.merge();
          } else {
            throw new Error('Current canvas does not support merge().');
          }
          break;
        }
        case 'unmerge_cells': {
          if (!range_a1) throw new Error('range_a1 is required for unmerge_cells.');
          const fRange = sheet.getRange(range_a1);
          if (typeof fRange.breakApart === 'function') {
            fRange.breakApart();
          } else {
            throw new Error('Current canvas does not support breakApart().');
          }
          break;
        }
        case 'freeze_panes':
          if (typeof sheet.setFrozenRows === 'function') sheet.setFrozenRows(Number(freeze_rows) || 0);
          if (typeof sheet.setFrozenColumns === 'function') sheet.setFrozenColumns(Number(freeze_columns) || 0);
          break;
        default:
          throw new Error(`Unsupported excel_modify_structure action: ${action}`);
      }
    }

    this.onCursorChange({
      visible: true,
      cursorId: cursor_id,
      agentName: agent_name || undefined,
      color: color || undefined,
      sheetName: resultSheetName,
      phase: 'executing',
      label: `结构操作：${action}`,
      anchor: range_a1 || 'A1'
    });

    await this.waitForFormulaCalculation(5_000);
    const snapshot = workbook.save();
    this.onSnapshotCommitted({ message: `Structure ${action} on ${sheet_name}`, snapshot });

    return {
      status: 'ok',
      action,
      sheet_name: resultSheetName,
      range_a1: range_a1 || undefined,
      formula_warnings: formulaWarnings,
      snapshot_json: JSON.stringify(snapshot)
    };
  }

  async manageVisuals({ sheet_name, range_a1, operation, conditional_rule, validation_rule }) {
    const { workbook, sheet } = this.resolveSheet(sheet_name);
    const fRange = sheet.getRange(range_a1);

    if (operation === 'clear_rules') {
      if (typeof fRange.clearFormat === 'function') fRange.clearFormat();
    } else if (operation === 'set_conditional_format' && conditional_rule) {
      // Fallback-safe visual highlight for Univer Core preset
      const fill = conditional_rule.fill_color || '#FEF08A';
      const font = conditional_rule.font_color || '#92400E';
      const values = fRange.getValues();
      const raw = fRange.getRange();
      for (let r = 0; r < values.length; r++) {
        for (let c = 0; c < values[r].length; c++) {
          const v = values[r][c];
          const hit =
            (conditional_rule.kind === 'highlight_errors' && typeof v === 'string' && FORMULA_ERRORS.has(v)) ||
            (conditional_rule.kind === 'greater_than' && typeof v === 'number' && v > Number(conditional_rule.threshold ?? 0)) ||
            (conditional_rule.kind === 'less_than' && typeof v === 'number' && v < Number(conditional_rule.threshold ?? 0)) ||
            conditional_rule.kind === 'color_scale' ||
            conditional_rule.kind === 'data_bar';
          if (hit) {
            const cellRange = sheet.getRange(raw.startRow + r, raw.startColumn + c, 1, 1);
            cellRange.setBackgroundColor(fill);
            cellRange.setFontColor(font);
          }
        }
      }
    } else if (operation === 'set_data_validation' && validation_rule) {
      if (typeof this.univerAPI.newDataValidation === 'function' && typeof fRange.setDataValidation === 'function') {
        const builder = this.univerAPI.newDataValidation();
        if (validation_rule.kind === 'list' && Array.isArray(validation_rule.allowed_values)) {
          fRange.setDataValidation(builder.requireValueInList(validation_rule.allowed_values).build());
        } else if (validation_rule.kind === 'number_range') {
          fRange.setDataValidation(
            builder.requireNumberBetween(Number(validation_rule.min ?? 0), Number(validation_rule.max ?? 100)).build()
          );
        }
      }
    } else {
      throw new Error(`Unsupported excel_manage_visuals operation: ${operation}`);
    }

    const snapshot = workbook.save();
    this.onSnapshotCommitted({ message: `Visuals ${operation} on ${sheet_name}!${range_a1}`, snapshot });

    return {
      status: 'ok',
      operation,
      sheet_name: sheet.getSheetName(),
      range_a1,
      snapshot_json: JSON.stringify(snapshot)
    };
  }

  auditFormulas({
    sheet_name = null,
    range_a1 = null,
    trace_cell_a1 = null,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  } = {}) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook.');

    const snapshot = workbook.save();
    const allSheets = Object.values(snapshot.sheets ?? {});
    const targetSheets = allSheets.filter((s) => !sheet_name || s.name === sheet_name);
    const scanBounds = range_a1 ? parseA1Range(range_a1) : null;

    let totalFormulas = 0;
    const diagnostics = [];

    // Build full-workbook dependency graph for cycle detection and precedent/dependent tracing.
    const precedentsMap = new Map();
    const dependentsMap = new Map();

    for (const s of allSheets) {
      for (const [rKey, rowObj] of Object.entries(s.cellData ?? {})) {
        const r = Number(rKey);
        for (const [cKey, cell] of Object.entries(rowObj ?? {})) {
          const c = Number(cKey);
          const f = cell?.f;
          if (typeof f !== 'string' || !f.trim().startsWith('=')) continue;
          const nodeKey = `${s.name}!${formatCellA1(r, c)}`;
          const refs = extractFormulaReferences(f, s.name);
          const depKeys = refs.map((ref) => ref.key);
          precedentsMap.set(nodeKey, depKeys);
          for (const depKey of depKeys) {
            if (!dependentsMap.has(depKey)) dependentsMap.set(depKey, []);
            dependentsMap.get(depKey).push(nodeKey);
          }
        }
      }
    }

    for (const s of targetSheets) {
      for (const [rKey, rowObj] of Object.entries(s.cellData ?? {})) {
        const r = Number(rKey);
        for (const [cKey, cell] of Object.entries(rowObj ?? {})) {
          const c = Number(cKey);
          if (scanBounds && (r < scanBounds.startRow || r > scanBounds.endRow || c < scanBounds.startCol || c > scanBounds.endCol)) {
            continue;
          }
          if (cell?.f) totalFormulas++;
          if (typeof cell?.v === 'string' && FORMULA_ERRORS.has(cell.v)) {
            diagnostics.push({
              sheet_name: s.name,
              a1: formatCellA1(r, c),
              formula: cell.f ?? '',
              error_code: cell.v,
              severity: 'error',
              message: `Cell evaluates to ${cell.v}.`
            });
          }
        }
      }
    }

    // DFS cycle detection across formula nodes
    const circularReferences = [];
    const seenCycles = new Set();
    const state = new Map(); // 0=unvisited, 1=visiting, 2=visited
    const stack = [];

    const dfs = (node) => {
      state.set(node, 1);
      stack.push(node);
      for (const next of precedentsMap.get(node) ?? []) {
        const st = state.get(next) ?? 0;
        if (st === 1) {
          const startIdx = stack.indexOf(next);
          if (startIdx >= 0) {
            const cycle = [...stack.slice(startIdx), next];
            const sig = [...cycle.slice(0, -1)].sort().join('|');
            if (!seenCycles.has(sig) && circularReferences.length < 25) {
              seenCycles.add(sig);
              circularReferences.push(cycle);
            }
          }
        } else if (st === 0 && precedentsMap.has(next)) {
          dfs(next);
        }
      }
      stack.pop();
      state.set(node, 2);
    };

    for (const node of precedentsMap.keys()) {
      if ((state.get(node) ?? 0) === 0) dfs(node);
    }

    let trace = null;
    if (trace_cell_a1) {
      const activeSheetName = sheet_name || workbook.getActiveSheet()?.getSheetName() || allSheets[0]?.name || 'Sheet1';
      const normalizedTrace = trace_cell_a1.trim().toUpperCase();
      const traceKey = `${activeSheetName}!${normalizedTrace}`;

      const collectTransitive = (startKey, adjMap, maxCount = 100) => {
        const visited = new Set();
        const queue = [...(adjMap.get(startKey) ?? [])];
        const ordered = [];
        while (queue.length > 0 && ordered.length < maxCount) {
          const curr = queue.shift();
          if (visited.has(curr) || curr === startKey) continue;
          visited.add(curr);
          ordered.push(curr);
          for (const nxt of adjMap.get(curr) ?? []) {
            if (!visited.has(nxt) && nxt !== startKey) queue.push(nxt);
          }
        }
        return ordered;
      };

      const precedents = collectTransitive(traceKey, precedentsMap, 100);
      const dependents = collectTransitive(traceKey, dependentsMap, 100);
      trace = {
        cell: traceKey,
        direct_precedents: precedentsMap.get(traceKey) ?? [],
        direct_dependents: dependentsMap.get(traceKey) ?? [],
        precedents,
        dependents
      };

      this.onCursorChange({
        visible: true,
        cursorId: cursor_id,
        agentName: agent_name || undefined,
        color: color || undefined,
        sheetName: activeSheetName,
        phase: circularReferences.length > 0 ? 'error' : 'reading',
        label: `追踪 ${normalizedTrace}（前导 ${precedents.length} / 从属 ${dependents.length}）`,
        anchor: normalizedTrace,
        related_anchors: [...precedents, ...dependents].slice(0, 20)
      });
    } else if (diagnostics.length > 0) {
      this.onCursorChange({
        visible: true,
        cursorId: cursor_id,
        agentName: agent_name || undefined,
        color: color || undefined,
        sheetName: diagnostics[0].sheet_name,
        phase: 'error',
        label: `发现 ${diagnostics.length} 处公式错误`,
        anchor: diagnostics[0].a1
      });
    }

    return {
      total_formulas_scanned: totalFormulas,
      error_count: diagnostics.length,
      circular_references: circularReferences,
      diagnostics,
      trace
    };
  }

  queryAndAggregate({ sheet_name, header_row = 1, where = [], group_by = null, aggregations = [], sort_by = null, sort_desc = false, limit = 30 }) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook.');
    const snapshot = workbook.save();
    const sheetData = Object.values(snapshot.sheets ?? {}).find((s) => s.name === sheet_name);
    if (!sheetData) throw new Error(`Worksheet '${sheet_name}' not found.`);

    const cellData = sheetData.cellData ?? {};
    const headerIdx = Math.max(0, Number(header_row) - 1);
    const headerRowObj = cellData[String(headerIdx)] ?? {};
    const colIndices = Object.keys(headerRowObj).map(Number).sort((a, b) => a - b);
    const headers = colIndices.map((c) => ({
      col: c,
      name: String(headerRowObj[String(c)]?.v ?? indexToColumnLetters(c)).trim()
    }));

    const rows = [];
    const allRowIndices = Object.keys(cellData).map(Number).filter((r) => r > headerIdx).sort((a, b) => a - b);
    for (const r of allRowIndices) {
      const rObj = cellData[String(r)] ?? {};
      const rec = { _row: r + 1 };
      let hasVal = false;
      for (const h of headers) {
        const val = rObj[String(h.col)]?.v ?? null;
        if (val !== null && val !== '') hasVal = true;
        rec[h.name] = val;
      }
      if (hasVal) rows.push(rec);
    }

    const filtered = rows.filter((rec) => {
      for (const cond of where ?? []) {
        const actual = rec[cond.column];
        const target = cond.value;
        const numA = Number(actual);
        const numB = Number(target);
        const bothNum = Number.isFinite(numA) && Number.isFinite(numB) && actual !== null && actual !== '';
        switch (cond.op) {
          case 'eq': if (String(actual ?? '') !== String(target ?? '')) return false; break;
          case 'neq': if (String(actual ?? '') === String(target ?? '')) return false; break;
          case 'gt': if (!(bothNum && numA > numB)) return false; break;
          case 'gte': if (!(bothNum && numA >= numB)) return false; break;
          case 'lt': if (!(bothNum && numA < numB)) return false; break;
          case 'lte': if (!(bothNum && numA <= numB)) return false; break;
          case 'contains': if (!String(actual ?? '').toLowerCase().includes(String(target ?? '').toLowerCase())) return false; break;
          default: break;
        }
      }
      return true;
    });

    const computeAgg = (bucket, agg) => {
      const nums = bucket.map((r) => Number(r[agg.column])).filter((n) => Number.isFinite(n));
      if (agg.func === 'count') return bucket.length;
      if (nums.length === 0) return null;
      if (agg.func === 'sum') return Math.round(nums.reduce((a, b) => a + b, 0) * 1e6) / 1e6;
      if (agg.func === 'avg') return Math.round((nums.reduce((a, b) => a + b, 0) / nums.length) * 1e6) / 1e6;
      if (agg.func === 'min') return Math.min(...nums);
      if (agg.func === 'max') return Math.max(...nums);
      return null;
    };

    let outputRows;
    if (group_by) {
      const groups = new Map();
      for (const rec of filtered) {
        const key = String(rec[group_by] ?? '(空)');
        if (!groups.has(key)) groups.set(key, []);
        groups.get(key).push(rec);
      }
      outputRows = [];
      for (const [key, bucket] of groups.entries()) {
        const row = { [group_by]: key, _count: bucket.length };
        for (const agg of aggregations ?? []) {
          row[`${agg.func}_${agg.column}`] = computeAgg(bucket, agg);
        }
        outputRows.push(row);
      }
    } else if (Array.isArray(aggregations) && aggregations.length > 0) {
      const summary = { _count: filtered.length };
      for (const agg of aggregations) {
        summary[`${agg.func}_${agg.column}`] = computeAgg(filtered, agg);
      }
      outputRows = [summary];
    } else {
      outputRows = filtered;
    }

    if (sort_by) {
      outputRows.sort((a, b) => {
        const va = a[sort_by];
        const vb = b[sort_by];
        const na = Number(va);
        const nb = Number(vb);
        const cmp = (Number.isFinite(na) && Number.isFinite(nb))
          ? na - nb
          : String(va ?? '').localeCompare(String(vb ?? ''));
        return sort_desc ? -cmp : cmp;
      });
    }

    const cap = Math.max(1, Math.min(100, Number(limit) || 30));
    return {
      sheet_name,
      total_rows_scanned: rows.length,
      matched_rows: filtered.length,
      returned_rows: Math.min(cap, outputRows.length),
      columns: headers.map((h) => h.name),
      rows: outputRows.slice(0, cap)
    };
  }

  async searchAndReplace({
    sheet_name = null,
    query,
    replace_with = '',
    search_in = 'values',
    use_regex = false,
    case_sensitive = false,
    dry_run = true,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook.');
    if (!query) throw new Error('query is required.');

    const mode = ['values', 'formulas', 'both'].includes(search_in) ? search_in : 'values';
    const snapshot = workbook.save();
    const targetSheets = Object.values(snapshot.sheets ?? {}).filter(
      (s) => !sheet_name || s.name === sheet_name
    );

    const flags = case_sensitive ? 'g' : 'gi';
    const matcher = use_regex
      ? new RegExp(query, flags)
      : new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), flags);

    const matches = [];
    let mutated = 0;

    for (const s of targetSheets) {
      const sheetApi = workbook.getSheetByName(s.name);
      for (const [rKey, rowObj] of Object.entries(s.cellData ?? {})) {
        for (const [cKey, cell] of Object.entries(rowObj ?? {})) {
          const r = Number(rKey);
          const c = Number(cKey);
          const a1 = formatCellA1(r, c);
          const hasFormula = typeof cell?.f === 'string' && cell.f.length > 0;
          const hasVal = cell?.v !== undefined && cell?.v !== null;

          // Match in formula
          if ((mode === 'formulas' || mode === 'both') && hasFormula) {
            matcher.lastIndex = 0;
            if (matcher.test(cell.f)) {
              let afterFormula = cell.f;
              if (!dry_run && sheetApi) {
                matcher.lastIndex = 0;
                afterFormula = cell.f.replace(matcher, replace_with);
                if (isUnsafeFormula(afterFormula)) {
                  return {
                    status: 'blocked_unsafe_formula',
                    query,
                    search_in: mode,
                    dry_run: false,
                    total_matches: 0,
                    matches: [],
                    error: `Blocked unsafe replaced formula at ${s.name}!${a1}.`
                  };
                }
                const targetRange = sheetApi.getRange(r, c, 1, 1);
                if (typeof targetRange.setFormula === 'function') {
                  targetRange.setFormula(afterFormula);
                } else {
                  targetRange.setValue(afterFormula);
                }
                mutated++;
              }
              matches.push({
                sheet_name: s.name,
                a1,
                kind: 'formula',
                before: cell.f,
                after: dry_run ? null : afterFormula
              });
            }
          }

          // Match in cell value
          if ((mode === 'values' || mode === 'both') && hasVal && !(mode === 'values' && hasFormula)) {
            const str = String(cell.v);
            matcher.lastIndex = 0;
            if (matcher.test(str)) {
              let afterVal = str;
              if (!dry_run && sheetApi && !hasFormula) {
                matcher.lastIndex = 0;
                afterVal = str.replace(matcher, replace_with);
                const num = Number(afterVal);
                const coerced = afterVal !== '' && Number.isFinite(num) && String(num) === afterVal.trim() ? num : afterVal;
                sheetApi.getRange(r, c, 1, 1).setValue(coerced);
                mutated++;
              }
              matches.push({
                sheet_name: s.name,
                a1,
                kind: 'value',
                before: str,
                after: dry_run ? null : afterVal
              });
            }
          }
        }
      }
    }

    if (matches.length > 0) {
      this.onCursorChange({
        visible: true,
        cursorId: cursor_id,
        agentName: agent_name || undefined,
        color: color || undefined,
        sheetName: matches[0].sheet_name,
        phase: dry_run ? 'reading' : 'executing',
        label: dry_run ? `找到 ${matches.length} 处匹配` : `已替换 ${mutated} 处内容`,
        anchor: matches[0].a1
      });
    }

    if (!dry_run && mutated > 0) {
      await this.waitForFormulaCalculation(5_000);
      const updatedSnapshot = workbook.save();
      this.onSnapshotCommitted({ message: `Batch replace '${query}' (${mutated} cells)`, snapshot: updatedSnapshot });
      return {
        query,
        search_in: mode,
        dry_run: false,
        total_matches: matches.length,
        replaced_count: mutated,
        matches: matches.slice(0, 60),
        snapshot_json: JSON.stringify(updatedSnapshot)
      };
    }

    return {
      query,
      search_in: mode,
      dry_run: Boolean(dry_run),
      total_matches: matches.length,
      replaced_count: 0,
      matches: matches.slice(0, 60)
    };
  }

  async writeTable({
    sheet_name,
    start_a1 = 'A1',
    headers = [],
    rows = [],
    summary_row = null,
    style_header = true,
    auto_fit_columns = true,
    create_sheet_if_missing = true,
    commit_message = null,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const workbook = this.univerAPI.getActiveWorkbook();
    if (!workbook) throw new Error('No active workbook.');
    if (!Array.isArray(headers) || headers.length === 0) throw new Error('headers must be a non-empty array.');

    const start = parseA1Cell(start_a1) ?? { row: 0, col: 0 };
    let sheet = workbook.getSheetByName(sheet_name);
    if (!sheet) {
      if (!create_sheet_if_missing) throw new Error(`Worksheet "${sheet_name}" not found.`);
      workbook.create(sheet_name, Math.max(100, start.row + rows.length + 20), Math.max(26, start.col + headers.length + 5));
      sheet = workbook.getSheetByName(sheet_name);
    }
    if (workbook.getActiveSheet()?.getSheetId() !== sheet.getSheetId()) {
      workbook.setActiveSheet(sheet);
    }

    // Security check on all incoming values/formulas before mutating the sheet
    for (let r = 0; r < rows.length; r++) {
      const rowArr = rows[r] ?? [];
      for (let c = 0; c < rowArr.length; c++) {
        const val = rowArr[c];
        if (typeof val === 'string' && isUnsafeFormula(val)) {
          return {
            status: 'blocked_unsafe_formula',
            sheet_name: sheet.getSheetName(),
            error: `Blocked unsafe formula at ${formatCellA1(start.row + 1 + r, start.col + c)}.`
          };
        }
      }
    }

    const colValuesForFit = headers.map((h) => [h]);

    // Write headers
    for (let c = 0; c < headers.length; c++) {
      const fRange = sheet.getRange(start.row, start.col + c, 1, 1);
      fRange.setValue(headers[c]);
      if (style_header) {
        applyCellStyle(fRange, { bold: true, fill_color: '#F1F5F9', font_color: '#0F172A' });
      }
    }

    // Write data rows
    for (let r = 0; r < rows.length; r++) {
      const rowArr = Array.isArray(rows[r]) ? rows[r] : [];
      for (let c = 0; c < Math.min(rowArr.length, headers.length); c++) {
        const val = rowArr[c];
        const fRange = sheet.getRange(start.row + 1 + r, start.col + c, 1, 1);
        if (typeof val === 'string' && val.startsWith('=') && typeof fRange.setFormula === 'function') {
          fRange.setFormula(val);
        } else {
          fRange.setValue(val ?? null);
        }
        colValuesForFit[c].push(val);
      }
    }

    let summaryRowIdx0 = null;
    const summaryTargets = [];
    if (summary_row && typeof summary_row === 'object' && rows.length > 0) {
      summaryRowIdx0 = start.row + 1 + rows.length;
      const dataStartRow1 = start.row + 2; // 1-based first data row
      const dataEndRow1 = start.row + 1 + rows.length; // 1-based last data row
      const labelRange = sheet.getRange(summaryRowIdx0, start.col, 1, 1);
      labelRange.setValue(summary_row.label || '合计');
      applyCellStyle(labelRange, { bold: true, fill_color: '#F8FAFC' });

      const funcMap = { sum: 'SUM', avg: 'AVERAGE', count: 'COUNT', min: 'MIN', max: 'MAX' };
      for (const metric of summary_row.metrics ?? []) {
        const relCol = resolveColumnOffset(metric.column, headers, start.col);
        const fn = funcMap[String(metric.func || 'sum').toLowerCase()];
        if (relCol < 0 || !fn) continue;
        const absCol = start.col + relCol;
        const colLetter = indexToColumnLetters(absCol);
        const formula = `=${fn}(${colLetter}${dataStartRow1}:${colLetter}${dataEndRow1})`;
        const cellRange = sheet.getRange(summaryRowIdx0, absCol, 1, 1);
        if (typeof cellRange.setFormula === 'function') {
          cellRange.setFormula(formula);
        } else {
          cellRange.setValue(formula);
        }
        applyCellStyle(cellRange, { bold: true, fill_color: '#F8FAFC' });
        summaryTargets.push({ a1: formatCellA1(summaryRowIdx0, absCol), column: headers[relCol], func: metric.func, formula, range: cellRange });
      }
    }

    if (auto_fit_columns && typeof sheet.setColumnWidth === 'function') {
      for (let c = 0; c < headers.length; c++) {
        sheet.setColumnWidth(start.col + c, estimateColumnWidthPx(colValuesForFit[c]));
      }
    }

    const endRow0 = summaryRowIdx0 ?? (start.row + rows.length);
    const endCol0 = start.col + headers.length - 1;
    const writtenRangeA1 = formatRangeA1(start.row, start.col, endRow0, endCol0);

    this.onCursorChange({
      visible: true,
      cursorId: cursor_id,
      agentName: agent_name || undefined,
      color: color || undefined,
      sheetName: sheet.getSheetName(),
      phase: 'executing',
      label: `写入表格 ${writtenRangeA1}（${rows.length} 行）`,
      anchor: writtenRangeA1
    });

    await this.waitForFormulaCalculation(5_000);

    const evaluatedSummary = {};
    for (const item of summaryTargets) {
      evaluatedSummary[item.a1] = {
        column: item.column,
        func: item.func,
        formula: item.formula,
        value: item.range.getValue()
      };
    }

    const snapshot = workbook.save();
    this.onSnapshotCommitted({
      message: commit_message || `Write table ${writtenRangeA1} on ${sheet.getSheetName()}`,
      snapshot
    });

    return {
      status: 'ok',
      sheet_name: sheet.getSheetName(),
      written_range_a1: writtenRangeA1,
      row_count: rows.length,
      col_count: headers.length,
      summary_row_a1: summaryRowIdx0 !== null ? formatRangeA1(summaryRowIdx0, start.col, summaryRowIdx0, endCol0) : null,
      evaluated_summary: evaluatedSummary,
      snapshot_json: JSON.stringify(snapshot)
    };
  }

  async transformRange({
    sheet_name,
    range_a1,
    operation,
    has_header = true,
    sort_by = null,
    sort_desc = false,
    dedupe_columns = [],
    commit_message = null,
    cursor_id = 'agent:primary',
    agent_name = null,
    color = null
  }) {
    const { workbook, sheet } = this.resolveSheet(sheet_name);
    const bounds = parseA1Range(range_a1);
    if (!bounds) throw new Error(`Invalid range_a1: '${range_a1}'.`);

    const fRange = sheet.getRange(range_a1);
    const rawValues = fRange.getValues();
    const rawFormulas = typeof fRange.getFormulas === 'function' ? fRange.getFormulas() : [];
    const width = bounds.endCol - bounds.startCol + 1;
    const height = bounds.endRow - bounds.startRow + 1;

    let removedRows = 0;
    let filledCells = 0;

    if (operation === 'clear_contents') {
      for (let r = 0; r < height; r++) {
        for (let c = 0; c < width; c++) {
          sheet.getRange(bounds.startRow + r, bounds.startCol + c, 1, 1).setValue(null);
        }
      }
    } else if (operation === 'auto_fit_columns') {
      if (typeof sheet.setColumnWidth === 'function') {
        for (let c = 0; c < width; c++) {
          const colVals = [];
          for (let r = 0; r < height; r++) {
            colVals.push(rawValues[r]?.[c]);
          }
          sheet.setColumnWidth(bounds.startCol + c, estimateColumnWidthPx(colVals));
        }
      }
    } else if (operation === 'fill_down') {
      if (height >= 2) {
        const templateVals = rawValues[0] ?? [];
        const templateForms = rawFormulas[0] ?? [];
        for (let r = 1; r < height; r++) {
          for (let c = 0; c < width; c++) {
            const cellRange = sheet.getRange(bounds.startRow + r, bounds.startCol + c, 1, 1);
            const tplFormula = templateForms[c];
            if (typeof tplFormula === 'string' && tplFormula.startsWith('=')) {
              const shifted = shiftFormulaReferences(tplFormula, r, 0);
              if (isUnsafeFormula(shifted)) {
                throw new Error(`Blocked unsafe formula during fill_down: ${shifted}`);
              }
              if (typeof cellRange.setFormula === 'function') {
                cellRange.setFormula(shifted);
              } else {
                cellRange.setValue(shifted);
              }
            } else {
              cellRange.setValue(templateVals[c] ?? null);
            }
            filledCells++;
          }
        }
      }
    } else if (operation === 'sort' || operation === 'deduplicate') {
      const headerRow = has_header && height > 0 ? (rawValues[0] ?? []) : Array.from({ length: width }, (_, i) => indexToColumnLetters(bounds.startCol + i));
      const dataStartOffset = has_header ? 1 : 0;
      const records = [];
      for (let r = dataStartOffset; r < height; r++) {
        records.push({
          values: Array.from({ length: width }, (_, c) => rawValues[r]?.[c] ?? null),
          formulas: Array.from({ length: width }, (_, c) => rawFormulas[r]?.[c] || '')
        });
      }

      let nextRecords = records;
      if (operation === 'sort') {
        const sortCol = sort_by ? resolveColumnOffset(sort_by, headerRow, bounds.startCol) : 0;
        const targetCol = sortCol >= 0 ? sortCol : 0;
        nextRecords = [...records].sort((a, b) => {
          const va = a.values[targetCol];
          const vb = b.values[targetCol];
          const na = Number(va);
          const nb = Number(vb);
          const bothNum = va !== null && va !== '' && vb !== null && vb !== '' && Number.isFinite(na) && Number.isFinite(nb);
          const cmp = bothNum ? na - nb : String(va ?? '').localeCompare(String(vb ?? ''));
          return sort_desc ? -cmp : cmp;
        });
      } else {
        const keyCols = (Array.isArray(dedupe_columns) && dedupe_columns.length > 0)
          ? dedupe_columns.map((colSpec) => resolveColumnOffset(colSpec, headerRow, bounds.startCol)).filter((idx) => idx >= 0)
          : Array.from({ length: width }, (_, i) => i);
        const colsToUse = keyCols.length > 0 ? keyCols : Array.from({ length: width }, (_, i) => i);
        const seen = new Set();
        nextRecords = [];
        for (const rec of records) {
          const key = JSON.stringify(colsToUse.map((c) => rec.values[c]));
          if (seen.has(key)) {
            removedRows++;
            continue;
          }
          seen.add(key);
          nextRecords.push(rec);
        }
      }

      for (let i = 0; i < records.length; i++) {
        const absR = bounds.startRow + dataStartOffset + i;
        const rec = nextRecords[i];
        for (let c = 0; c < width; c++) {
          const cellRange = sheet.getRange(absR, bounds.startCol + c, 1, 1);
          if (!rec) {
            cellRange.setValue(null);
          } else if (rec.formulas[c] && typeof cellRange.setFormula === 'function') {
            cellRange.setFormula(rec.formulas[c]);
          } else {
            cellRange.setValue(rec.values[c]);
          }
        }
      }
    } else {
      throw new Error(`Unsupported excel_transform_range operation: ${operation}`);
    }

    this.onCursorChange({
      visible: true,
      cursorId: cursor_id,
      agentName: agent_name || undefined,
      color: color || undefined,
      sheetName: sheet.getSheetName(),
      phase: 'executing',
      label: `区域转换：${operation} (${range_a1})`,
      anchor: range_a1
    });

    await this.waitForFormulaCalculation(5_000);
    const snapshot = workbook.save();
    this.onSnapshotCommitted({
      message: commit_message || `Transform ${operation} on ${sheet.getSheetName()}!${range_a1}`,
      snapshot
    });

    return {
      status: 'ok',
      operation,
      sheet_name: sheet.getSheetName(),
      range_a1,
      removed_rows: removedRows,
      filled_cells: filledCells,
      snapshot_json: JSON.stringify(snapshot)
    };
  }

  async applySnapshotFlickerFree(targetInput, { focusSheetName = null } = {}) {
    const target = typeof targetInput === 'string' ? JSON.parse(targetInput) : targetInput;
    assertSnapshotFormulasSafe(target);
    const workbook = this.univerAPI.getActiveWorkbook();

    if (!workbook) {
      const created = this.univerAPI.createWorkbook(target);
      if (focusSheetName) {
        const s = created.getSheetByName(focusSheetName);
        if (s) created.setActiveSheet(s);
      }
      return { mode: 'created', patched_cells: 0 };
    }

    const current = workbook.save();
    const activeSheetName = focusSheetName || workbook.getActiveSheet()?.getSheetName();
    const currentSheetIds = Object.keys(current.sheets ?? {}).sort();
    const targetSheetIds = Object.keys(target.sheets ?? {}).sort();

    const sameStructure =
      current.id === target.id &&
      currentSheetIds.length === targetSheetIds.length &&
      currentSheetIds.every((id, i) => id === targetSheetIds[i]);

    if (sameStructure) {
      let patchedCells = 0;
      for (const sheetId of targetSheetIds) {
        const curSheetData = current.sheets[sheetId]?.cellData ?? {};
        const tgtSheetData = target.sheets[sheetId]?.cellData ?? {};
        const sheet = workbook.getSheetBySheetId(sheetId);
        if (!sheet) continue;

        const rowSet = new Set([...Object.keys(curSheetData), ...Object.keys(tgtSheetData)]);
        for (const rStr of rowSet) {
          const r = Number(rStr);
          const curRow = curSheetData[rStr] ?? {};
          const tgtRow = tgtSheetData[rStr] ?? {};
          const colSet = new Set([...Object.keys(curRow), ...Object.keys(tgtRow)]);

          for (const cStr of colSet) {
            const c = Number(cStr);
            const curCell = curRow[cStr];
            const tgtCell = tgtRow[cStr];
            if (cellEquals(curCell, tgtCell)) continue;

            const fRange = sheet.getRange(r, c, 1, 1);
            if (!tgtCell) {
              fRange.setValue(null);
            } else if (tgtCell.f) {
              fRange.setFormula(tgtCell.f);
            } else {
              fRange.setValue(tgtCell.v ?? null);
            }
            patchedCells++;
          }
        }
      }

      await this.waitForFormulaCalculation(5_000);
      if (focusSheetName) {
        const targetSheet = workbook.getSheetByName(focusSheetName);
        if (targetSheet) workbook.setActiveSheet(targetSheet);
      }
      this.onCursorChange({ visible: false, phase: 'executing', label: '' });

      return { mode: 'in_place_patch', patched_cells: patchedCells };
    }

    this.univerAPI.disposeUnit(workbook.getId());
    const rebuilt = this.univerAPI.createWorkbook(target);
    const restoredSheet = activeSheetName ? rebuilt.getSheetByName(activeSheetName) : null;
    if (restoredSheet) {
      rebuilt.setActiveSheet(restoredSheet);
    }

    await this.waitForFormulaCalculation(5_000);
    this.onCursorChange({ visible: false, phase: 'executing', label: '' });

    return { mode: 'unit_rebuilt', patched_cells: -1 };
  }
}
