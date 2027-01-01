import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import {
  REPO_ROOT,
  parseCliArgs,
  resolveSelectedProducts
} from './products.config.mjs';
import { publishProducts } from './publish-products.mjs';
import { smokeProduct } from './smoke-product.mjs';

const DOTNET_EXE = process.env.DOTNET_EXE || 'dotnet';
const NODE_EXE = process.execPath;

function runStep(title, command, args, options = {}) {
  console.log(`\n[GATE] ${title}`);
  if (options.dryRun) {
    console.log(`  [DRY-RUN] ${command} ${args.join(' ')}`);
    return { title, status: 'DRY-RUN', durationMs: 0 };
  }
  const start = Date.now();
  const res = spawnSync(command, args, {
    cwd: options.cwd || REPO_ROOT,
    stdio: 'inherit'
  });
  const durationMs = Date.now() - start;
  if (res.status !== 0) {
    throw new Error(`Step "${title}" failed with exit code ${res.status}`);
  }
  return { title, status: 'PASS', durationMs };
}

function checkScriptSyntax(dryRun) {
  const scriptsDir = path.join(REPO_ROOT, 'scripts');
  const mjsFiles = fs
    .readdirSync(scriptsDir)
    .filter((f) => f.endsWith('.mjs'))
    .sort();

  console.log(`\n[GATE] Syntax check scripts/*.mjs (${mjsFiles.length} files)`);
  if (dryRun) {
    console.log(`  [DRY-RUN] node --check ${mjsFiles.map((f) => `scripts/${f}`).join(' ')}`);
    return { title: 'Script syntax checks', status: 'DRY-RUN', durationMs: 0 };
  }
  const start = Date.now();
  for (const file of mjsFiles) {
    const abs = path.join(scriptsDir, file);
    const res = spawnSync(NODE_EXE, ['--check', abs], { cwd: REPO_ROOT, stdio: 'inherit' });
    if (res.status !== 0) {
      throw new Error(`Syntax check failed for scripts/${file}`);
    }
  }
  console.log(`  OK -> all ${mjsFiles.length} scripts passed node --check`);
  return { title: `Script syntax checks (${mjsFiles.length} files)`, status: 'PASS', durationMs: Date.now() - start };
}

function printHelp() {
  console.log(`Usage: node scripts/regression-gate.mjs [options]

Full-repository automated regression gate for OfficeAgentStudio:
  1. Syntax check all scripts/*.mjs
  2. Run 'dotnet test OfficeAgentStudio.sln --nologo'
  3. Run frontend Excel Univer bridge unit tests
  4. Run isolated HTTP/MCP/stdio smoke tests for ExcelAgent, WordAgent, PdfAgent, PptAgent
  5. (Optional) Publish & verify packaged artifacts (--with-publish)

Options:
  --product <excel|word|pdf|ppt|all>   Limit smoke/publish checks to specific product(s) (default: all)
  --with-publish                       Also run publish-products.mjs and published artifact smoke checks
  --skip-dotnet                        Skip 'dotnet test' step
  --skip-smoke                         Skip live HTTP/MCP/stdio smoke steps
  --skip-stdio                         Skip --stdio sub-check inside product smoke tests
  --dry-run                            Print full execution plan without running builds or servers
  --help                               Show this help message
`);
}

async function main() {
  const { flags } = parseCliArgs(process.argv.slice(2));
  if (flags.help) {
    printHelp();
    return;
  }

  const dryRun = Boolean(flags['dry-run']);
  const selected = resolveSelectedProducts(typeof flags.product === 'string' ? flags.product : 'all');
  const summary = [];

  // 1. Script syntax gate
  summary.push(checkScriptSyntax(dryRun));

  // 2. Full solution xUnit test gate
  if (!flags['skip-dotnet']) {
    summary.push(
      runStep(
        'Full-repo xUnit tests (dotnet test)',
        DOTNET_EXE,
        ['test', 'OfficeAgentStudio.sln', '--nologo'],
        { dryRun }
      )
    );
  }

  // 3. Frontend Excel bridge unit test gate
  const excelBridgeTest = path.join(REPO_ROOT, 'scripts', 'test-excel-bridge-unit.mjs');
  if (fs.existsSync(excelBridgeTest)) {
    summary.push(
      runStep(
        'Frontend Excel bridge unit tests',
        NODE_EXE,
        [excelBridgeTest],
        { dryRun }
      )
    );
  }

  // 4. Per-product E2E / HTTP MCP / --stdio smoke gate
  if (!flags['skip-smoke']) {
    for (const product of selected) {
      const start = Date.now();
      await smokeProduct(product, {
        skipStdio: Boolean(flags['skip-stdio']),
        dryRun
      });
      summary.push({
        title: `Smoke ${product.name} (${product.mcpPath})`,
        status: dryRun ? 'DRY-RUN' : 'PASS',
        durationMs: dryRun ? 0 : Date.now() - start
      });
    }
  }

  // 5. Optional publish + published package smoke gate
  if (flags['with-publish']) {
    const pubStart = Date.now();
    publishProducts({
      product: typeof flags.product === 'string' ? flags.product : 'all',
      dryRun
    });
    summary.push({
      title: `Publish artifacts (${selected.map((p) => p.name).join(', ')})`,
      status: dryRun ? 'DRY-RUN' : 'PASS',
      durationMs: dryRun ? 0 : Date.now() - pubStart
    });

    for (const product of selected) {
      const start = Date.now();
      await smokeProduct(product, {
        published: true,
        skipStdio: Boolean(flags['skip-stdio']),
        dryRun
      });
      summary.push({
        title: `Published smoke ${product.name}`,
        status: dryRun ? 'DRY-RUN' : 'PASS',
        durationMs: dryRun ? 0 : Date.now() - start
      });
    }
  }

  console.log('\n================ REGRESSION GATE SUMMARY ================');
  for (const row of summary) {
    const timing = row.durationMs > 0 ? ` (${(row.durationMs / 1000).toFixed(2)}s)` : '';
    console.log(`  [${row.status.padEnd(7)}] ${row.title}${timing}`);
  }
  console.log('=========================================================');
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  main().catch((err) => {
    console.error('\nREGRESSION GATE FAILED:', err?.message || err);
    process.exitCode = 1;
  });
}
