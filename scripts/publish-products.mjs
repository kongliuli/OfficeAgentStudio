import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import {
  REPO_ROOT,
  getDefaultRuntimeIdentifier,
  parseCliArgs,
  resolveProductTarget,
  resolvePublishedLaunchSpec,
  resolveSelectedProducts
} from './products.config.mjs';

const DOTNET_EXE = process.env.DOTNET_EXE || 'dotnet';

export function publishProducts(options = {}) {
  const selected = resolveSelectedProducts(options.product || 'all');
  const configuration = options.configuration || 'Release';
  const runtime = options.runtime || getDefaultRuntimeIdentifier();
  const selfContained = Boolean(options.selfContained);
  const dryRun = Boolean(options.dryRun);

  const targets = selected.map((product) =>
    resolveProductTarget(product, {
      project: selected.length === 1 ? options.project : undefined,
      publishDir: selected.length === 1 ? options.outputDir : undefined,
      configuration
    })
  );

  // Deduplicate by (projectPath, publishDir) so pre-merge fallback Studio.Host is only published once.
  const uniqueTasks = [];
  const seen = new Set();
  for (const target of targets) {
    if (!target.projectPath) {
      throw new Error(`No project file found for ${target.product.name}.`);
    }
    const key = `${target.projectPath}::${target.publishDir}`;
    if (seen.has(key)) continue;
    seen.add(key);
    uniqueTasks.push(target);
  }

  const results = [];
  for (const target of uniqueTasks) {
    const label = target.isStandaloneHost ? target.product.name : 'Studio.Host (compat)';
    const args = [
      'publish',
      target.projectPath,
      '-c',
      configuration,
      '-r',
      runtime,
      '--self-contained',
      selfContained ? 'true' : 'false',
      '-o',
      target.publishDir,
      '--nologo'
    ];

    if (dryRun) {
      console.log(`[DRY-RUN] Publish ${label} -> ${target.publishDir}`);
      console.log(`          ${DOTNET_EXE} ${args.join(' ')}`);
      results.push({ label, publishDir: target.publishDir, dryRun: true });
      continue;
    }

    if (fs.existsSync(target.publishDir)) {
      fs.rmSync(target.publishDir, { recursive: true, force: true });
    }
    fs.mkdirSync(target.publishDir, { recursive: true });

    console.log(`\nPublishing ${label} (${configuration} / ${runtime}) -> ${target.publishDir}`);
    const proc = spawnSync(DOTNET_EXE, args, {
      cwd: REPO_ROOT,
      stdio: 'inherit'
    });
    if (proc.status !== 0) {
      throw new Error(`dotnet publish failed for ${label} with exit code ${proc.status}`);
    }

    const launchSpec = resolvePublishedLaunchSpec(target, DOTNET_EXE);
    if (!launchSpec) {
      throw new Error(`Publish succeeded but executable/DLL not found in ${target.publishDir}`);
    }
    const skillsDir = path.join(target.publishDir, 'skills', 'builtin');
    if (!fs.existsSync(skillsDir)) {
      throw new Error(`Publish output missing skills/builtin directory: ${skillsDir}`);
    }
    const wwwrootDir = path.join(target.publishDir, 'wwwroot');
    if (!fs.existsSync(wwwrootDir)) {
      throw new Error(`Publish output missing wwwroot directory: ${wwwrootDir}`);
    }

    console.log(`  OK -> artifact: ${launchSpec.artifactPath}`);
    console.log(`  OK -> skills/builtin & wwwroot verified`);
    console.log(`  Run UI   : ${launchSpec.command} ${[...launchSpec.baseArgs, '--urls', target.baseUrl].join(' ')}`);
    console.log(`  Run Stdio: ${launchSpec.command} ${[...launchSpec.baseArgs, '--stdio', '--endpoint', target.baseUrl].join(' ')}`);

    results.push({
      label,
      publishDir: target.publishDir,
      artifactPath: launchSpec.artifactPath,
      dryRun: false
    });
  }

  return results;
}

function printHelp() {
  console.log(`Usage: node scripts/publish-products.mjs [options]

Options:
  --product <excel|word|pdf|ppt|all>   Product(s) to publish (default: all)
  --configuration <Release|Debug>      Build configuration (default: Release)
  --runtime <rid>                      Target RID (default: current platform, e.g. win-x64 / linux-x64)
  --output-dir <path>                  Override output directory (single product only)
  --project <path>                     Override .csproj path (single product only)
  --self-contained                     Publish self-contained binary (default: false)
  --dry-run                            Print planned publish commands without executing
  --help                               Show this help message
`);
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const { flags } = parseCliArgs(process.argv.slice(2));
    if (flags.help) {
      printHelp();
    } else {
      const results = publishProducts({
        product: typeof flags.product === 'string' ? flags.product : 'all',
        configuration: typeof flags.configuration === 'string' ? flags.configuration : 'Release',
        runtime: typeof flags.runtime === 'string' ? flags.runtime : undefined,
        outputDir: typeof flags['output-dir'] === 'string' ? flags['output-dir'] : undefined,
        project: typeof flags.project === 'string' ? flags.project : undefined,
        selfContained: Boolean(flags['self-contained']),
        dryRun: Boolean(flags['dry-run'])
      });
      console.log(`\nPublished ${results.length} target(s) successfully.`);
    }
  } catch (err) {
    console.error('\nPUBLISH FAILED:', err?.message || err);
    process.exitCode = 1;
  }
}
