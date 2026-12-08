import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const BASE_URL = 'http://localhost:5080';
const WORKSPACE_ID = 'studio-main';
const BRANCH_ID = 'main';
const DOCUMENT_ID = 'fin-model-01';
const SHEET_NAME = 'Sales';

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

async function waitForServerReady(timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const d = await postJson(`${BASE_URL}/mcp`, {}, { 'Mcp-Method': 'server/discover' });
      if (d.protocolVersion === '2026-07-28') return d;
    } catch {
      await sleep(300);
    }
  }
  throw new Error('Studio.Host did not become ready in time.');
}

async function waitForCanvasConnected(timeoutMs = 25000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await callMcpTool('excel_inspect_workbook', {
        workspace_id: WORKSPACE_ID,
        branch_id: BRANCH_ID,
        document_id: DOCUMENT_ID,
        detail: 'skeleton'
      });
      if (Array.isArray(res?.sheets) && res.sheets.length > 0) return res;
    } catch {
      await sleep(500);
    }
  }
  throw new Error('Headless Edge canvas did not attach to /ws/canvas/studio-main in time.');
}

const edgeProfileDir = path.join(os.tmpdir(), `studio-edge-${Date.now()}`);
const hostProc = spawn(DOTNET_EXE, [HOST_DLL, '--urls', BASE_URL], {
  cwd: path.join(ROOT, 'src', 'Studio.Host'),
  env: { ...process.env, PATH: `C:\\Program Files\\dotnet;C:\\Program Files\\Git\\cmd;${process.env.PATH ?? ''}` },
  stdio: ['ignore', 'pipe', 'pipe']
});

let edgeProc = null;
const logs = [];
hostProc.stdout.on('data', (d) => logs.push(`[host:out] ${d.toString().trim()}`));
hostProc.stderr.on('data', (d) => logs.push(`[host:err] ${d.toString().trim()}`));

try {
  console.log('[1/6] Waiting for Studio.Host & MCP 2026-07-28 server/discover...');
  const discover = await waitForServerReady();
  assert(discover.protocolVersion === '2026-07-28', `Unexpected protocolVersion: ${discover.protocolVersion}`);
  console.log(`  OK -> ${discover.serverInfo.name} v${discover.serverInfo.version}`);

  const listResp = await postJson(`${BASE_URL}/mcp`, {}, { 'Mcp-Method': 'tools/list' });
  assert(Array.isArray(listResp.tools) && listResp.tools.length === 24, `Expected 24 tools, got ${listResp.tools?.length}`);
  console.log(`  OK -> tools/list returned ${listResp.tools.length} registered tools`);

  console.log('[2/6] Launching headless Edge to mount offline Univer canvas...');
  edgeProc = spawn(EDGE_EXE, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    `--user-data-dir=${edgeProfileDir}`,
    `${BASE_URL}/?workspace=${WORKSPACE_ID}&doc=${DOCUMENT_ID}`
  ], { stdio: 'ignore' });

  const inspected = await waitForCanvasConnected();
  console.log(`  OK -> Canvas attached, sheets: ${inspected.sheets.map((s) => s.sheet_name).join(', ')}`);

  console.log('[3/6] Writing baseline formula (Sales!E2 = =C2-B2)...');
  const baseline = await callMcpTool('excel_apply_edits', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: DOCUMENT_ID,
    sheet_name: SHEET_NAME,
    commit_message: 'Baseline: add Delta column',
    edits: [
      { a1: 'E1', value: 'Delta' },
      { a1: 'E2', formula: '=C2-B2' }
    ]
  });
  assert(baseline.status === 'ok', `Expected baseline ok, got ${baseline.status}`);
  assert(baseline.evaluated_values.E2 === 360, `Expected E2=360, got ${baseline.evaluated_values.E2}`);
  assert(Boolean(baseline.commit_id), 'Missing baseline commit_id');
  console.log(`  OK -> E2=${baseline.evaluated_values.E2}, commit_id=${baseline.commit_id}`);

  console.log('[4/6] Injecting intentional #DIV/0! formula error & verifying self-heal...');
  const broken = await callMcpTool('excel_apply_edits', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: DOCUMENT_ID,
    sheet_name: SHEET_NAME,
    commit_message: 'Intentional broken formula (#DIV/0!)',
    edits: [{ a1: 'E2', formula: '=C2/0' }]
  });
  assert(broken.status === 'formula_error', `Expected formula_error, got ${broken.status}`);
  assert(broken.diagnostics[0]?.error_code === '#DIV/0!', `Expected #DIV/0!, got ${broken.diagnostics[0]?.error_code}`);
  console.log(`  OK -> Caught ${broken.diagnostics[0].error_code} @ ${broken.diagnostics[0].a1}, commit_id=${broken.commit_id}`);

  const healed = await callMcpTool('excel_apply_edits', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: DOCUMENT_ID,
    sheet_name: SHEET_NAME,
    commit_message: 'Self-heal E2 after #DIV/0!',
    edits: [{ a1: broken.diagnostics[0].a1, formula: '=(C2-B2)/B2' }]
  });
  assert(healed.status === 'ok', `Expected healed ok, got ${healed.status}`);
  assert(Math.abs(Number(healed.evaluated_values.E2) - 0.3) < 0.0001, `Expected E2~=0.3, got ${healed.evaluated_values.E2}`);
  console.log(`  OK -> Repaired E2=${healed.evaluated_values.E2}, commit_id=${healed.commit_id}`);

  console.log('[5/6] Inspecting SQLite Office-Git DAG (/api/git/graph)...');
  const graphRes = await fetch(`${BASE_URL}/api/git/graph?workspaceId=${WORKSPACE_ID}&documentId=${DOCUMENT_ID}&limit=10`);
  const graph = await graphRes.json();
  const ids = graph.commits.map((c) => c.commitId);
  assert(ids.includes(baseline.commit_id) && ids.includes(broken.commit_id) && ids.includes(healed.commit_id), 'Missing commits in graph');
  console.log(`  OK -> Graph commits=${graph.commits.length}, branches=${graph.branches.map((b) => `${b.branchId}@${b.headCommitId}`).join(',')}`);

  console.log('[6/6] Rolling back to baseline commit & verifying canvas sync...');
  const rb = await postJson(`${BASE_URL}/api/git/rollback`, {
    workspaceId: WORKSPACE_ID,
    branchId: BRANCH_ID,
    targetCommitId: baseline.commit_id
  });
  assert(rb.commitId === baseline.commit_id, `Rollback commit mismatch: ${rb.commitId}`);
  assert(rb.canvasSynced === true, `Canvas did not sync: ${rb.canvasError}`);

  const readBack = await callMcpTool('excel_read_range', {
    workspace_id: WORKSPACE_ID,
    branch_id: BRANCH_ID,
    document_id: DOCUMENT_ID,
    sheet_name: SHEET_NAME,
    range_a1: 'E2',
    include_formulas: true
  });
  const e2 = readBack.cells.find((c) => c.a1 === 'E2');
  assert(e2 && e2.value === 360 && e2.formula === '=C2-B2', `Unexpected E2 after rollback: ${JSON.stringify(e2)}`);
  console.log(`  OK -> Rolled back in-place (deltasReplayed=${rb.deltasReplayed}), E2=${e2.value}, formula=${e2.formula}`);
  console.log('\nALL 6 END-TO-END CHECKS PASSED.');
} catch (err) {
  console.error('\nE2E FAILED:', err);
  console.error('Host logs:\n' + logs.join('\n'));
  process.exitCode = 1;
} finally {
  if (edgeProc) {
    try { edgeProc.kill('SIGTERM'); } catch {}
  }
  try { hostProc.kill('SIGTERM'); } catch {}
  await sleep(500);
  try { fs.rmSync(edgeProfileDir, { recursive: true, force: true }); } catch {}
}
