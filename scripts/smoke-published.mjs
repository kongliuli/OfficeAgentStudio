import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  PRODUCTS,
  REPO_ROOT,
  STUDIO_METADATA,
  discoverProducts,
  resolveHostLaunch,
  terminateProcess
} from './products.config.mjs';

const discovery = discoverProducts(REPO_ROOT);
const PORT = discovery.unifiedHost.defaultPort;
const BASE_URL = `http://127.0.0.1:${PORT}`;
const publishDir = path.join(REPO_ROOT, 'publish');

// If all 4 products are standalone, delegate to smoke-product.mjs semantics per product
if (discovery.mode === 'standalone') {
  const { spawnSync } = await import('node:child_process');
  const res = spawnSync(process.execPath, [path.join(REPO_ROOT, 'scripts', 'smoke-product.mjs'), '--product', 'all'], {
    cwd: REPO_ROOT,
    stdio: 'inherit'
  });
  process.exit(res.status ?? 1);
}

const launch = resolveHostLaunch(publishDir, discovery.unifiedHost.assemblyName, ['--urls', BASE_URL]);
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const tempDataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'oas-smoke-published-'));

const host = spawn(launch.command, launch.args, {
  cwd: publishDir,
  env: { ...process.env, Studio__DataDir: tempDataDir },
  stdio: ['ignore', 'ignore', 'pipe'],
  windowsHide: true
});
const stderr = [];
host.stderr.on('data', (chunk) => stderr.push(chunk.toString()));

async function waitReady(timeoutMs = 20000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${BASE_URL}/api/git/graph?workspaceId=smoke&documentId=smoke`);
      await response.body?.cancel();
      if (response.ok) return;
    } catch {}
    await sleep(250);
  }
  throw new Error(`Published host did not become ready. ${stderr.join('')}`);
}

async function postMcp(mcpPath, method, params, sessionId, protocolVersion = STUDIO_METADATA.mcpProtocolVersion) {
  const headers = {
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
    'Mcp-Method': method,
    'Mcp-Protocol-Version': protocolVersion
  };
  if (sessionId) headers['Mcp-Session-Id'] = sessionId;
  const response = await fetch(`${BASE_URL}${mcpPath}`, {
    method: 'POST',
    headers,
    body: JSON.stringify({ jsonrpc: '2.0', id: Date.now(), method, params })
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`${mcpPath} ${method} HTTP ${response.status}: ${text}`);
  const jsonText = text.includes('data:')
    ? text.split(/\r?\n/).find((line) => line.startsWith('data:'))?.slice(5).trim() ?? '{}'
    : text;
  return { response, body: jsonText ? JSON.parse(jsonText) : {} };
}

try {
  await waitReady();
  console.log('[1/4] published health -> OK');

  for (const route of ['/', '/excel', '/word', '/pdf', '/ppt', '/split']) {
    const response = await fetch(`${BASE_URL}${route}`);
    await response.body?.cancel();
    if (!response.ok) throw new Error(`${route} returned HTTP ${response.status}`);
  }
  console.log('[2/4] view routes /, /excel, /word, /pdf, /ppt, /split -> OK');

  const skillsRes = await fetch(`${BASE_URL}/api/skills`);
  if (!skillsRes.ok) throw new Error(`/api/skills returned HTTP ${skillsRes.status}`);
  const skillsPayload = await skillsRes.json();
  const skillList = Array.isArray(skillsPayload) ? skillsPayload : skillsPayload.skills ?? [];
  if (skillList.length !== STUDIO_METADATA.totalSkills) {
    throw new Error(`/api/skills returned ${skillList.length} skills, expected ${STUDIO_METADATA.totalSkills}`);
  }
  console.log(`[3/4] skills catalog -> OK (${skillList.length} skills)`);

  // Verify unified /mcp (56 tools) and all 4 isolated product endpoints (19/17/19/19)
  const init = await postMcp('/mcp', 'initialize', {
    protocolVersion: STUDIO_METADATA.mcpProtocolVersion,
    capabilities: {},
    clientInfo: { name: 'published-smoke', version: STUDIO_METADATA.version }
  });
  const sessionId = init.response.headers.get('mcp-session-id');
  const listed = await postMcp('/mcp', 'tools/list', {}, sessionId);
  const totalCount = listed.body?.result?.tools?.length ?? 0;
  if (totalCount !== STUDIO_METADATA.totalMcpTools) {
    throw new Error(`/mcp tools/list returned ${totalCount} tools, expected ${STUDIO_METADATA.totalMcpTools}`);
  }

  for (const product of PRODUCTS) {
    const pInit = await postMcp(product.mcpPath, 'initialize', {
      protocolVersion: STUDIO_METADATA.mcpProtocolVersion,
      capabilities: {},
      clientInfo: { name: `published-smoke-${product.kind}`, version: STUDIO_METADATA.version }
    });
    const pSid = pInit.response.headers.get('mcp-session-id');
    const pList = await postMcp(product.mcpPath, 'tools/list', {}, pSid);
    const pCount = pList.body?.result?.tools?.length ?? 0;
    if (pCount !== product.expectedToolCount) {
      throw new Error(`${product.mcpPath} returned ${pCount} tools, expected ${product.expectedToolCount}`);
    }
  }

  console.log(`[4/4] MCP initialize + tools/list -> OK (/mcp=${totalCount}, excel=19, word=17, pdf=19, ppt=19)`);
} finally {
  await terminateProcess(host);
  host.stderr?.destroy();
  host.unref();
  try {
    fs.rmSync(tempDataDir, { recursive: true, force: true });
  } catch {}
}
