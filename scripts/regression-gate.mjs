import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import {
  PRODUCTS,
  REPO_ROOT,
  STUDIO_METADATA,
  getDotnetExe,
  parseCliArgs
} from './products.config.mjs';

const { flags } = parseCliArgs(process.argv.slice(2));
const skipPublish = Boolean(flags['skip-publish']) && !Boolean(flags['with-publish']);
const cleanPublish = Boolean(flags.clean);

function runStep(title, command, args) {
  console.log(`\n=== ${title} ===`);
  const res = spawnSync(command, args, {
    cwd: REPO_ROOT,
    stdio: 'inherit'
  });
  if (res.status !== 0) {
    throw new Error(`Step failed (${res.status ?? 'unknown'}): ${title}`);
  }
}

function checkDocsSyncAndHygiene() {
  console.log('\n=== [1/6] Docs-Sync, Version Alignment & Hardcoded-Path Hygiene ===');
  const errors = [];

  // 1. Verify StudioTelemetry.ServiceVersion matches STUDIO_METADATA.version
  const telemetryCandidates = [
    path.join(REPO_ROOT, 'src', 'Studio.Core', 'Observability', 'StudioTelemetry.cs'),
    path.join(REPO_ROOT, 'src', 'Studio.Host', 'Observability', 'StudioTelemetry.cs')
  ];
  const telemetryPath = telemetryCandidates.find((p) => fs.existsSync(p));
  if (telemetryPath) {
    const telemetrySrc = fs.readFileSync(telemetryPath, 'utf8');
    const m = /ServiceVersion\s*=\s*"([^"]+)"/.exec(telemetrySrc);
    if (!m || m[1] !== STUDIO_METADATA.version) {
      errors.push(`StudioTelemetry.ServiceVersion is '${m?.[1] ?? 'missing'}', expected '${STUDIO_METADATA.version}'.`);
    }
  } else {
    errors.push('Missing StudioTelemetry.cs in src/Studio.Core or src/Studio.Host.');
  }

  // 2. Verify actual Skills directory counts on disk
  const resolveSkillDir = (sub) => [
    path.join(REPO_ROOT, 'src', 'Studio.Core', 'Skills', sub),
    path.join(REPO_ROOT, 'src', 'Studio.Host', 'Skills', sub)
  ].find((p) => fs.existsSync(p)) ?? path.join(REPO_ROOT, 'src', 'Studio.Core', 'Skills', sub);
  const builtinDir = resolveSkillDir('builtin');
  const communityDir = resolveSkillDir('community');
  const countSkillDirs = (dir) => fs.readdirSync(dir, { withFileTypes: true })
    .filter((e) => e.isDirectory() && fs.existsSync(path.join(dir, e.name, 'SKILL.md'))).length;

  const actualBuiltin = countSkillDirs(builtinDir);
  const actualCommunity = countSkillDirs(communityDir);
  if (actualBuiltin !== STUDIO_METADATA.builtinSkills) {
    errors.push(`Builtin skills on disk=${actualBuiltin}, expected ${STUDIO_METADATA.builtinSkills}.`);
  }
  if (actualCommunity !== STUDIO_METADATA.communitySkills) {
    errors.push(`Community skills on disk=${actualCommunity}, expected ${STUDIO_METADATA.communitySkills}.`);
  }

  // 3. Scan active docs & scripts for hardcoded local Windows paths
  const activeDocs = [
    'README.md',
    'README.en.md',
    'docs/QUICKSTART.md',
    'docs/agent-integration.md',
    'CHANGELOG.md'
  ];

  const scriptFiles = fs.readdirSync(path.join(REPO_ROOT, 'scripts'))
    .filter((f) => f.endsWith('.mjs') || f.endsWith('.ps1'))
    .map((f) => path.join('scripts', f));

  const forbiddenPathPatterns = [
    { label: 'Hardcoded V:\\ drive path', regex: /V:\\/i },
    { label: 'Hardcoded C:\\Program Files path', regex: /C:\\Program Files/i }
  ];

  for (const relPath of [...activeDocs, ...scriptFiles]) {
    // Allow products.config.mjs browser auto-discovery fallback table and this gate's own regex definition
    if (relPath === path.join('scripts', 'products.config.mjs') || relPath === path.join('scripts', 'regression-gate.mjs')) {
      continue;
    }
    const absPath = path.join(REPO_ROOT, relPath);
    if (!fs.existsSync(absPath)) {
      errors.push(`Missing expected file: ${relPath}`);
      continue;
    }
    const content = fs.readFileSync(absPath, 'utf8');
    for (const { label, regex } of forbiddenPathPatterns) {
      if (regex.test(content)) {
        errors.push(`${relPath}: contains ${label}`);
      }
    }
  }

  // 4. Verify active docs reflect v2.1.0, 51 MCP tools, 14 skills, and 4-product topology
  const docRequirements = [
    { file: 'README.md', mustContain: ['v2.1.0', '51', '14', 'ExcelAgent', 'WordAgent', 'PdfAgent', 'PptAgent', '5181', '5184'] },
    { file: 'README.en.md', mustContain: ['v2.1.0', '51', '14', 'ExcelAgent', 'WordAgent', 'PdfAgent', 'PptAgent', '5181', '5184'] },
    { file: 'docs/agent-integration.md', mustContain: ['2.1.0', '51', '14', '5181', '5182', '5183', '5184', '/mcp/excel', '/mcp/word', '/mcp/pdf', '/mcp/ppt'] },
    { file: 'docs/QUICKSTART.md', mustContain: ['2.1.0', '5181', '5184', 'regression-gate.mjs'] },
    { file: 'CHANGELOG.md', mustContain: ['v2.1.0', 'WordDeepEngine', '51', '14'] }
  ];

  for (const { file, mustContain } of docRequirements) {
    const content = fs.readFileSync(path.join(REPO_ROOT, file), 'utf8');
    for (const token of mustContain) {
      if (!content.includes(token)) {
        errors.push(`${file}: missing required v2.1.0 / 4-product sync token '${token}'`);
      }
    }
  }

  if (errors.length > 0) {
    console.error('Docs-sync & hygiene checks failed:');
    for (const err of errors) console.error(`  - ${err}`);
    throw new Error(`Docs-sync gate failed with ${errors.length} issue(s).`);
  }

  console.log(
    `[PASS] Docs-sync & hygiene OK (v${STUDIO_METADATA.version}, ${STUDIO_METADATA.totalMcpTools} MCP tools, ${actualBuiltin}+${actualCommunity}=${STUDIO_METADATA.totalSkills} skills, ${PRODUCTS.length} products, 0 hardcoded paths)`
  );
}

try {
  checkDocsSyncAndHygiene();
  runStep('[2/6] xUnit Test Suite (dotnet test)', getDotnetExe(), ['test', 'OfficeAgentStudio.sln', '--nologo']);
  runStep('[3/6] Studio.Web.Core Static CSP/i18n Audit', process.execPath, ['--test', 'src/Studio.Web.Core/tests/static-audit.test.mjs']);
  runStep('[4/6] Excel Bridge Node Unit Tests', process.execPath, ['scripts/test-excel-bridge-unit.mjs']);
  runStep('[5/6] Stdio MCP Proxy Verification', process.execPath, ['scripts/test-stdio.mjs']);

  if (!skipPublish) {
    runStep('[6a/6] Cross-Platform Publish', process.execPath, ['scripts/publish-products.mjs']);
    runStep('[6b/6] 4-Product Published Smoke Verification', process.execPath, ['scripts/smoke-product.mjs', '--product', 'all']);
    runStep('[6c/6] Legacy Published Smoke Compatibility', process.execPath, ['scripts/smoke-published.mjs']);
  } else {
    runStep('[6/6] 4-Product Build Smoke Verification (--skip-publish)', process.execPath, ['scripts/smoke-product.mjs', '--product', 'all', '--from-build']);
  }

  console.log('\nALL REGRESSION GATE CHECKS PASSED.');
} finally {
  if (cleanPublish) {
    const publishDir = path.join(REPO_ROOT, 'publish');
    if (fs.existsSync(publishDir)) {
      fs.rmSync(publishDir, { recursive: true, force: true });
      console.log('[regression-gate] Cleaned temporary publish/ directory.');
    }
  }
}
