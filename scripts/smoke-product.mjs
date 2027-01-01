import { spawn, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import readline from 'node:readline';
import { pathToFileURL } from 'node:url';
import {
  REPO_ROOT,
  parseCliArgs,
  resolveProductTarget,
  resolvePublishedLaunchSpec,
  resolveSelectedProducts
} from './products.config.mjs';

const DOTNET_EXE = process.env.DOTNET_EXE || 'dotnet';
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function assert(condition, message) {
  if (!condition) {
    throw new Error(`ASSERTION FAILED: ${message}`);
  }
}

async function stopProcess(proc) {
  if (!proc || proc.exitCode !== null) return;
  try {
    proc.kill('SIGTERM');
  } catch {}
  await new Promise((resolve) => {
    if (proc.exitCode !== null) return resolve();
    const timer = setTimeout(resolve, 2500);
    proc.once('exit', () => {
      clearTimeout(timer);
      resolve();
    });
  });
  if (proc.exitCode === null) {
    try {
      proc.kill('SIGKILL');
    } catch {}
    if (process.platform === 'win32' && proc.pid) {
      try {
        spawnSync('taskkill', ['/PID', String(proc.pid), '/T', '/F'], {
          windowsHide: true,
          stdio: 'ignore'
        });
      } catch {}
    }
  }
  proc.stdout?.destroy();
  proc.stderr?.destroy();
  proc.unref?.();
}

async function waitForHealth(baseUrl, stderrChunks, timeoutMs = 25000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    for (const probePath of ['/health', '/api/health', '/api/git/graph?workspaceId=smoke&documentId=smoke']) {
      try {
        const res = await fetch(`${baseUrl}${probePath}`);
        await res.body?.cancel();
        if (res.ok) return probePath;
      } catch {}
    }
    await sleep(250);
  }
  throw new Error(`Host at ${baseUrl} did not become ready within ${timeoutMs}ms.\n${stderrChunks.join('')}`);
}

async function postMcpJsonRpc(mcpUrl, method, params = {}, sessionId = null, protocolVersion = '2025-11-25') {
  const headers = {
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
    'Mcp-Method': method,
    'Mcp-Protocol-Version': protocolVersion
  };
  if (sessionId) headers['Mcp-Session-Id'] = sessionId;

  const response = await fetch(mcpUrl, {
    method: 'POST',
    headers,
    body: JSON.stringify({ jsonrpc: '2.0', id: Date.now(), method, params })
  });
  const text = await response.text();
  if (!response.ok) {
    throw new Error(`MCP ${method} on ${mcpUrl} returned HTTP ${response.status}: ${text}`);
  }
  const jsonText = text.includes('data:')
    ? text
        .split(/\r?\n/)
        .find((line) => line.startsWith('data:'))
        ?.slice(5)
        .trim() ?? '{}'
    : text.trim();
  return {
    response,
    body: jsonText ? JSON.parse(jsonText) : {}
  };
}

async function verifyStdioProxy(launchSpec, baseUrl, target, env) {
  const stdioProc = spawn(
    launchSpec.command,
    [...launchSpec.baseArgs, '--stdio', '--endpoint', baseUrl],
    {
      cwd: launchSpec.cwd,
      env,
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true
    }
  );

  const stderrLogs = [];
  stdioProc.stderr.on('data', (chunk) => stderrLogs.push(chunk.toString().trim()));

  const rl = readline.createInterface({ input: stdioProc.stdout });
  const pending = new Map();
  rl.on('line', (line) => {
    try {
      const msg = JSON.parse(line);
      if (msg.id !== undefined && pending.has(msg.id)) {
        const resolve = pending.get(msg.id);
        pending.delete(msg.id);
        resolve(msg);
      }
    } catch {}
  });

  const sendRpc = (id, method, params = {}) =>
    new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        pending.delete(id);
        reject(new Error(`Timeout waiting for stdio RPC id=${id} method=${method}. stderr=${stderrLogs.join(' | ')}`));
      }, 12000);
      pending.set(id, (msg) => {
        clearTimeout(timer);
        resolve(msg);
      });
      stdioProc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });

  try {
    const ping = await sendRpc(1, 'ping');
    assert(!ping.error && ping.result !== undefined, `stdio ping failed: ${JSON.stringify(ping)}`);

    const protocolMeta = {
      _meta: {
        'io.modelcontextprotocol/protocolVersion': '2026-07-28',
        'io.modelcontextprotocol/clientCapabilities': {}
      }
    };
    const discover = await sendRpc(2, 'server/discover', protocolMeta);
    const serverInfo = discover.result?._meta?.['io.modelcontextprotocol/serverInfo'];
    assert(
      discover.result?.supportedVersions?.includes('2026-07-28') && serverInfo?.name,
      `stdio server/discover failed: ${JSON.stringify(discover)}`
    );

    const listed = await sendRpc(3, 'tools/list', protocolMeta);
    const tools = listed.result?.tools;
    assert(
      Array.isArray(tools) && tools.length >= target.product.minToolCount,
      `stdio tools/list returned ${tools?.length ?? 0} tools (expected >= ${target.product.minToolCount})`
    );
    return { serverName: serverInfo.name, toolCount: tools.length };
  } finally {
    rl.close();
    await stopProcess(stdioProc);
  }
}

function resolveLaunchSpec(target, options) {
  if (options.published) {
    const spec = resolvePublishedLaunchSpec(target, DOTNET_EXE);
    if (!spec) {
      throw new Error(
        `Published artifact not found for ${target.product.name} in ${target.publishDir}. Run 'node scripts/publish-products.mjs --product ${target.product.kind}' first.`
      );
    }
    return { ...spec, mode: 'published' };
  }

  if (!target.projectPath) {
    throw new Error(`No csproj found for ${target.product.name} (and fallback Studio.Host.csproj missing).`);
  }

  if (target.builtDllPath && fs.existsSync(target.builtDllPath) && !options.forceBuild) {
    return {
      command: DOTNET_EXE,
      baseArgs: [target.builtDllPath],
      cwd: target.projectDir,
      artifactPath: target.builtDllPath,
      mode: 'built-dll'
    };
  }

  return {
    command: DOTNET_EXE,
    baseArgs: ['run', '--no-launch-profile', '--project', target.projectPath, '--'],
    cwd: REPO_ROOT,
    artifactPath: target.projectPath,
    mode: 'dotnet-run'
  };
}

export async function smokeProduct(productDef, options = {}) {
  const target = resolveProductTarget(productDef, {
    port: options.port,
    project: options.project,
    publishDir: options.publishDir,
    configuration: options.configuration || 'Debug'
  });

  const architectureMode = target.isStandaloneHost ? 'standalone-product' : 'legacy-studio-host-compat';

  if (options.dryRun) {
    console.log(
      `[DRY-RUN] ${productDef.name} (${productDef.displayNameZh}) | mode=${architectureMode} | port=${target.port} | mcp=${target.mcpUrl} | project=${target.projectPath ?? 'N/A'} | publishDir=${target.publishDir}`
    );
    return {
      product: productDef.kind,
      name: productDef.name,
      mode: architectureMode,
      dryRun: true,
      passed: true
    };
  }

  const launchSpec = resolveLaunchSpec(target, options);

  if (options.published) {
    const skillsDir = path.join(target.publishDir, 'skills', 'builtin');
    assert(fs.existsSync(skillsDir), `Published package missing skills/builtin directory: ${skillsDir}`);
    const wwwrootDir = path.join(target.publishDir, 'wwwroot');
    assert(fs.existsSync(wwwrootDir), `Published package missing wwwroot directory: ${wwwrootDir}`);
  }

  const tempDataDir = fs.mkdtempSync(path.join(os.tmpdir(), `oas-smoke-${productDef.kind}-`));
  const env = {
    ...process.env,
    Studio__DataDir: tempDataDir,
    ASPNETCORE_ENVIRONMENT: 'Production'
  };

  const hostArgs = [...launchSpec.baseArgs, '--urls', target.baseUrl];
  const hostProc = spawn(launchSpec.command, hostArgs, {
    cwd: launchSpec.cwd,
    env,
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true
  });

  const stderrChunks = [];
  hostProc.stderr.on('data', (chunk) => stderrChunks.push(chunk.toString()));

  try {
    console.log(
      `\n=== Smoke: ${productDef.name} (${productDef.displayNameZh}) [${architectureMode} / ${launchSpec.mode}] @ ${target.baseUrl} ===`
    );

    // 1. Health check
    const healthPath = await waitForHealth(target.baseUrl, stderrChunks);
    console.log(`  [1/4] Health (${healthPath}) -> OK`);

    // 2. Workbench UI & security headers
    const uiRes = await fetch(`${target.baseUrl}/`);
    const uiHtml = await uiRes.text();
    assert(uiRes.ok, `GET / returned HTTP ${uiRes.status}`);
    assert(uiHtml.includes('<html') || uiHtml.includes('<!DOCTYPE html'), 'GET / did not return HTML document');
    assert(
      uiRes.headers.get('x-content-type-options') === 'nosniff',
      `Missing X-Content-Type-Options: nosniff header`
    );
    assert(uiRes.headers.get('x-frame-options') === 'DENY', `Missing X-Frame-Options: DENY header`);
    console.log(`  [2/4] UI root & CSP/security headers -> OK`);

    // 3. Dedicated /mcp/{kind} Streamable HTTP check + tool isolation
    const init = await postMcpJsonRpc(target.mcpUrl, 'initialize', {
      protocolVersion: '2025-11-25',
      capabilities: {},
      clientInfo: { name: `smoke-${productDef.kind}`, version: '2.1.0' }
    });
    const sessionId = init.response.headers.get('mcp-session-id');
    const listed = await postMcpJsonRpc(target.mcpUrl, 'tools/list', {}, sessionId, '2025-11-25');
    const tools = listed.body?.result?.tools ?? [];
    const toolNames = tools.map((t) => t.name);

    assert(
      tools.length >= productDef.minToolCount,
      `${productDef.mcpPath} returned ${tools.length} tools, expected >= ${productDef.minToolCount}`
    );
    for (const required of productDef.requiredTools) {
      assert(
        toolNames.includes(required),
        `${productDef.mcpPath} missing required tool '${required}'. Available: ${toolNames.join(', ')}`
      );
    }
    for (const forbiddenPrefix of productDef.forbiddenPrefixes) {
      const leaked = toolNames.filter((n) => n.startsWith(forbiddenPrefix));
      assert(
        leaked.length === 0,
        `${productDef.mcpPath} leaked cross-product tools: ${leaked.join(', ')}`
      );
    }
    console.log(`  [3/4] HTTP MCP ${productDef.mcpPath} -> OK (${tools.length} isolated tools)`);

    // 4. --stdio proxy check (unless skipped)
    let stdioSummary = 'skipped';
    if (!options.skipStdio) {
      const stdioResult = await verifyStdioProxy(launchSpec, target.baseUrl, target, env);
      stdioSummary = `${stdioResult.toolCount} tools via ${stdioResult.serverName}`;
      console.log(`  [4/4] Stdio MCP proxy -> OK (${stdioSummary})`);
    } else {
      console.log(`  [4/4] Stdio MCP proxy -> SKIPPED (--skip-stdio)`);
    }

    return {
      product: productDef.kind,
      name: productDef.name,
      mode: architectureMode,
      port: target.port,
      httpToolCount: tools.length,
      stdio: stdioSummary,
      passed: true
    };
  } finally {
    await stopProcess(hostProc);
    try {
      fs.rmSync(tempDataDir, { recursive: true, force: true });
    } catch {}
  }
}

function printHelp() {
  console.log(`Usage: node scripts/smoke-product.mjs [options]

Options:
  --product <excel|word|pdf|ppt|all>   Target product(s) to smoke test (default: all)
  --port <number>                      Override port (only when testing a single product)
  --project <path>                     Override .csproj path (only when testing a single product)
  --publish-dir <path>                 Override publish directory when using --published
  --published                          Smoke test published binaries under publish/<Product>/
  --skip-stdio                         Skip --stdio MCP proxy check
  --dry-run                            Print resolved targets and exit without starting processes
  --help                               Show this help message
`);
}

async function main() {
  const { flags } = parseCliArgs(process.argv.slice(2));
  if (flags.help) {
    printHelp();
    return;
  }

  const selected = resolveSelectedProducts(flags.product || 'all');
  if (selected.length > 1 && (flags.port || flags.project)) {
    throw new Error('--port and --project overrides can only be used with a single --product.');
  }

  const results = [];
  for (const product of selected) {
    const result = await smokeProduct(product, {
      port: flags.port ? Number(flags.port) : undefined,
      project: typeof flags.project === 'string' ? flags.project : undefined,
      publishDir: typeof flags['publish-dir'] === 'string' ? flags['publish-dir'] : undefined,
      published: Boolean(flags.published),
      skipStdio: Boolean(flags['skip-stdio']),
      dryRun: Boolean(flags['dry-run'])
    });
    results.push(result);
  }

  console.log(`\nSUMMARY: ${results.length}/${results.length} product smoke checks passed.`);
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  main().catch((err) => {
    console.error('\nPRODUCT SMOKE FAILED:', err?.message || err);
    process.exitCode = 1;
  });
}
