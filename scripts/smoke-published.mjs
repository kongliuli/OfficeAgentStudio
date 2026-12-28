import { spawn, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.cwd();
const PORT = 5180;
const BASE_URL = `http://127.0.0.1:${PORT}`;
const exe = path.join(ROOT, 'publish', 'Studio.Host.exe');
if (!fs.existsSync(exe)) throw new Error(`Missing published executable: ${exe}`);
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const host = spawn(exe, ['--urls', BASE_URL], {
  cwd: path.dirname(exe),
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

async function postMcp(method, params, sessionId, protocolVersion = '2025-11-25') {
  const headers = {
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
    'Mcp-Method': method,
    'Mcp-Protocol-Version': protocolVersion
  };
  if (sessionId) headers['Mcp-Session-Id'] = sessionId;
  const response = await fetch(`${BASE_URL}/mcp`, {
    method: 'POST',
    headers,
    body: JSON.stringify({ jsonrpc: '2.0', id: Date.now(), method, params })
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`${method} HTTP ${response.status}: ${text}`);
  const jsonText = text.includes('data:')
    ? text.split(/\r?\n/).find((line) => line.startsWith('data:'))?.slice(5).trim() ?? '{}'
    : text;
  return { response, body: jsonText ? JSON.parse(jsonText) : {} };
}

try {
  await waitReady();
  console.log('[1/3] published health -> OK');
  for (const route of ['/excel', '/word', '/pdf', '/ppt', '/split']) {
    const response = await fetch(`${BASE_URL}${route}`);
    await response.body?.cancel();
    if (!response.ok) throw new Error(`${route} returned HTTP ${response.status}`);
  }
  console.log('[2/3] view routes excel/word/pdf/ppt/split -> OK');

  const init = await postMcp('initialize', {
    protocolVersion: '2025-11-25',
    capabilities: {},
    clientInfo: { name: 'published-smoke', version: '1.0.0' }
  });
  const sessionId = init.response.headers.get('mcp-session-id');
  const listed = await postMcp('tools/list', {}, sessionId, '2025-11-25');
  const count = listed.body?.result?.tools?.length ?? 0;
  if (count < 24) throw new Error(`tools/list returned ${count} tools`);
  console.log(`[3/3] MCP initialize + tools/list -> OK (${count} tools)`);
} finally {
  if (host.exitCode === null) {
    try { host.kill('SIGTERM'); } catch {}
    await new Promise((resolve) => {
      if (host.exitCode !== null) return resolve();
      const timer = setTimeout(resolve, 2000);
      host.once('exit', () => {
        clearTimeout(timer);
        resolve();
      });
    });
    if (host.exitCode === null) {
      try { host.kill('SIGKILL'); } catch {}
      if (process.platform === 'win32') {
        try {
          spawnSync('taskkill', ['/PID', String(host.pid), '/T', '/F'], {
            windowsHide: true,
            stdio: 'ignore'
          });
        } catch {}
      }
    }
  }
  host.stderr?.destroy();
  host.unref();
}
