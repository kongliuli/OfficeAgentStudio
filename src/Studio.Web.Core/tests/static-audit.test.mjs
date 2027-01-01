// src/Studio.Web.Core/tests/static-audit.test.mjs
// Node.js ESM Static Audit & Core Unit Test Suite for Studio.Web.Core
// Run: node --test src/Studio.Web.Core/tests/static-audit.test.mjs

import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  t,
  getLocale,
  setLocale,
  toggleLocale,
  onLocaleChange,
  registerMessages,
  getMessageCatalog,
  EventBus,
  escapeHtml,
  renderSafeMarkdown,
  formatFileSize,
  createModalityAdapter,
  validateModalityAdapter,
  assignVersionLanes,
  describeSemanticDiffOp
} from '../index.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const CORE_ROOT = path.resolve(__dirname, '..');

function collectFiles(dir, exts, excludeDirs = new Set(['tests'])) {
  const results = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (excludeDirs.has(entry.name)) continue;
      results.push(...collectFiles(full, exts, excludeDirs));
    } else if (exts.includes(path.extname(entry.name).toLowerCase())) {
      results.push(full);
    }
  }
  return results;
}

function stripComments(content, ext) {
  if (ext === '.html') {
    return content.replace(/<!--[\s\S]*?-->/g, '');
  }
  return content
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/^\s*\/\/.*$/gm, '');
}

test('Static CSP Audit: zero inline event handlers (on*=) in HTML and JS files', () => {
  const files = collectFiles(CORE_ROOT, ['.html', '.js', '.mjs']);
  assert.ok(files.length >= 10, `Expected at least 10 source files, found ${files.length}`);

  const inlineHandlerRe = /\bon(?:click|change|input|submit|keydown|keyup|keypress|mousedown|mouseup|mouseover|mouseout|focus|blur|load|error|drag|drop)\s*=\s*["'`]/i;
  for (const file of files) {
    const ext = path.extname(file).toLowerCase();
    const content = stripComments(fs.readFileSync(file, 'utf8'), ext);
    const rel = path.relative(CORE_ROOT, file);
    assert.equal(
      inlineHandlerRe.test(content),
      false,
      `Found forbidden inline event handler in ${rel}`
    );
  }
});

test('Static CSP Audit: zero inline style="..." attributes in HTML and JS files', () => {
  const files = collectFiles(CORE_ROOT, ['.html', '.js', '.mjs']);
  const inlineStyleAttrRe = /\bstyle\s*=\s*["'`]/i;
  for (const file of files) {
    const ext = path.extname(file).toLowerCase();
    const content = stripComments(fs.readFileSync(file, 'utf8'), ext);
    const rel = path.relative(CORE_ROOT, file);
    assert.equal(
      inlineStyleAttrRe.test(content),
      false,
      `Found forbidden inline style="..." attribute in ${rel}`
    );
  }
});

test('Static Architecture Audit: zero #app-launcher or ?app= routing coupling', () => {
  const files = collectFiles(CORE_ROOT, ['.html', '.js', '.mjs', '.css']);
  for (const file of files) {
    const content = fs.readFileSync(file, 'utf8');
    const rel = path.relative(CORE_ROOT, file);
    // Strip single-line and block comments so architectural comments don't trigger false positives
    const stripped = content
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/^\s*\/\/.*$/gm, '');
    assert.equal(stripped.includes('#app-launcher'), false, `Found #app-launcher reference in ${rel}`);
    assert.equal(stripped.includes('app-launcher'), false, `Found app-launcher reference in ${rel}`);
    assert.equal(stripped.includes('?app='), false, `Found ?app= query routing reference in ${rel}`);
  }
});

test('Static Token Audit: tokens.css defines 48px topbar and z-index scale', () => {
  const tokensCss = fs.readFileSync(path.join(CORE_ROOT, 'styles', 'tokens.css'), 'utf8');
  assert.match(tokensCss, /--oas-topbar-height:\s*48px;/);
  assert.match(tokensCss, /--oas-z-canvas:/);
  assert.match(tokensCss, /--oas-z-capsule:/);
  assert.match(tokensCss, /--oas-z-topbar:/);
  assert.match(tokensCss, /--oas-z-modal:/);
  assert.match(tokensCss, /--oas-z-toast:/);
});

test('i18n Audit: 100% key parity between zh-CN and en-US with no empty values', () => {
  const catalog = getMessageCatalog();
  const zhKeys = Object.keys(catalog['zh-CN']).sort();
  const enKeys = Object.keys(catalog['en-US']).sort();

  assert.ok(zhKeys.length >= 120, `Expected comprehensive i18n dictionary, found ${zhKeys.length} keys`);
  assert.deepEqual(zhKeys, enKeys, 'zh-CN and en-US dictionaries must have 100% identical keys');

  for (const key of zhKeys) {
    assert.ok(String(catalog['zh-CN'][key]).trim().length > 0, `Empty zh-CN translation for ${key}`);
    assert.ok(String(catalog['en-US'][key]).trim().length > 0, `Empty en-US translation for ${key}`);
  }
});

test('i18n Behavior: registerMessages, interpolation, toggleLocale, and onLocaleChange pub-sub', () => {
  setLocale('zh-CN');
  assert.equal(getLocale(), 'zh-CN');

  registerMessages({
    'zh-CN': { 'test.greeting': '你好，{name}' },
    'en-US': { 'test.greeting': 'Hello, {name}' }
  });

  assert.equal(t('test.greeting', { name: 'WordAgent' }), '你好，WordAgent');

  const seen = [];
  const unsub = onLocaleChange((loc) => seen.push(loc));

  toggleLocale();
  assert.equal(getLocale(), 'en-US');
  assert.equal(t('test.greeting', { name: 'WordAgent' }), 'Hello, WordAgent');
  assert.deepEqual(seen, ['en-US']);

  unsub();
  setLocale('zh-CN');
  assert.deepEqual(seen, ['en-US']);
});

test('DOM & Markdown helpers: safe escaping and zero inline style/on* in rendered markdown', () => {
  assert.equal(escapeHtml('<script>alert("x")</script>'), '&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt;');
  assert.equal(formatFileSize(1536), '1.5 KB');

  const md = '# Summary\n\n- **Total**: `1200`\n- Status: OK\n\n| Col1 | Col2 |\n| --- | --- |\n| A | B |';
  const html = renderSafeMarkdown(md);
  assert.match(html, /class="oas-md-heading"/);
  assert.match(html, /<code class="oas-md-code">1200<\/code>/);
  assert.match(html, /<table class="oas-md-table">/);
  assert.equal(/\bstyle\s*=/i.test(html), false);
  assert.equal(/\bon\w+\s*=/i.test(html), false);
});

test('EventBus: on, once, off, emit, clear', () => {
  const bus = new EventBus();
  const log = [];
  const unsub = bus.on('ping', (v) => log.push(`on:${v}`));
  bus.once('ping', (v) => log.push(`once:${v}`));

  bus.emit('ping', 1);
  bus.emit('ping', 2);
  unsub();
  bus.emit('ping', 3);

  assert.deepEqual(log, ['on:1', 'once:1', 'on:2']);
});

test('ModalityAdapter contract validation and defaults', () => {
  assert.throws(() => validateModalityAdapter(null), /non-null object/);
  assert.throws(() => validateModalityAdapter({ kind: 'word' }), /must implement mount/);

  const adapter = createModalityAdapter({
    kind: 'word',
    mount() {}
  });
  assert.equal(adapter.kind, 'word');
  assert.equal(adapter.accept, '.docx');
  assert.equal(typeof adapter.loadDocument, 'function');
  assert.equal(typeof adapter.onLocaleChange, 'function');
});

test('VersionGraph: assignVersionLanes and bilingual describeSemanticDiffOp', () => {
  const commits = [
    { commitId: 'c3', parentCommitId: 'c1', isKeyframe: false },
    { commitId: 'c2', parentCommitId: 'c1', isKeyframe: false },
    { commitId: 'c1', parentCommitId: null, isKeyframe: true }
  ];
  const branches = [
    { branchId: 'main', headCommitId: 'c3' },
    { branchId: 'alt', headCommitId: 'c2' }
  ];
  const { laneOf, maxLane } = assignVersionLanes(commits, branches, 'main');
  assert.equal(laneOf.get('c3'), 0);
  assert.equal(laneOf.get('c2'), 1);
  assert.equal(maxLane, 1);

  setLocale('en-US');
  const cellDesc = describeSemanticDiffOp({ op: 'replace', path: '/sheets/s1/cellData/1/3/f', value: '=SUM(B2:C2)' });
  assert.equal(cellDesc.target, 'Cell D2 (formula)');

  setLocale('zh-CN');
  const cellDescZh = describeSemanticDiffOp({ op: 'replace', path: '/sheets/s1/cellData/1/3/f', value: '=SUM(B2:C2)' });
  assert.equal(cellDescZh.target, '单元格 D2（公式）');
});
