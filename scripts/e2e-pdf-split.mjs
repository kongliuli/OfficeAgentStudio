import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const BASE_URL = 'http://localhost:5082';
const WORKSPACE_ID = 'studio-split';
const BRANCH_ID = 'main';
const EXCEL_DOC_ID = 'fin-model-01';
const PDF_DOC_ID = 'filing-q4-01';

const ROOT = 'V:\\熔铸源码仓\\02-源码仓\\OfficeAgentStudio';
const HOST_DLL = path.join(ROOT, 'src', 'Studio.Host', 'bin', 'Debug', 'net10.0', 'Studio.Host.dll');
const EDGE_EXE = 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
const DOTNET_EXE = 'C:\\Program Files\\dotnet\\dotnet.exe';

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
function assert(cond, msg) {
  if (!cond) throw new Error(`ASSERTION FAILED: ${msg}`);
}

async function postJson(url, body, headers = {}) {
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(body)
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`HTTP ${res.status} on ${url}: ${text}`);
  return JSON.parse(text);
}

async function callMcpTool(name, args) {
  const resp = await postJson(
    `${BASE_URL}/mcp`,
    { arguments: args },
    {
      'Mcp-Method': 'tools/call',
      'Mcp-Name': name,
      'Mcp-Protocol-Version': '2026-07-28'
    }
  );
  if (resp.isError) {
    const errText = (resp.content ?? []).map((c) => c.text).join('; ');
    throw new Error(`MCP tool '${name}' failed: ${errText}`);
  }
  return resp.structuredContent;
}

async function waitForReady(timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const r = await postJson(`${BASE_URL}/mcp`, {}, { 'Mcp-Method': 'ping' });
      if (r) return;
    } catch {
      await sleep(250);
    }
  }
  throw new Error('Studio.Host did not start in time.');
}

async function waitForSplitCanvas(timeoutMs = 25000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await callMcpTool('excel_inspect_workbook', {
        workspace_id: WORKSPACE_ID,
        branch_id: BRANCH_ID,
        document_id: EXCEL_DOC_ID,
        detail: 'skeleton'
      });
      if (Array.isArray(res?.sheets) && res.sheets.length > 0) return res;
    } catch {
      await sleep(500);
    }
  }
  throw new Error('Headless Edge split canvas did not attach in time.');
}

const edgeProfileDir = path.join(os.tmpdir(), `studio-edge-pdf-${Date.now()}`);
const hostProc = spawn(DOTNET_EXE, [HOST_DLL, '--urls', BASE_URL], {
  cwd: path.join(ROOT, 'src', 'Studio.Host'),
  env: { ...process.env, PATH: `C:\\Program Files\\dotnet;C:\\Program Files\\Git\\cmd;${process.env.PATH ?? ''}` },
  stdio: ['ignore', 'pipe', 'pipe']
});

let edgeProc = null;

try {
  await waitForReady();

  console.log('[1/5] Checking offline EmbedPDF static assets...');
  const wasmRes = await fetch(`${BASE_URL}/vendor/embedpdf/pdfium.wasm`);
  assert(wasmRes.ok, `pdfium.wasm returned HTTP ${wasmRes.status}`);
  const wasmCt = wasmRes.headers.get('content-type') || '';
  assert(wasmCt.includes('wasm'), `Unexpected pdfium.wasm Content-Type: ${wasmCt}`);
  const jsRes = await fetch(`${BASE_URL}/vendor/embedpdf/pdfium.browser.mjs`);
  assert(jsRes.ok, `pdfium.browser.mjs returned HTTP ${jsRes.status}`);
  const viewerRes = await fetch(`${BASE_URL}/adapters/pdf-viewer.js`);
  assert(viewerRes.ok, `pdf-viewer.js returned HTTP ${viewerRes.status}`);
  console.log(`  OK -> pdfium.wasm (${wasmCt}), pdfium.browser.mjs, pdf-viewer.js all served offline`);

  console.log('[2/5] Launching headless Edge in split mode (PDF + Excel)...');
  edgeProc = spawn(EDGE_EXE, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    `--user-data-dir=${edgeProfileDir}`,
    `${BASE_URL}/?workspace=${WORKSPACE_ID}&mode=split&doc=${EXCEL_DOC_ID}&pdfDoc=${PDF_DOC_ID}`
  ], { stdio: 'ignore' });

  const inspected = await waitForSplitCanvas();
  console.log(`  OK -> Split canvas attached, Excel sheets: ${inspected.sheets.map((s) => s.sheet_name).join(', ')}`);

  console.log('[3/5] Syncing active kinds [pdf, excel] & verifying dynamic tools/list = 14...');
  const activeRes = await postJson(`${BASE_URL}/api/workspace/active-kinds`, {
    workspaceId: WORKSPACE_ID,
    documentKinds: ['pdf', 'excel']
  });
  assert(activeRes.activeToolCount === 14, `Expected 14 tools, got ${activeRes.activeToolCount}`);
  const listRes = await postJson(
    `${BASE_URL}/mcp`,
    { workspace_id: WORKSPACE_ID },
    { 'Mcp-Method': 'tools/list' }
  );
  assert(listRes.tools.length === 14, `Expected tools/list length 14, got ${listRes.tools.length}`);
  console.log(`  OK -> Dynamic tools/list returned ${listRes.tools.length} tools for split mode`);

  console.log('[4/5] Calling pdf_read_pages (triggers pdf_focus_highlight push)...');
  const readRes = await callMcpTool('pdf_read_pages', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: PDF_DOC_ID,
    start_page: 1,
    end_page: 1,
    strip_hidden_text: true
  });
  assert(readRes.totalPages >= 2 && readRes.pages[0].blocks.length > 0, 'Unexpected pdf_read_pages result');
  const firstBox = readRes.pages[0].blocks[0].bBox ?? readRes.pages[0].blocks[0].bbox;
  assert(firstBox && firstBox.x0 >= 0 && firstBox.x1 <= 1, `Invalid normalized bbox: ${JSON.stringify(firstBox)}`);
  console.log(`  OK -> Read page 1 (${readRes.pages[0].blocks.length} blocks), first block="${readRes.pages[0].blocks[0].text}"`);

  console.log('[5/5] Calling pdf_annotate_and_highlight (triggers pdf_render_overlay push)...');
  const hlRes = await callMcpTool('pdf_annotate_and_highlight', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: PDF_DOC_ID,
    page_number: 1,
    kind: 'highlight',
    bbox: { x0: firstBox.x0, y0: firstBox.y0, x1: firstBox.x1, y1: firstBox.y1 },
    color: '#FACC15',
    note: 'Cross-checked against Excel Sales!C2',
    commit_message: 'Highlight Q4 filing header'
  });
  assert(Boolean(hlRes.commit_id) && hlRes.total_highlights >= 1, `Unexpected highlight result: ${JSON.stringify(hlRes)}`);
  console.log(`  OK -> Added highlight commit_id=${hlRes.commit_id}, total_highlights=${hlRes.total_highlights}`);
  console.log('\nALL 5 PDF + SPLIT MODE E2E CHECKS PASSED.');
} catch (err) {
  console.error('\nPDF SPLIT E2E FAILED:', err);
  process.exitCode = 1;
} finally {
  if (edgeProc) {
    try { edgeProc.kill('SIGTERM'); } catch {}
  }
  try { hostProc.kill('SIGTERM'); } catch {}
  await sleep(400);
  try { fs.rmSync(edgeProfileDir, { recursive: true, force: true }); } catch {}
}
