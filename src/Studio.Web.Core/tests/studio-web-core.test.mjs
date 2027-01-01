// src/Studio.Web.Core/tests/studio-web-core.test.mjs
// Automated Node.js verification for Studio.Web.Core:
//   1. Zero-build native ES Module exports check
//   2. Strict CSP static audit (zero inline event handlers, zero inline scripts/styles, zero eval)
//   3. Zero #app-launcher or ?app= routing coupling
//   4. Bilingual i18n zh-CN / en-US key & placeholder parity + live switching

import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import * as Core from '../index.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const coreDir = path.resolve(__dirname, '..');

function walkFiles(dir, exts) {
  const results = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...walkFiles(full, exts));
    } else if (exts.some((ext) => entry.name.endsWith(ext))) {
      results.push(full);
    }
  }
  return results;
}

// 1. Verify ES Module barrel exports
const expectedExports = [
  'getLocale',
  'setLocale',
  'toggleLocale',
  'onLocaleChange',
  't',
  'applyI18nToDom',
  'registerMessages',
  'getSupportedLocales',
  'getMessages',
  'createElement',
  'clearElement',
  'escapeHtml',
  'TopbarController',
  'createTopbar',
  'ContextualPanelController',
  'createContextualPanel',
  'CONTEXTUAL_TABS',
  'ReplayCapsuleController',
  'createReplayCapsule',
  'SettingsModalController',
  'createSettingsModal',
  'renderLayerFsGraph',
  'StudioShell',
  'createStudioShell'
];
for (const name of expectedExports) {
  assert.ok(name in Core, `Missing expected export "${name}" from Studio.Web.Core/index.js`);
}
assert.deepEqual(
  Core.CONTEXTUAL_TABS.map((tab) => tab.id),
  ['assistant', 'versions', 'skills', 'cursors'],
  'Contextual panel must expose exactly the 4 unified tabs in order'
);
console.log('[PASS] Native ES Module exports & 4-tab definition');

// 2. Strict CSP & Coupling Static Audit across all Studio.Web.Core files (excluding this test file)
const allFiles = walkFiles(coreDir, ['.html', '.js', '.mjs', '.css'])
  .filter((f) => !f.endsWith('studio-web-core.test.mjs') && !f.endsWith('e2e-shell-browser.mjs'));

const INLINE_HANDLER_RE = /\son(?:click|change|input|submit|keydown|keyup|keypress|load|error|mouseover|mouseout|focus|blur)\s*=/i;
const INLINE_STYLE_ATTR_RE = /\sstyle\s*=\s*["']/i;
const EVAL_RE = /\beval\s*\(|\bnew\s+Function\s*\(/;
const JAVASCRIPT_URL_RE = /javascript:/i;
const LAUNCHER_COUPLING_RE = /#app-launcher|\?app=/i;

for (const filePath of allFiles) {
  const rel = path.relative(coreDir, filePath);
  const content = fs.readFileSync(filePath, 'utf8');

  assert.ok(!INLINE_HANDLER_RE.test(content), `CSP violation (inline event handler) in ${rel}`);
  assert.ok(!INLINE_STYLE_ATTR_RE.test(content), `CSP violation (inline style attribute) in ${rel}`);
  assert.ok(!EVAL_RE.test(content), `CSP violation (eval/Function) in ${rel}`);
  assert.ok(!JAVASCRIPT_URL_RE.test(content), `CSP violation (javascript: URL) in ${rel}`);
  assert.ok(!LAUNCHER_COUPLING_RE.test(content), `Routing/launcher coupling (#app-launcher or ?app=) found in ${rel}`);

  if (filePath.endsWith('.html')) {
    const inlineScriptRe = /<script(?![^>]*\bsrc=)[^>]*>[\s\S]*?<\/script>/i;
    assert.ok(!inlineScriptRe.test(content), `CSP violation (inline <script> tag) in ${rel}`);
  }
}
console.log(`[PASS] Strict CSP & zero launcher/?app= coupling audit (${allFiles.length} files scanned)`);

// 3. Bilingual i18n parity & live switching check
const locales = Core.getSupportedLocales();
assert.deepEqual(locales, ['zh-CN', 'en-US']);

const zhMessages = Core.getMessages('zh-CN');
const enMessages = Core.getMessages('en-US');
const zhKeys = Object.keys(zhMessages).sort();
const enKeys = Object.keys(enMessages).sort();

assert.deepEqual(zhKeys, enKeys, 'zh-CN and en-US must have identical key sets');
assert.ok(zhKeys.length >= 60, `Expected at least 60 i18n keys, found ${zhKeys.length}`);

const extractPlaceholders = (str) => [...String(str).matchAll(/\{([a-zA-Z0-9_]+)\}/g)].map((m) => m[1]).sort();
for (const key of zhKeys) {
  assert.ok(String(zhMessages[key]).trim().length > 0, `Empty zh-CN message for key "${key}"`);
  assert.ok(String(enMessages[key]).trim().length > 0, `Empty en-US message for key "${key}"`);
  assert.deepEqual(
    extractPlaceholders(zhMessages[key]),
    extractPlaceholders(enMessages[key]),
    `Placeholder mismatch between zh-CN and en-US for key "${key}"`
  );
}

// Verify live locale switching & listener notification
Core.setLocale('zh-CN');
assert.equal(Core.getLocale(), 'zh-CN');
assert.equal(Core.t('panel.tab.assistant'), 'AI 助手');
assert.equal(Core.t('panel.tab.versions'), '版本线');
assert.equal(Core.t('panel.tab.skills'), '技能');
assert.equal(Core.t('panel.tab.cursors'), '动态光标');

const observedLocales = [];
const unsub = Core.onLocaleChange((next) => observedLocales.push(next));

Core.toggleLocale();
assert.equal(Core.getLocale(), 'en-US');
assert.equal(Core.t('panel.tab.assistant'), 'AI Assistant');
assert.equal(Core.t('panel.tab.versions'), 'Versions');
assert.equal(Core.t('panel.tab.skills'), 'Skills');
assert.equal(Core.t('panel.tab.cursors'), 'Live Cursors');
assert.deepEqual(observedLocales, ['en-US']);

// Verify product-specific message extension
Core.registerMessages('zh-CN', { 'test.custom': '测试 {n}' });
Core.registerMessages('en-US', { 'test.custom': 'Test {n}' });
assert.equal(Core.t('test.custom', { n: 3 }), 'Test 3');
Core.setLocale('zh-CN');
assert.equal(Core.t('test.custom', { n: 3 }), '测试 3');
unsub();

console.log(`[PASS] Bilingual i18n parity (${zhKeys.length} keys) & live switching`);

// 4. Verify escapeHtml helper
assert.equal(Core.escapeHtml(`<img onerror="alert(1)">`), '&lt;img onerror=&quot;alert(1)&quot;&gt;');
console.log('[PASS] DOM escapeHtml helper');

console.log('ALL STUDIO.WEB.CORE NODE TESTS PASSED.');
