import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import {
  REPO_ROOT,
  discoverProducts,
  getDefaultRuntimeId,
  getDotnetExe,
  parseCliArgs,
  resolveHostLaunch
} from './products.config.mjs';

const { flags } = parseCliArgs(process.argv.slice(2));
const configuration = String(flags.configuration || 'Release');
const runtime = String(flags.runtime || getDefaultRuntimeId());
const outputRoot = flags.output
  ? path.resolve(REPO_ROOT, String(flags.output))
  : path.join(REPO_ROOT, 'publish');
const requestedProduct = String(flags.product || 'all');

const discovery = discoverProducts(REPO_ROOT);
console.log(`[publish-products] topology=${discovery.mode} runtime=${runtime} configuration=${configuration}`);

function publishTarget({ name, projectPath, assemblyName, outputDir, requireCommunitySkills = false }) {
  fs.rmSync(outputDir, { recursive: true, force: true });
  fs.mkdirSync(outputDir, { recursive: true });

  console.log(`[publish-products] Publishing ${name} -> ${path.relative(REPO_ROOT, outputDir) || 'publish'}`);
  const result = spawnSync(
    getDotnetExe(),
    [
      'publish',
      projectPath,
      '-c',
      configuration,
      '-r',
      runtime,
      '--self-contained',
      'false',
      '-o',
      outputDir,
      '--nologo'
    ],
    {
      cwd: REPO_ROOT,
      stdio: 'inherit'
    }
  );

  if (result.status !== 0) {
    throw new Error(`dotnet publish failed for ${name} (exit code ${result.status ?? 'unknown'})`);
  }

  const launch = resolveHostLaunch(outputDir, assemblyName);
  const builtinSkillsDir = path.join(outputDir, 'skills', 'builtin');
  const communitySkillsDir = path.join(outputDir, 'skills', 'community');
  const wwwrootDir = path.join(outputDir, 'wwwroot');

  if (!fs.existsSync(builtinSkillsDir)) {
    throw new Error(`Missing published builtin skills directory: ${builtinSkillsDir}`);
  }
  if (requireCommunitySkills && !fs.existsSync(communitySkillsDir)) {
    throw new Error(`Missing published community skills directory: ${communitySkillsDir}`);
  }
  if (!fs.existsSync(wwwrootDir)) {
    throw new Error(`Missing published wwwroot directory: ${wwwrootDir}`);
  }

  console.log(`[publish-products] OK -> ${launch.binaryPath}`);
}

const targets = [];

if (discovery.mode === 'unified-fallback') {
  targets.push({
    name: discovery.unifiedHost.name,
    projectPath: discovery.unifiedHost.projectPath,
    assemblyName: discovery.unifiedHost.assemblyName,
    outputDir: outputRoot,
    requireCommunitySkills: true
  });
} else {
  const selected = requestedProduct.toLowerCase() === 'all'
    ? discovery.products
    : discovery.products.filter(
        (p) => p.name.toLowerCase() === requestedProduct.toLowerCase() || p.kind === requestedProduct.toLowerCase()
      );

  if (selected.length === 0) {
    throw new Error(`Unknown product '${requestedProduct}'. Expected all | ExcelAgent | WordAgent | PdfAgent | PptAgent.`);
  }

  const seenUnified = new Set();
  for (const product of selected) {
    if (product.standalone) {
      targets.push({
        name: product.name,
        projectPath: product.projectPath,
        assemblyName: product.assemblyName,
        outputDir: path.join(outputRoot, product.publishSubdir),
        requireCommunitySkills: false
      });
    } else if (!seenUnified.has(product.projectPath)) {
      seenUnified.add(product.projectPath);
      targets.push({
        name: discovery.unifiedHost.name,
        projectPath: discovery.unifiedHost.projectPath,
        assemblyName: discovery.unifiedHost.assemblyName,
        outputDir: outputRoot,
        requireCommunitySkills: true
      });
    }
  }
}

for (const target of targets) {
  publishTarget(target);
}

console.log(`[publish-products] Completed ${targets.length} publish target(s).`);
