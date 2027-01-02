// src/Studio.Web.Core/tests/browser-verify.mjs
// Zero-dependency Headless Chromium/Chrome verification for Studio.Web.Core demo.html
// Verifies: zero console/page errors, zero CSP violations under strict style-src 'self',
// 48px topbar height, non-occluding docked 4-tab panel switching, bottom floating replay capsule
// positioning, live bilingual switching (zh-CN <-> en-US), and captures PNG screenshots to /tmp/.

import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const CORE_ROOT = path.resolve(__dirname, '..');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.json': 'application/json; charset=utf-8'
};

function startStaticServer(rootDir) {
  return new Promise((resolve) => {
    const server = http.createServer((req, res) => {
      const urlPath = (req.url || '/').split('?')[0];
      const rel = urlPath === '/' ? 'demo.html' : urlPath.replace(/^\/+/, '');
      const fullPath = path.resolve(rootDir, rel);
      if (!fullPath.startsWith(rootDir) || !fs.existsSync(fullPath) || fs.statSync(fullPath).isDirectory()) {
        res.writeHead(404);
        res.end('Not Found');
        return;
      }
      const ext = path.extname(fullPath).toLowerCase();
      res.writeHead(200, { 'Content-Type': MIME_TYPES[ext] || 'application/octet-stream' });
      fs.createReadStream(fullPath).pipe(res);
    });
    server.listen(0, '127.0.0.1', () => {
      const addr = server.address();
      resolve({ server, port: addr.port });
    });
  });
}

function findChromeBinary() {
  const candidates = [
    process.env.CHROME_PATH,
    '/usr/bin/google-chrome',
    '/usr/bin/chromium',
    '/usr/bin/chromium-browser'
  ].filter(Boolean);
  for (const bin of candidates) {
    if (fs.existsSync(bin)) return bin;
  }
  return null;
}

async function launchChromeCdp(binary) {
  const proc = spawn(binary, [
    '--headless=new',
    '--no-sandbox',
    '--disable-setuid-sandbox',
    '--disable-gpu',
    '--remote-debugging-port=0',
    '--window-size=1440,900',
    'about:blank'
  ], { stdio: ['ignore', 'pipe', 'pipe'] });

  const wsUrl = await new Promise((resolve, reject) => {
    let stderr = '';
    const timer = setTimeout(() => reject(new Error(`Timed out waiting for Chrome DevTools WS. stderr=${stderr}`)), 15000);
    proc.stderr.on('data', (chunk) => {
      stderr += chunk.toString();
      const match = /DevTools listening on (ws:\/\/[^\s]+)/.exec(stderr);
      if (match) {
        clearTimeout(timer);
        resolve(match[1]);
      }
    });
    proc.on('exit', (code) => {
      clearTimeout(timer);
      reject(new Error(`Chrome exited prematurely with code ${code}: ${stderr}`));
    });
  });

  // Discover page target
  const port = new URL(wsUrl).port;
  const targets = await fetch(`http://127.0.0.1:${port}/json/list`).then((r) => r.json());
  const pageTarget = targets.find((t) => t.type === 'page') || targets[0];
  if (!pageTarget?.webSocketDebuggerUrl) {
    proc.kill();
    throw new Error('Could not find Chrome page target.');
  }

  const ws = new WebSocket(pageTarget.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener('open', resolve, { once: true });
    ws.addEventListener('error', reject, { once: true });
  });

  let nextId = 1;
  const pending = new Map();
  const eventListeners = new Map();

  ws.addEventListener('message', (ev) => {
    const msg = JSON.parse(String(ev.data));
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(msg.error.message || JSON.stringify(msg.error)));
      else resolve(msg.result);
    } else if (msg.method && eventListeners.has(msg.method)) {
      for (const fn of eventListeners.get(msg.method)) fn(msg.params);
    }
  });

  const send = (method, params = {}) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });

  const on = (method, fn) => {
    if (!eventListeners.has(method)) eventListeners.set(method, new Set());
    eventListeners.get(method).add(fn);
  };

  const evaluate = async (expression) => {
    const res = await send('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true
    });
    if (res.exceptionDetails) {
      throw new Error(res.exceptionDetails.exception?.description || res.exceptionDetails.text);
    }
    return res.result?.value;
  };

  const screenshot = async (filePath) => {
    const { data } = await send('Page.captureScreenshot', { format: 'png' });
    fs.writeFileSync(filePath, Buffer.from(data, 'base64'));
  };

  const close = () => {
    try { ws.close(); } catch { /* ignore */ }
    try { proc.kill('SIGTERM'); } catch { /* ignore */ }
  };

  return { send, on, evaluate, screenshot, close };
}

async function wait(ms) {
  return new Promise((r) => setTimeout(r, ms));
}

async function main() {
  const chromeBin = findChromeBinary();
  if (!chromeBin) {
    console.error('No Chrome/Chromium binary found.');
    process.exit(2);
  }

  const { server, port } = await startStaticServer(CORE_ROOT);
  const url = `http://127.0.0.1:${port}/demo.html`;
  const cdp = await launchChromeCdp(chromeBin);

  const consoleErrors = [];
  const pageErrors = [];

  try {
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await cdp.send('Emulation.setDeviceMetricsOverride', {
      width: 1440,
      height: 900,
      deviceScaleFactor: 1,
      mobile: false
    });

    await cdp.send('Page.addScriptToEvaluateOnNewDocument', {
      source: `
        window.__CSP_VIOLATIONS__ = [];
        document.addEventListener('securitypolicyviolation', (ev) => {
          window.__CSP_VIOLATIONS__.push({
            directive: ev.violatedDirective,
            effectiveDirective: ev.effectiveDirective,
            blockedURI: ev.blockedURI,
            sourceFile: ev.sourceFile,
            lineNumber: ev.lineNumber
          });
        });
      `
    });

    cdp.on('Runtime.consoleAPICalled', (params) => {
      if (params.type === 'error') {
        const text = (params.args || []).map((a) => a.value ?? a.description ?? '').join(' ');
        consoleErrors.push(text);
      }
    });
    cdp.on('Runtime.exceptionThrown', (params) => {
      pageErrors.push(params.exceptionDetails?.exception?.description || params.exceptionDetails?.text || 'Unknown exception');
    });

    const loadDone = new Promise((resolve) => cdp.on('Page.loadEventFired', resolve));
    await cdp.send('Page.navigate', { url });
    await loadDone;
    await wait(300);

    // 1. Verify 48px topbar height
    const topbarHeight = await cdp.evaluate(`Math.round(document.querySelector('.oas-topbar').getBoundingClientRect().height)`);
    assert.equal(topbarHeight, 48, `Expected 48px topbar height, got ${topbarHeight}px`);

    // 2. Verify zero canvas occlusion
    const layoutMetrics = await cdp.evaluate(`(() => {
      const stage = document.querySelector('.oas-canvas-stage').getBoundingClientRect();
      const panel = document.querySelector('.oas-right-panel').getBoundingClientRect();
      return {
        stageRight: Math.round(stage.right),
        panelLeft: Math.round(panel.left),
        stageWidth: Math.round(stage.width),
        panelWidth: Math.round(panel.width)
      };
    })()`);
    assert.ok(
      layoutMetrics.stageRight <= layoutMetrics.panelLeft,
      `Docked panel must not occlude canvas: ${JSON.stringify(layoutMetrics)}`
    );

    await cdp.screenshot('/tmp/studio-web-core-zh-assistant.png');

    // 3. Verify 4-tab switching & mutual exclusion
    for (const tabId of ['versions', 'skills', 'cursors', 'assistant']) {
      await cdp.evaluate(`document.querySelector('[role="tab"][data-tab-id="${tabId}"]').click()`);
      await wait(120);
      const visiblePanels = await cdp.evaluate(`[...document.querySelectorAll('[role="tabpanel"]:not([hidden])')].map(e => e.dataset.tabPanel)`);
      assert.deepEqual(visiblePanels, [tabId], `Expected only tabpanel "${tabId}" visible`);
    }

    // Open Versions tab & capture screenshot
    await cdp.evaluate(`document.querySelector('[role="tab"][data-tab-id="versions"]').click()`);
    await wait(180);
    const hasLayerSvg = await cdp.evaluate(`Boolean(document.querySelector('.oas-layerfs-svg'))`);
    assert.equal(hasLayerSvg, true, 'Version graph SVG should render');
    await cdp.screenshot('/tmp/studio-web-core-versions.png');

    // Open Skills tab & verify 13 skills in All view
    await cdp.evaluate(`document.querySelector('[role="tab"][data-tab-id="skills"]').click()`);
    await wait(150);
    await cdp.evaluate(`document.querySelector('.oas-skills-chip[data-i18n="skills.filterAll"]').click()`);
    await wait(150);
    const skillCount = await cdp.evaluate(`document.querySelectorAll('.oas-skill-card').length`);
    assert.equal(skillCount, 13, `Expected 13 skills in All view, got ${skillCount}`);

    // Open Cursors tab & run multi-cursor demo
    await cdp.evaluate(`document.querySelector('[role="tab"][data-tab-id="cursors"]').click()`);
    await wait(120);
    await cdp.evaluate(`document.querySelector('[data-i18n="cursors.demo"]').click()`);
    await wait(250);
    const cursorCards = await cdp.evaluate(`document.querySelectorAll('.oas-cursor-card').length`);
    assert.ok(cursorCards >= 3, `Expected at least 3 active cursors in demo, got ${cursorCards}`);

    // 4. Verify bottom floating replay capsule positioning
    await cdp.evaluate(`document.querySelector('.oas-topbar [data-i18n="topbar.replay"]').closest('button').click()`);
    await wait(250);
    const replayMetrics = await cdp.evaluate(`(() => {
      const stage = document.querySelector('.oas-canvas-stage').getBoundingClientRect();
      const toolbar = document.querySelector('.demo-viewer-toolbar').getBoundingClientRect();
      const capsule = document.querySelector('.oas-replay-capsule').getBoundingClientRect();
      return {
        hidden: document.querySelector('.oas-replay-capsule').hidden,
        toolbarBottom: Math.round(toolbar.bottom),
        capsuleTop: Math.round(capsule.top),
        capsuleBottom: Math.round(capsule.bottom),
        stageBottom: Math.round(stage.bottom)
      };
    })()`);
    assert.equal(replayMetrics.hidden, false, 'Replay capsule should be visible');
    assert.ok(
      replayMetrics.capsuleTop > replayMetrics.toolbarBottom + 200,
      `Replay capsule must sit near bottom clear of top toolbar: ${JSON.stringify(replayMetrics)}`
    );
    assert.ok(
      replayMetrics.stageBottom - replayMetrics.capsuleBottom <= 32,
      `Replay capsule must be anchored near bottom of canvas stage: ${JSON.stringify(replayMetrics)}`
    );

    await cdp.screenshot('/tmp/studio-web-core-replay-cursors.png');

    // 5. Verify live reload-free bilingual switching (zh-CN -> en-US)
    const zhTabLabel = await cdp.evaluate(`document.querySelector('[role="tab"][data-tab-id="assistant"] .oas-tab-label').textContent.trim()`);
    assert.equal(zhTabLabel, 'AI 助手');

    await cdp.evaluate(`document.querySelector('[data-action="toggle-locale"]').click()`);
    await wait(150);
    const enState = await cdp.evaluate(`({
      assistantTab: document.querySelector('[role="tab"][data-tab-id="assistant"] .oas-tab-label').textContent.trim(),
      versionsTab: document.querySelector('[role="tab"][data-tab-id="versions"] .oas-tab-label').textContent.trim(),
      skillsTab: document.querySelector('[role="tab"][data-tab-id="skills"] .oas-tab-label').textContent.trim(),
      cursorsTab: document.querySelector('[role="tab"][data-tab-id="cursors"] .oas-tab-label').textContent.trim(),
      docHeading: document.querySelector('[data-anchor-id="sec-1"]').textContent.trim()
    })`);
    assert.equal(enState.assistantTab, 'AI Assistant');
    assert.equal(enState.versionsTab, 'Versions');
    assert.equal(enState.skillsTab, 'Skills');
    assert.equal(enState.cursorsTab, 'Cursors');
    assert.match(enState.docHeading, /2026 Q4 Business Performance Report/);

    await cdp.screenshot('/tmp/studio-web-core-en-live.png');

    // 6. Verify Escape closes replay capsule
    await cdp.evaluate(`document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))`);
    await wait(120);
    const capsuleHidden = await cdp.evaluate(`document.querySelector('.oas-replay-capsule').hidden`);
    assert.equal(capsuleHidden, true, 'Escape should close active replay capsule');

    // 7. Verify zero CSP violations, zero console errors, zero page errors
    const cspViolations = await cdp.evaluate(`window.__CSP_VIOLATIONS__ || []`);
    assert.deepEqual(consoleErrors, [], `Console errors: ${JSON.stringify(consoleErrors)}`);
    assert.deepEqual(pageErrors, [], `Page errors: ${JSON.stringify(pageErrors)}`);
    assert.deepEqual(cspViolations, [], `CSP violations: ${JSON.stringify(cspViolations)}`);

    console.log(JSON.stringify({
      ok: true,
      topbarHeight,
      layoutMetrics,
      skillCount,
      cursorCards,
      replayMetrics,
      enState,
      consoleErrors: 0,
      pageErrors: 0,
      cspViolations: 0,
      screenshots: [
        '/tmp/studio-web-core-zh-assistant.png',
        '/tmp/studio-web-core-versions.png',
        '/tmp/studio-web-core-replay-cursors.png',
        '/tmp/studio-web-core-en-live.png'
      ]
    }, null, 2));
  } finally {
    cdp.close();
    server.close();
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
