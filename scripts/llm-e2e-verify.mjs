#!/usr/bin/env node
// scripts/llm-e2e-verify.mjs
// On-demand E2E verification for OfficeAgentStudio v3.1 LLM / Vision Diagnostics & Resilience.
// - Always runs deterministic local mock-upstream + real product host protocol, retry, vision & secret-redaction checks.
// - When OPENAI_API_KEY is set, also executes live connectivity probe, Chat SSE, and Vision checks.
// - When OPENAI_API_KEY is unset, gracefully skips live checks and exits 0.

import assert from 'node:assert/strict';
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '..');

// 1x1 transparent PNG
const TINY_PNG_DATA_URL =
  'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=';

function findHostDll() {
  const candidates = [
    path.join(REPO_ROOT, 'src', 'Products', 'PptAgent', 'bin', 'Release', 'net10.0', 'PptAgent.dll'),
    path.join(REPO_ROOT, 'src', 'Products', 'PptAgent', 'bin', 'Debug', 'net10.0', 'PptAgent.dll'),
    path.join(REPO_ROOT, 'src', 'Studio.Host', 'bin', 'Release', 'net10.0', 'Studio.Host.dll'),
    path.join(REPO_ROOT, 'src', 'Studio.Host', 'bin', 'Debug', 'net10.0', 'Studio.Host.dll')
  ];
  for (const p of candidates) {
    if (fs.existsSync(p)) return p;
  }
  throw new Error('Could not find built PptAgent.dll or Studio.Host.dll. Run `dotnet build OfficeAgentStudio.sln -c Release` first.');
}

function getFreePort() {
  return new Promise((resolve, reject) => {
    const srv = http.createServer();
    srv.listen(0, '127.0.0.1', () => {
      const addr = srv.address();
      srv.close(() => resolve(addr.port));
    });
    srv.on('error', reject);
  });
}

function startMockUpstream() {
  let chatAttempt = 0;
  let forceAuthFail = false;
  let forceVisionUnsupported = false;

  const server = http.createServer(async (req, res) => {
    const chunks = [];
    for await (const c of req) chunks.push(c);
    const bodyText = Buffer.concat(chunks).toString('utf8');

    if (forceAuthFail) {
      res.writeHead(401, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ error: { message: 'Invalid API key provided: sk-test-secret-do-not-leak-9999' } }));
      return;
    }

    if (req.method === 'GET' && req.url?.startsWith('/v1/models')) {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ data: [{ id: 'gpt-4o-mini' }, { id: 'mock-vision-model' }] }));
      return;
    }

    if (req.method === 'POST' && req.url?.startsWith('/v1/chat/completions')) {
      const parsed = JSON.parse(bodyText || '{}');
      const isVision = Array.isArray(parsed?.messages?.[0]?.content) ||
        parsed?.messages?.some((m) => Array.isArray(m.content));

      if (isVision) {
        if (forceVisionUnsupported) {
          res.writeHead(400, { 'Content-Type': 'application/json' });
          res.end(JSON.stringify({ error: { message: 'Model does not support image_url multimodal input' } }));
          return;
        }
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({
          choices: [{ message: { role: 'assistant', content: 'Mock Vision OK: 1x1 PNG inspected.' } }]
        }));
        return;
      }

      chatAttempt += 1;
      if (chatAttempt === 1) {
        res.writeHead(429, { 'Content-Type': 'application/json', 'Retry-After': '0' });
        res.end(JSON.stringify({ error: { message: 'Rate limit exceeded (simulated transient 429)' } }));
        return;
      }

      if (parsed.stream) {
        res.writeHead(200, { 'Content-Type': 'text/event-stream; charset=utf-8' });
        res.write('data: {"choices":[{"delta":{"content":"Mock "}}]}\n\n');
        res.write('data: {"choices":[{"delta":{"content":"SSE OK"}}]}\n\n');
        res.write('data: [DONE]\n\n');
        res.end();
        return;
      }

      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        choices: [{ message: { role: 'assistant', content: 'Mock JSON OK' } }]
      }));
      return;
    }

    res.writeHead(404);
    res.end('Not Found');
  });

  return new Promise((resolve) => {
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      resolve({
        baseUrl: `http://127.0.0.1:${port}/v1`,
        setForceAuthFail: (v) => { forceAuthFail = v; },
        setForceVisionUnsupported: (v) => { forceVisionUnsupported = v; },
        getChatAttempts: () => chatAttempt,
        close: () => new Promise((r) => server.close(r))
      });
    });
  });
}

async function waitForHealth(baseUrl, timeoutMs = 20000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`${baseUrl}/api/llm/status`);
      if (res.ok) return;
    } catch { /* retry */ }
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new Error(`Host at ${baseUrl} did not become ready within ${timeoutMs}ms`);
}

async function main() {
  const hostDll = findHostDll();
  const hostPort = await getFreePort();
  const hostBaseUrl = `http://127.0.0.1:${hostPort}`;
  const tempDataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'oas-llm-e2e-'));
  const mock = await startMockUpstream();

  const childEnv = { ...process.env };
  const hasLiveKey = Boolean((process.env.OPENAI_API_KEY || '').trim());

  const hostProc = spawn('dotnet', [
    hostDll,
    '--urls', hostBaseUrl,
    `--Studio:DataDir=${tempDataDir}`
  ], {
    cwd: REPO_ROOT,
    env: childEnv,
    stdio: ['ignore', 'pipe', 'pipe']
  });

  let hostLogs = '';
  hostProc.stdout.on('data', (d) => { hostLogs += d.toString(); });
  hostProc.stderr.on('data', (d) => { hostLogs += d.toString(); });

  try {
    await waitForHealth(hostBaseUrl);
    console.log(`[PASS] Host started at ${hostBaseUrl} (${path.basename(hostDll)})`);

    // 1. GET /api/llm/status
    const statusRes = await fetch(`${hostBaseUrl}/api/llm/status`);
    assert.equal(statusRes.status, 200);
    const statusJson = await statusRes.json();
    assert.ok(statusJson.chat && typeof statusJson.chat.configured === 'boolean');
    assert.ok(statusJson.vision && typeof statusJson.vision.supportsVision === 'boolean');
    assert.ok(statusJson.resilience && statusJson.resilience.maxRetries >= 1);
    assert.ok(typeof statusJson.status === 'string');
    console.log('[PASS] GET /api/llm/status contract verified');

    // 2. POST /api/llm/probe (reachable + zero secret leakage)
    const dummySecret = 'sk-test-secret-do-not-leak-9999';
    const probeRes = await fetch(`${hostBaseUrl}/api/llm/probe`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        baseUrl: mock.baseUrl,
        apiKey: dummySecret,
        model: 'gpt-4o-mini',
        checkVision: true
      })
    });
    const probeText = await probeRes.text();
    assert.equal(probeRes.status, 200);
    assert.equal(probeText.includes(dummySecret), false, 'API key leaked in /api/llm/probe response!');
    const probeJson = JSON.parse(probeText);
    assert.equal(probeJson.probe?.reachable, true);
    assert.equal(probeJson.probe?.attempted, true);
    console.log(`[PASS] POST /api/llm/probe reachable (${probeJson.probe?.latencyMs}ms, zero key leakage)`);

    // 3. POST /api/llm/probe (401 auth failure + secret sanitization)
    mock.setForceAuthFail(true);
    const authFailRes = await fetch(`${hostBaseUrl}/api/llm/probe`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        baseUrl: mock.baseUrl,
        apiKey: dummySecret,
        model: 'gpt-4o-mini'
      })
    });
    const authFailText = await authFailRes.text();
    assert.equal(authFailText.includes(dummySecret), false, 'API key leaked in 401 probe error!');
    const authFailJson = JSON.parse(authFailText);
    assert.equal(authFailJson.probe?.reachable, false);
    assert.equal(authFailJson.probe?.errorCode, 'auth_failed');
    mock.setForceAuthFail(false);
    console.log('[PASS] POST /api/llm/probe 401 degradation & secret redaction verified');

    // 4. POST /api/chat SSE with transient 429 retry recovery
    const sseRes = await fetch(`${hostBaseUrl}/api/chat`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Accept: 'text/event-stream'
      },
      body: JSON.stringify({
        workspaceId: 'e2e-ws',
        branchId: 'main',
        documentId: 'deck-q4-01',
        messages: [{ role: 'user', content: 'Say OK' }],
        modelConfig: { baseUrl: mock.baseUrl, apiKey: dummySecret, model: 'gpt-4o-mini' },
        locale: 'en-US',
        stream: true
      })
    });
    assert.equal(sseRes.status, 200);
    const sseBody = await sseRes.text();
    assert.equal(sseBody.includes(dummySecret), false, 'API key leaked in SSE stream!');
    assert.ok(sseBody.includes('event: text_delta'), 'Expected text_delta SSE event');
    assert.ok(sseBody.includes('event: done'), 'Expected done SSE event');
    assert.ok(sseBody.includes('Mock SSE OK'), 'Expected reassembled reply in done event');
    assert.equal(mock.getChatAttempts(), 2, 'Expected 1 automatic retry after 429');
    console.log('[PASS] POST /api/chat SSE transient 429 retry recovery verified');

    // 5. POST /api/llm/vision success & degraded fallback
    const visRes = await fetch(`${hostBaseUrl}/api/llm/vision`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        prompt: 'Describe this image',
        imageDataUrl: TINY_PNG_DATA_URL,
        modelConfig: { baseUrl: mock.baseUrl, apiKey: dummySecret, model: 'gpt-4o-mini' },
        locale: 'en-US'
      })
    });
    const visJson = await visRes.json();
    assert.equal(visRes.status, 200);
    assert.equal(visJson.degraded, false);
    assert.ok(visJson.reply.includes('Mock Vision OK'));

    mock.setForceVisionUnsupported(true);
    const visDegRes = await fetch(`${hostBaseUrl}/api/llm/vision`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        prompt: 'Describe this image',
        imageDataUrl: TINY_PNG_DATA_URL,
        modelConfig: { baseUrl: mock.baseUrl, apiKey: dummySecret, model: 'gpt-4o-mini' },
        locale: 'en-US'
      })
    });
    const visDegJson = await visDegRes.json();
    assert.equal(visDegJson.degraded, true);
    assert.equal(visDegJson.errorCode, 'vision_unsupported');
    mock.setForceVisionUnsupported(false);
    console.log('[PASS] POST /api/llm/vision multimodal & graceful degradation verified');

    // 6. Optional live checks when OPENAI_API_KEY is explicitly configured
    if (!hasLiveKey) {
      console.log('[SKIP] Live LLM/Vision checks skipped because OPENAI_API_KEY is not set.');
    } else {
      console.log('[LIVE] OPENAI_API_KEY detected — running live connectivity probe, Chat SSE, and Vision checks...');
      const liveProbe = await (await fetch(`${hostBaseUrl}/api/llm/probe`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ checkVision: true })
      })).json();
      assert.equal(liveProbe.probe?.reachable, true, `Live probe failed: ${liveProbe.probe?.messageEn}`);
      console.log(`[PASS] Live probe succeeded (${liveProbe.probe?.latencyMs}ms)`);

      const liveChatRes = await fetch(`${hostBaseUrl}/api/chat`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
        body: JSON.stringify({
          workspaceId: 'live-ws',
          branchId: 'main',
          documentId: 'deck-q4-01',
          messages: [{ role: 'user', content: 'Reply with exactly the word OK.' }],
          modelConfig: {
            baseUrl: (process.env.OPENAI_BASE_URL || process.env.STUDIO_LLM_BASE_URL || 'https://api.openai.com/v1').trim(),
            apiKey: (process.env.OPENAI_API_KEY || '').trim(),
            model: (process.env.OPENAI_MODEL || process.env.STUDIO_LLM_MODEL || 'gpt-4o-mini').trim()
          },
          locale: 'en-US',
          stream: true
        })
      });
      assert.equal(liveChatRes.status, 200);
      const liveSse = await liveChatRes.text();
      assert.ok(liveSse.includes('event: done'), 'Live SSE chat did not emit done event');
      console.log('[PASS] Live Chat SSE succeeded');

      const liveVisRes = await fetch(`${hostBaseUrl}/api/llm/vision`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          prompt: 'Reply with OK if you received this image.',
          imageDataUrl: TINY_PNG_DATA_URL,
          locale: 'en-US'
        })
      });
      const liveVisJson = await liveVisRes.json();
      console.log(`[INFO] Live Vision result: ok=${liveVisRes.ok} degraded=${liveVisJson.degraded} code=${liveVisJson.errorCode ?? 'none'}`);
    }

    assert.equal(hostLogs.includes(dummySecret), false, 'API key leaked in host stdout/stderr logs!');
    console.log('\nALL LLM E2E VERIFICATION CHECKS PASSED.');
  } finally {
    hostProc.kill('SIGTERM');
    await mock.close();
    try {
      fs.rmSync(tempDataDir, { recursive: true, force: true });
    } catch { /* ignore */ }
  }
}

main().catch((err) => {
  console.error('[FAIL] llm-e2e-verify.mjs failed:', err);
  process.exit(1);
});
