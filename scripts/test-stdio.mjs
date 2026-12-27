import { spawn } from 'node:child_process';
import path from 'node:path';
import readline from 'node:readline';

const BASE_URL = 'http://127.0.0.1:5180';
const ROOT = process.cwd();
const HOST_DLL = path.join(ROOT, 'src', 'Studio.Host', 'bin', 'Debug', 'net10.0', 'Studio.Host.dll');
const DOTNET_EXE = process.env.DOTNET_EXE || 'dotnet';

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
function assert(cond, msg) {
  if (!cond) throw new Error(`ASSERTION FAILED: ${msg}`);
}

const hostProc = spawn(DOTNET_EXE, [HOST_DLL, '--urls', BASE_URL], {
  cwd: path.join(ROOT, 'src', 'Studio.Host'),
  env: { ...process.env },
  stdio: ['ignore', 'pipe', 'pipe']
});

async function waitReady(timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`${BASE_URL}/mcp`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Accept: 'application/json, text/event-stream',
        },
        body: JSON.stringify({
          jsonrpc: '2.0',
          id: 0,
          method: 'initialize',
          params: {
            protocolVersion: '2025-11-25',
            capabilities: {},
            clientInfo: { name: 'office-agent-stdio-gate', version: '1.0.0' }
          }
        })
      });
      if (res.ok) return;
    } catch {
      await sleep(250);
    }
  }
  throw new Error('Studio.Host did not start in time for stdio test.');
}

let stdioProc = null;
const stderrLogs = [];

try {
  await waitReady();
  stdioProc = spawn(DOTNET_EXE, [HOST_DLL, '--stdio', '--endpoint', BASE_URL], {
    cwd: path.join(ROOT, 'src', 'Studio.Host'),
    stdio: ['pipe', 'pipe', 'pipe']
  });

  stdioProc.stderr.on('data', (d) => stderrLogs.push(d.toString().trim()));

  const rl = readline.createInterface({ input: stdioProc.stdout });
  const pending = new Map();

  rl.on('line', (line) => {
    const msg = JSON.parse(line);
    if (msg.id !== undefined && pending.has(msg.id)) {
      const resolve = pending.get(msg.id);
      pending.delete(msg.id);
      resolve(msg);
    }
  });

  function sendRpc(id, method, params = {}) {
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        pending.delete(id);
        reject(new Error(`Timeout waiting for stdio RPC id=${id} method=${method}`));
      }, 10000);
      pending.set(id, (msg) => {
        clearTimeout(timer);
        resolve(msg);
      });
      stdioProc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
  }

  const r1 = await sendRpc(1, 'ping');
  assert(!r1.error && r1.result !== undefined, `ping failed: ${JSON.stringify(r1)}`);
  console.log('[1/3] stdio ping -> OK');

  const protocolMeta = {
    _meta: {
      'io.modelcontextprotocol/protocolVersion': '2026-07-28',
      'io.modelcontextprotocol/clientCapabilities': {}
    }
  };
  const r2 = await sendRpc(2, 'server/discover', protocolMeta);
  const serverInfo = r2.result?._meta?.['io.modelcontextprotocol/serverInfo'];
  assert(r2.result?.supportedVersions?.includes('2026-07-28') && serverInfo?.name, `discover failed: ${JSON.stringify(r2)}`);
  console.log(`[2/3] stdio server/discover -> OK (${serverInfo.name} v${serverInfo.version})`);

  const r3 = await sendRpc(3, 'tools/list', protocolMeta);
  assert(Array.isArray(r3.result?.tools) && r3.result.tools.length >= 24, `tools/list failed: ${JSON.stringify(r3)}`);
  console.log(`[3/3] stdio tools/list -> OK (${r3.result.tools.length} tools)`);
  console.log('ALL 3 STDIO PROXY CHECKS PASSED.');
} catch (err) {
  console.error('STDIO TEST FAILED:', err);
  console.error('stderr:', stderrLogs.join('\n'));
  process.exitCode = 1;
} finally {
  if (stdioProc) {
    try { stdioProc.kill('SIGTERM'); } catch {}
  }
  try { hostProc.kill('SIGTERM'); } catch {}
}
