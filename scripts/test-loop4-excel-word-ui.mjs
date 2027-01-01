// scripts/test-loop4-excel-word-ui.mjs
// Loop 4 Verification: Static isolation, Strict CSP, Bilingual i18n parity, and Live Closed-Loop API checks
// for standalone ExcelAgent (智办表格) and WordAgent (智办文档) workbenches.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const ROOT = process.cwd();
const WWWROOT = path.join(ROOT, 'src', 'Studio.Host', 'wwwroot');

const EXCEL_HTML = path.join(WWWROOT, 'apps', 'excel', 'index.html');
const EXCEL_JS = path.join(WWWROOT, 'apps', 'excel', 'excel-app.js');
const EXCEL_CSS = path.join(WWWROOT, 'apps', 'excel', 'excel.css');

const WORD_HTML = path.join(WWWROOT, 'apps', 'word', 'index.html');
const WORD_JS = path.join(WWWROOT, 'apps', 'word', 'word-app.js');
const WORD_CSS = path.join(WWWROOT, 'apps', 'word', 'word.css');

const SHARED_JS = path.join(WWWROOT, 'apps', 'workbench-shared.js');
const I18N_JS = path.join(WWWROOT, 'i18n.js');

function read(filePath) {
  assert.ok(fs.existsSync(filePath), `Missing expected file: ${filePath}`);
  return fs.readFileSync(filePath, 'utf8');
}

function checkStaticIsolationAndCsp() {
  const excelHtml = read(EXCEL_HTML);
  const excelJs = read(EXCEL_JS);
  const wordHtml = read(WORD_HTML);
  const wordJs = read(WORD_JS);
  const sharedJs = read(SHARED_JS);

  // 1. Strict CSP & Zero Inline Event Handlers / Inline Scripts
  for (const [label, html] of [['excel/index.html', excelHtml], ['word/index.html', wordHtml]]) {
    assert.match(
      html,
      /<meta\s+http-equiv="Content-Security-Policy"\s+content="[^"]*default-src 'self'[^"]*script-src 'self'[^"]*object-src 'none'[^"]*"/i,
      `${label} must declare strict CSP meta header`
    );
    assert.doesNotMatch(
      html,
      /\son[a-z]+\s*=/i,
      `${label} must not contain inline event handlers (onclick=, onchange=, etc.)`
    );
    // Ensure every <script> tag has a src attribute (no inline script blocks)
    const scriptTags = [...html.matchAll(/<script\b([^>]*)>/gi)];
    assert.ok(scriptTags.length > 0, `${label} must load an ES module script`);
    for (const m of scriptTags) {
      assert.match(m[1], /\btype="module"/i, `${label} script must be type="module"`);
      assert.match(m[1], /\bsrc="[^"]+\?v=2\.0\.0"/i, `${label} script must use ?v=2.0.0`);
    }
  }

  for (const [label, js] of [['excel-app.js', excelJs], ['word-app.js', wordJs], ['workbench-shared.js', sharedJs]]) {
    assert.doesNotMatch(
      js,
      /\son(click|change|input|error|load|submit|keydown)\s*=/i,
      `${label} must not inject inline event handlers`
    );
  }

  // 2. ExcelAgent strict isolation (zero Word / PDF / PPT / 4-in-1 launcher traces)
  for (const forbidden of [
    'word-viewer', 'pdf-viewer', 'ppt-viewer',
    'pdf-deep.css', 'ppt-deep.css',
    'id="word-app"', 'id="pdf-app"', 'id="ppt-app"',
    'id="app-launcher"', 'btn-back-launcher', '← 套件', '?app=word', '?app=pdf', '?app=ppt'
  ]) {
    assert.ok(!excelHtml.includes(forbidden), `excel/index.html must not reference "${forbidden}"`);
    assert.ok(!excelJs.includes(forbidden), `excel-app.js must not reference "${forbidden}"`);
  }

  // 3. WordAgent strict isolation (zero Excel / Univer / PDF / PPT / 4-in-1 launcher traces)
  for (const forbidden of [
    'univer-sheets', 'univer-bridge', 'pdf-viewer', 'ppt-viewer',
    'pdf-deep.css', 'ppt-deep.css',
    'id="univer-app"', 'id="pdf-app"', 'id="ppt-app"',
    'id="app-launcher"', 'btn-back-launcher', '← 套件', '?app=excel', '?app=pdf', '?app=ppt'
  ]) {
    assert.ok(!wordHtml.includes(forbidden), `word/index.html must not reference "${forbidden}"`);
    assert.ok(!wordJs.includes(forbidden), `word-app.js must not reference "${forbidden}"`);
  }

  // 4. WordAgent 3-column workbench structure check
  assert.ok(wordHtml.includes('id="outline-pane"'), 'WordAgent must include left outline pane');
  assert.ok(wordHtml.includes('id="word-paper-sheet"'), 'WordAgent must include centered paper canvas');
  assert.ok(wordHtml.includes('id="context-rail"'), 'WordAgent must include right context rail');
  assert.ok(wordHtml.includes('data-view-mode="revisions"'), 'WordAgent must support revisions view mode');
  assert.ok(wordHtml.includes('data-view-mode="final"'), 'WordAgent must support final view mode');

  // 5. ExcelAgent full-width canvas + minimal topbar + unified right rail check
  assert.ok(excelHtml.includes('id="univer-app"'), 'ExcelAgent must include full-width Univer canvas');
  assert.ok(excelHtml.includes('id="context-rail"'), 'ExcelAgent must include unified right context rail');
  for (const tab of ['ai', 'versions', 'cursors', 'skills']) {
    assert.ok(excelHtml.includes(`data-rail-tab="${tab}"`), `ExcelAgent right rail must include "${tab}" tab`);
  }

  console.log('[PASS] Static isolation, strict CSP, zero inline handlers, and layout structure checks');
}

function checkI18nParity() {
  const i18nSrc = read(I18N_JS);
  const zhStart = i18nSrc.indexOf("'zh-CN': {");
  const enStart = i18nSrc.indexOf("'en-US': {");
  assert.ok(zhStart > 0 && enStart > zhStart, 'i18n.js must define zh-CN and en-US blocks');

  const zhBlock = i18nSrc.slice(zhStart, enStart);
  const enBlock = i18nSrc.slice(enStart);

  const extractDictKeys = (block) => {
    const keys = new Set();
    for (const m of block.matchAll(/^\s*'([^']+)'\s*:/gm)) {
      keys.add(m[1]);
    }
    return keys;
  };

  const zhKeys = extractDictKeys(zhBlock);
  const enKeys = extractDictKeys(enBlock);

  const usedKeys = new Set();
  for (const filePath of [EXCEL_HTML, WORD_HTML]) {
    const html = read(filePath);
    for (const m of html.matchAll(/data-i18n(?:-(?:title|placeholder|aria))?="([^"]+)"/g)) {
      usedKeys.add(m[1]);
    }
  }
  for (const filePath of [EXCEL_JS, WORD_JS, SHARED_JS]) {
    const js = read(filePath);
    for (const m of js.matchAll(/\bt\(\s*'([^']+)'/g)) {
      usedKeys.add(m[1]);
    }
  }

  assert.ok(usedKeys.size > 40, `Expected >40 i18n keys used across Loop 4 UI, found ${usedKeys.size}`);

  const missingZh = [...usedKeys].filter((k) => !zhKeys.has(k));
  const missingEn = [...usedKeys].filter((k) => !enKeys.has(k));
  assert.deepEqual(missingZh, [], `Missing zh-CN i18n keys: ${missingZh.join(', ')}`);
  assert.deepEqual(missingEn, [], `Missing en-US i18n keys: ${missingEn.join(', ')}`);

  console.log(`[PASS] Bilingual i18n parity check (${usedKeys.size} keys verified in both zh-CN and en-US)`);
}

async function runLiveClosedLoopApiChecks() {
  const port = 5289;
  const baseUrl = `http://127.0.0.1:${port}`;
  const tempDataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'oas-loop4-'));
  const hostDll = path.join(ROOT, 'src', 'Studio.Host', 'bin', 'Debug', 'net10.0', 'Studio.Host.dll');

  const proc = spawn(
    fs.existsSync(hostDll)
      ? 'dotnet'
      : 'dotnet',
    fs.existsSync(hostDll)
      ? [hostDll, '--urls', baseUrl, `--Studio:DataDir=${tempDataDir}`]
      : ['run', '--project', 'src/Studio.Host/Studio.Host.csproj', '--no-build', '--urls', baseUrl, '--', `--Studio:DataDir=${tempDataDir}`],
    {
      cwd: path.join(ROOT, 'src', 'Studio.Host'),
      stdio: ['ignore', 'pipe', 'pipe']
    }
  );

  const logs = [];
  proc.stdout.on('data', (c) => logs.push(c.toString()));
  proc.stderr.on('data', (c) => logs.push(c.toString()));

  const waitReady = async (timeoutMs = 20000) => {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      try {
        const res = await fetch(`${baseUrl}/api/workspace/documents`);
        if (res.ok) return;
      } catch { /* retry */ }
      await new Promise((r) => setTimeout(r, 250));
    }
    throw new Error(`Studio.Host did not start in time:\n${logs.join('')}`);
  };

  try {
    await waitReady();

    // 1. Standalone route checks (/excel -> /apps/excel/, /word -> /apps/word/)
    const excelRes = await fetch(`${baseUrl}/excel?lang=en`);
    assert.equal(excelRes.status, 200);
    assert.ok(excelRes.url.includes('/apps/excel/'), `Expected /excel to resolve to /apps/excel/, got ${excelRes.url}`);
    const excelHtml = await excelRes.text();
    assert.ok(excelHtml.includes('excel-app.js?v=2.0.0'), 'ExcelAgent page must reference excel-app.js');

    const wordRes = await fetch(`${baseUrl}/word?lang=en`);
    assert.equal(wordRes.status, 200);
    assert.ok(wordRes.url.includes('/apps/word/'), `Expected /word to resolve to /apps/word/, got ${wordRes.url}`);
    const wordHtml = await wordRes.text();
    assert.ok(wordHtml.includes('word-app.js?v=2.0.0'), 'WordAgent page must reference word-app.js');

    // 2. Excel closed loop: checkpoint + git graph + export/download + cursors
    const sampleSnapshot = JSON.stringify({
      id: 'fin-model-01',
      name: 'Q4 Sales',
      sheetOrder: ['sheet-1'],
      sheets: {
        'sheet-1': {
          id: 'sheet-1',
          name: 'Sales',
          cellData: {
            0: { 0: { v: 'Region' }, 1: { v: 'Q4' } },
            1: { 0: { v: 'North' }, 1: { v: 1560 } }
          }
        }
      }
    });

    const cpRes = await fetch(`${baseUrl}/api/git/checkpoint`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: 'studio-excel',
        branchId: 'main',
        documentId: 'fin-model-01',
        snapshotJson: sampleSnapshot,
        message: 'Loop 4 base layer',
        forceKeyframe: true
      })
    });
    assert.equal(cpRes.status, 200, 'Excel checkpoint must succeed');

    const exportRes = await fetch(`${baseUrl}/api/excel/export`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        documentId: 'fin-model-01',
        snapshotJson: sampleSnapshot,
        message: 'Loop 4 export'
      })
    });
    assert.equal(exportRes.status, 200, 'Excel export must succeed');
    const exportPayload = await exportRes.json();
    assert.ok(exportPayload.downloadUrl, 'Excel export must return downloadUrl');

    const dlRes = await fetch(`${baseUrl}${exportPayload.downloadUrl}`);
    assert.equal(dlRes.status, 200, 'Excel download must return 200');
    const xlsxBytes = new Uint8Array(await dlRes.arrayBuffer());
    assert.equal(xlsxBytes[0], 0x50, 'Exported xlsx must have ZIP PK header');
    assert.equal(xlsxBytes[1], 0x4b, 'Exported xlsx must have ZIP PK header');

    const cursorRes = await fetch(`${baseUrl}/api/canvas/cursors`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: 'studio-excel',
        cursors: [{ cursorId: 'agent:test', documentId: 'fin-model-01', agentName: 'Tester', anchor: 'B2', phase: 'executing' }]
      })
    });
    assert.equal(cursorRes.status, 200, 'Multi-cursor upsert must succeed');

    // 3. Word closed loop: projection + comment + propose-edit + resolve + export + git graph
    const projRes = await fetch(`${baseUrl}/api/word/projection?documentId=report-q4-01`);
    assert.equal(projRes.status, 200, 'Word projection must load');
    const projData = await projRes.json();
    const firstBlock = projData.projection?.blocks?.find((b) => (b.plainText || '').trim().length > 4);
    assert.ok(firstBlock, 'Word sample document must have at least one non-empty block');

    const cmtRes = await fetch(`${baseUrl}/api/word/comments`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: 'studio-word',
        branchId: 'main',
        documentId: 'report-q4-01',
        blockId: firstBlock.blockId,
        commentText: 'Loop 4 review comment',
        author: 'human:word-agent'
      })
    });
    assert.equal(cmtRes.status, 200, 'Word add comment must succeed');
    const cmtData = await cmtRes.json();
    assert.ok((cmtData.track?.projection?.comments ?? []).some((c) => c.text === 'Loop 4 review comment'));

    const wordSnippet = firstBlock.plainText.trim().slice(0, 4);
    const editRes = await fetch(`${baseUrl}/api/word/propose-edit`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: 'studio-word',
        branchId: 'main',
        documentId: 'report-q4-01',
        blockId: firstBlock.blockId,
        findText: wordSnippet,
        replaceText: `${wordSnippet}*`,
        author: 'human:word-agent'
      })
    });
    assert.equal(editRes.status, 200, 'Word propose-edit must succeed');
    const editData = await editRes.json();
    assert.ok((editData.track?.projection?.pendingRevisions ?? []).length > 0, 'Propose-edit must create pending revisions');

    const resolveRes = await fetch(`${baseUrl}/api/word/revisions/resolve`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: 'studio-word',
        branchId: 'main',
        documentId: 'report-q4-01',
        revisionIds: null,
        accept: true,
        author: 'human:word-agent'
      })
    });
    assert.equal(resolveRes.status, 200, 'Word resolve revisions must succeed');

    const docxRes = await fetch(`${baseUrl}/api/word/export?documentId=report-q4-01`);
    assert.equal(docxRes.status, 200, 'Word export must return 200');
    const docxBytes = new Uint8Array(await docxRes.arrayBuffer());
    assert.equal(docxBytes[0], 0x50, 'Exported docx must have ZIP PK header');
    assert.equal(docxBytes[1], 0x4b, 'Exported docx must have ZIP PK header');

    const wordGraphRes = await fetch(`${baseUrl}/api/git/graph?workspaceId=studio-word&documentId=report-q4-01`);
    assert.equal(wordGraphRes.status, 200);
    const wordGraph = await wordGraphRes.json();
    assert.ok((wordGraph.commits ?? []).length >= 3, 'Word LayerFS graph must record comment/edit/resolve layers');

    console.log('[PASS] Live closed-loop API checks for ExcelAgent and WordAgent');
  } finally {
    if (proc.exitCode === null) {
      proc.kill('SIGTERM');
    }
    try { fs.rmSync(tempDataDir, { recursive: true, force: true }); } catch { /* ignore */ }
  }
}

checkStaticIsolationAndCsp();
checkI18nParity();
await runLiveClosedLoopApiChecks();
console.log('ALL LOOP 4 EXCELAGENT & WORDAGENT VERIFICATION CHECKS PASSED.');
