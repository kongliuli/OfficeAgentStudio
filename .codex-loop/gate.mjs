#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const TARGET_BRANCH = 'codex/loop-v1-release';

function parseArgs(argv) {
  if (argv.includes('--status')) return { mode: 'status' };
  if (argv.includes('--all')) return { mode: 'all' };
  const idx = argv.indexOf('--milestone');
  if (idx !== -1 && argv[idx + 1]) return { mode: 'milestone', milestone: argv[idx + 1] };
  return { mode: 'status' };
}

function run(cmd, args, opts = {}) {
  console.log(`> ${cmd} ${args.join(' ')}`);
  const res = spawnSync(cmd, args, { stdio: 'inherit', shell: false, ...opts });
  if (res.status !== 0) {
    throw new Error(`Command failed (${res.status}): ${cmd} ${args.join(' ')}`);
  }
}

function capture(cmd, args) {
  const res = spawnSync(cmd, args, { encoding: 'utf8', shell: false });
  return { status: res.status ?? 1, stdout: (res.stdout || '').trim() };
}

function ensureFile(relPath, minBytes = 20) {
  const fp = path.resolve(relPath);
  if (!fs.existsSync(fp)) throw new Error(`Missing required file: ${relPath}`);
  const sz = fs.statSync(fp).size;
  if (sz < minBytes) throw new Error(`File too small (${sz}B < ${minBytes}B): ${relPath}`);
  console.log(`[OK] ${relPath} (${sz} bytes)`);
}

function checkBranch() {
  const br = capture('git', ['rev-parse', '--abbrev-ref', 'HEAD']);
  if (br.status !== 0 || br.stdout !== TARGET_BRANCH) {
    throw new Error(`Expected git branch '${TARGET_BRANCH}', got '${br.stdout || 'ERR'}'`);
  }
  console.log(`[OK] branch=${br.stdout}`);
}

function checkMilestone(id) {
  if (id === 'M1') {
    checkBranch();
    ensureFile('tests/Studio.Host.Tests/V05SecurityTests.cs', 300);
    run('dotnet', ['test', 'OfficeAgentStudio.sln', '--nologo']);
  } else if (id === 'M2') {
    checkBranch();
    ensureFile('tests/Studio.Host.Tests/V05StressFixtureTests.cs', 300);
    run('dotnet', ['test', 'OfficeAgentStudio.sln', '--nologo']);
  } else if (id === 'M3') {
    checkBranch();
    run('dotnet', ['test', 'OfficeAgentStudio.sln', '--nologo']);
    run('node', ['scripts/test-stdio.mjs']);
  } else if (id === 'M4') {
    checkBranch();
    ensureFile('scripts/smoke-published.mjs', 200);
    const exeCandidates = ['publish/Studio.Host.exe', 'publish/Studio.Host'];
    const found = exeCandidates.find((p) => fs.existsSync(path.resolve(p)));
    if (!found) throw new Error(`Missing published binary (checked ${exeCandidates.join(', ')})`);
    run('node', ['scripts/smoke-published.mjs']);
  } else if (id === 'M5') {
    checkBranch();
    ensureFile('README.md', 300);
    ensureFile('README.en.md', 300);
    ensureFile('CHANGELOG.md', 200);
    ensureFile('docs/QUICKSTART.md', 200);
    const shotDir = path.resolve('docs/screenshots');
    if (!fs.existsSync(shotDir)) throw new Error('Missing docs/screenshots/');
    const assets = fs.readdirSync(shotDir).filter((f) => /\.(png|jpe?g|webp|svg)$/i.test(f));
    if (assets.length < 3) throw new Error(`Expected >=3 visual assets in docs/screenshots/, found ${assets.length}`);
    console.log(`[OK] docs/screenshots/ has ${assets.length} assets`);
  } else if (id === 'M6') {
    checkBranch();
    ensureFile('HANDOFF_RELEASE.md', 300);
    run('dotnet', ['test', 'OfficeAgentStudio.sln', '--nologo']);
    run('node', ['scripts/test-stdio.mjs']);
    run('node', ['scripts/smoke-published.mjs']);
  } else {
    throw new Error(`Unknown milestone: ${id}`);
  }
}

function main() {
  const args = parseArgs(process.argv.slice(2));
  const statePath = path.resolve('.codex-loop/STATE.json');
  if (args.mode === 'status') {
    const state = JSON.parse(fs.readFileSync(statePath, 'utf8'));
    const br = capture('git', ['rev-parse', '--abbrev-ref', 'HEAD']);
    console.log(`[STATUS] ${state.project} | branch=${br.stdout || 'UNKNOWN'} (target: ${TARGET_BRANCH})`);
    for (const m of state.milestones) {
      console.log(`  - ${m.id}: [${m.status}] ${m.title}`);
    }
    return;
  }
  if (args.mode === 'milestone') {
    checkMilestone(args.milestone);
    console.log(`[GATE PASS] ${args.milestone}`);
    return;
  }
  if (args.mode === 'all') {
    for (const m of ['M1', 'M2', 'M3', 'M4', 'M5', 'M6']) {
      checkMilestone(m);
    }
    console.log('[GATE PASS] ALL (M1-M6)');
  }
}

try {
  main();
} catch (err) {
  console.error(`[GATE FAIL] ${err.message}`);
  process.exit(1);
}
