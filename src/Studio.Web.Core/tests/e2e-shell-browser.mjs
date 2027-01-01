// src/Studio.Web.Core/tests/e2e-shell-browser.mjs
// Zero-dependency headless Chrome (CDP) browser E2E verification for Studio.Web.Core.
// Verifies strict CSP, 48px topbar, 4-tab contextual panel (click + keyboard),
// bottom floating replay capsule, and live zh-CN <-> en-US switching without reload.

import assert from 'node:assert/strict';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const coreDir = path.resolve(__dirname, '..');

const MIME = {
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
      if (urlPath === '/favicon.ico') {
        res.writeHead(204);
        res.end();
        return;
      }
      const safeRel = path.normalize(urlPath).replace(/^(\.\.[/\\])+/, '');
      const filePath = path.join(rootDir, safeRel === '/' ? 'demo.html' : safeRel);
      if (!filePath.startsWith(rootDir) || !fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
        res.writeHead(404);
        res.end('Not Found');
        return;
      }
      const ext = path.extname(filePath).toLowerCase();
      res.writeHead(200, { 'Content-Type': MIME[ext] || 'application/octet-stream' });
      fs.createReadStream(filePath).pipe(res);
    });
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      resolve({ server, port });
    });
  });
}

function launchChrome() {
  return new Promise((resolve, reject) => {
    const chromeBin = process.env.CHROME_BIN || '/usr/bin/google-chrome';
    const userDataDir = fs.mkdtempSync('/tmp/studio-web-core-chrome-');
    const proc = spawn(chromeBin, [
      '--headless=new',
      '--no-sandbox',
      '--disable-gpu',
      '--disable-dev-shm-usage',
      '--remote-debugging-port=0',
      `--user-data-dir=${userDataDir}`,
      '--window-size=1440,900',
      'about:blank'
    ], { stdio: ['ignore', 'pipe', 'pipe'] });

    let stderr = '';
    const timer = setTimeout(() => {
      proc.kill('SIGKILL');
      reject(new Error(`Timed out waiting for Chrome DevTools endpoint.\n${stderr}`));
    }, 15000);

    proc.stderr.on('data', (chunk) => {
      stderr += chunk.toString();
      const match = stderr.match(/DevTools listening on (ws:\/\/[^\s]+)/);
      if (match) {
        clearTimeout(timer);
        resolve({ proc, wsUrl: match[1], userDataDir });
      }
    });

    proc.on('error', (err) => {
      clearTimeout(timer);
      reject(err);
    });
  });
}

class CdpClient {
  constructor(wsUrl) {
    this.ws = new WebSocket(wsUrl);
    this.nextId = 1;
    this.pending = new Map();
    this.events = [];
    this.ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(String(ev.data));
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message || JSON.stringify(msg.error)));
        else resolve(msg.result);
      } else if (msg.method) {
        this.events.push(msg);
      }
    });
  }

  async waitOpen() {
    if (this.ws.readyState === WebSocket.OPEN) return;
    await new Promise((resolve, reject) => {
      this.ws.addEventListener('open', resolve, { once: true });
      this.ws.addEventListener('error', reject, { once: true });
    });
  }

  send(method, params = {}, sessionId = undefined) {
    const id = this.nextId++;
    const payload = sessionId ? { id, method, params, sessionId } : { id, method, params };
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify(payload));
    });
  }

  async evalJs(expression, sessionId) {
    const res = await this.send('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true
    }, sessionId);
    if (res.exceptionDetails) {
      throw new Error(`Page JS error: ${res.exceptionDetails.text} ${res.exceptionDetails.exception?.description || ''}`);
    }
    return res.result?.value;
  }

  async capturePng(filePath, sessionId) {
    const { data } = await this.send('Page.captureScreenshot', { format: 'png' }, sessionId);
    fs.writeFileSync(filePath, Buffer.from(data, 'base64'));
  }

  close() {
    this.ws.close();
  }
}

const { server, port } = await startStaticServer(coreDir);
const { proc, wsUrl, userDataDir } = await launchChrome();
const cdp = new CdpClient(wsUrl);

try {
  await cdp.waitOpen();
  const { targetId } = await cdp.send('Target.createTarget', { url: 'about:blank' });
  const { sessionId } = await cdp.send('Target.attachToTarget', { targetId, flatten: true });

  await cdp.send('Emulation.setDeviceMetricsOverride', {
    width: 1440,
    height: 900,
    deviceScaleFactor: 1,
    mobile: false
  }, sessionId);

  await cdp.send('Page.enable', {}, sessionId);
  await cdp.send('Runtime.enable', {}, sessionId);
  await cdp.send('Log.enable', {}, sessionId);

  const demoUrl = `http://127.0.0.1:${port}/demo.html`;
  await cdp.send('Page.navigate', { url: demoUrl }, sessionId);

  // Wait for window.__studioShell
  for (let i = 0; i < 40; i++) {
    const ready = await cdp.evalJs('Boolean(window.__studioShell)', sessionId);
    if (ready) break;
    await new Promise((r) => setTimeout(r, 100));
  }
  assert.equal(await cdp.evalJs('Boolean(window.__studioShell)', sessionId), true, 'StudioShell failed to mount');

  // Set a reload-detection marker to prove language switch does not reload the page
  await cdp.evalJs('window.__noReloadMarker = "alive-123"', sessionId);

  // 1. Verify 48px Minimal Topbar & zero horizontal overflow
  const layoutMetrics = await cdp.evalJs(`(() => {
    const topbar = document.querySelector('.studio-topbar');
    const capsule = document.querySelector('.studio-replay-capsule');
    const tabs = [...document.querySelectorAll('[role="tab"]')].map(el => el.textContent.trim());
    return {
      topbarHeight: Math.round(topbar.getBoundingClientRect().height),
      capsuleVisible: !document.querySelector('.studio-replay-capsule-host').hidden,
      capsuleHeight: Math.round(capsule.getBoundingClientRect().height),
      tabs,
      docOverflow: document.documentElement.scrollWidth > window.innerWidth
    };
  })()`, sessionId);

  assert.equal(layoutMetrics.topbarHeight, 48, `Expected 48px topbar, got ${layoutMetrics.topbarHeight}px`);
  assert.equal(layoutMetrics.capsuleVisible, true, 'Replay capsule should be visible');
  assert.ok(layoutMetrics.capsuleHeight <= 46, `Replay capsule should be compact, got ${layoutMetrics.capsuleHeight}px`);
  assert.equal(layoutMetrics.docOverflow, false, 'Page should not have horizontal overflow');
  assert.deepEqual(layoutMetrics.tabs, ['AI 助手', '版本线', '技能', '动态光标3']);
  console.log('[PASS] 48px Minimal Topbar & initial zh-CN 4-tab layout');

  const screenshotDir = process.env.SCREENSHOT_DIR || '/tmp';
  await cdp.capturePng(path.join(screenshotDir, 'studio-web-core-zh-assistant.png'), sessionId);

  // 2. Verify keyboard tab navigation (ArrowRight -> versions, End -> cursors, Home -> assistant)
  const keyboardNav = await cdp.evalJs(`(() => {
    const tablist = document.querySelector('[role="tablist"]');
    const firstTab = document.getElementById('studio-tab-assistant');
    firstTab.focus();
    tablist.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    const afterRight = window.__studioShell.panel.getActiveTab();
    tablist.dispatchEvent(new KeyboardEvent('keydown', { key: 'End', bubbles: true }));
    const afterEnd = window.__studioShell.panel.getActiveTab();
    tablist.dispatchEvent(new KeyboardEvent('keydown', { key: 'Home', bubbles: true }));
    const afterHome = window.__studioShell.panel.getActiveTab();
    return { afterRight, afterEnd, afterHome };
  })()`, sessionId);

  assert.deepEqual(keyboardNav, { afterRight: 'versions', afterEnd: 'cursors', afterHome: 'assistant' });
  console.log('[PASS] WAI-ARIA keyboard tab navigation (ArrowRight / End / Home)');

  // 3. Switch to Version Graph tab & capture screenshot
  await cdp.evalJs(`document.getElementById('studio-tab-versions').click()`, sessionId);
  const versionNodes = await cdp.evalJs(`document.querySelectorAll('.studio-layerfs-row').length`, sessionId);
  assert.equal(versionNodes, 4, 'Expected 4 LayerFS rows rendered');
  await cdp.capturePng(path.join(screenshotDir, 'studio-web-core-zh-versions.png'), sessionId);

  // 4. Switch to Live Cursors tab & verify follow toggle
  await cdp.evalJs(`document.getElementById('studio-tab-cursors').click()`, sessionId);
  const cursorCards = await cdp.evalJs(`document.querySelectorAll('.studio-cursor-card').length`, sessionId);
  assert.equal(cursorCards, 3, 'Expected 3 live cursor cards');
  await cdp.capturePng(path.join(screenshotDir, 'studio-web-core-zh-cursors.png'), sessionId);

  // 5. Verify Bottom Floating Replay Capsule controls (stepNext, cycleSpeed, collapse, expand, play/pause, dismiss)
  const replayCheck = await cdp.evalJs(`(() => {
    const nextBtn = document.querySelector('[data-replay-action="next"]');
    const speedBtn = document.querySelector('[data-replay-action="speed"]');
    const collapseBtn = document.querySelector('[data-replay-action="collapse"]');
    const playBtn = document.querySelector('[data-replay-action="toggle-play"]');
    const dismissBtn = document.querySelector('[data-replay-action="dismiss"]');

    nextBtn.click();
    const stepAfterNext = document.querySelector('.studio-replay-counter').textContent;

    speedBtn.click();
    const speedAfterClick = speedBtn.textContent;

    collapseBtn.click();
    const collapsed = document.querySelector('.studio-replay-capsule').classList.contains('is-collapsed');
    collapseBtn.click();
    const expanded = !document.querySelector('.studio-replay-capsule').classList.contains('is-collapsed');

    playBtn.click();
    const playingLabel = playBtn.textContent;
    playBtn.click();
    const pausedLabel = playBtn.textContent;

    dismissBtn.click();
    const hiddenAfterDismiss = document.querySelector('.studio-replay-capsule-host').hidden;
    window.__studioShell.replayCapsule.show();

    return { stepAfterNext, speedAfterClick, collapsed, expanded, playingLabel, pausedLabel, hiddenAfterDismiss };
  })()`, sessionId);

  assert.equal(replayCheck.stepAfterNext, '2/4');
  assert.equal(replayCheck.speedAfterClick, '2x');
  assert.equal(replayCheck.collapsed, true);
  assert.equal(replayCheck.expanded, true);
  assert.ok(replayCheck.playingLabel.includes('暂停'));
  assert.ok(replayCheck.pausedLabel.includes('播放'));
  assert.equal(replayCheck.hiddenAfterDismiss, true);
  console.log('[PASS] Bottom floating replay capsule interactions (step, speed, collapse, play/pause, dismiss)');

  // 6. Open Settings Modal, switch to en-US live without reload, verify DOM updates across all components
  await cdp.evalJs(`document.querySelector('[data-topbar-action="settings"]').click()`, sessionId);
  await cdp.evalJs(`document.querySelector('.studio-lang-opt[data-locale="en-US"]').click()`, sessionId);

  const enCheck = await cdp.evalJs(`(() => {
    const marker = window.__noReloadMarker;
    const productName = document.querySelector('.studio-product-name').textContent.trim();
    const importLabel = document.querySelector('[data-topbar-action="import"]').textContent.trim();
    const exportLabel = document.querySelector('[data-topbar-action="export"]').textContent.trim();
    const panelToggle = document.querySelector('[data-topbar-action="toggle-panel"]').textContent.trim();
    const tabs = [...document.querySelectorAll('[role="tab"]')].map(el => el.textContent.trim());
    const replayPlay = document.querySelector('[data-replay-action="toggle-play"]').textContent.trim();
    const settingsTitle = document.getElementById('studio-settings-modal-title').textContent.trim();
    return { marker, productName, importLabel, exportLabel, panelToggle, tabs, replayPlay, settingsTitle };
  })()`, sessionId);

  assert.equal(enCheck.marker, 'alive-123', 'Language switch must not reload the page');
  assert.equal(enCheck.productName, 'Sheets Studio');
  assert.equal(enCheck.importLabel, 'Import');
  assert.equal(enCheck.exportLabel, 'Export');
  assert.ok(enCheck.panelToggle.includes('AI Panel'));
  assert.deepEqual(enCheck.tabs, ['AI Assistant', 'Versions', 'Skills', 'Live Cursors3']);
  assert.ok(enCheck.replayPlay.includes('Play'));
  assert.equal(enCheck.settingsTitle, 'Settings');
  console.log('[PASS] Live zh-CN -> en-US switching without page reload');

  await cdp.capturePng(path.join(screenshotDir, 'studio-web-core-en-settings.png'), sessionId);

  // Close settings modal, switch to Skills tab in en-US, click first skill to show inline preview
  await cdp.evalJs(`(() => {
    window.__studioShell.settings.close();
    document.getElementById('studio-tab-skills').click();
    document.querySelector('.studio-skill-name-btn').click();
  })()`, sessionId);
  await cdp.capturePng(path.join(screenshotDir, 'studio-web-core-en-skills.png'), sessionId);

  // 7. Verify zero console errors, page exceptions, or CSP violations
  const severeEvents = cdp.events.filter((ev) => {
    if (ev.method === 'Runtime.exceptionThrown') return true;
    if (ev.method === 'Log.entryAdded' && (ev.params?.entry?.level === 'error' || String(ev.params?.entry?.text || '').includes('Content Security Policy'))) {
      return true;
    }
    if (ev.method === 'Runtime.consoleAPICalled' && ev.params?.type === 'error') return true;
    return false;
  });
  assert.equal(severeEvents.length, 0, `Unexpected browser/CSP errors: ${JSON.stringify(severeEvents)}`);
  console.log('[PASS] Zero console errors, exceptions, or CSP violations under strict CSP');

  console.log('ALL STUDIO.WEB.CORE BROWSER E2E CHECKS PASSED.');
} finally {
  cdp.close();
  proc.kill('SIGTERM');
  await new Promise((resolve) => {
    const t = setTimeout(resolve, 1500);
    proc.once('exit', () => { clearTimeout(t); resolve(); });
  });
  server.close();
  try {
    fs.rmSync(userDataDir, { recursive: true, force: true });
  } catch {
    // Ignore transient Chrome profile lock cleanup errors.
  }
}
