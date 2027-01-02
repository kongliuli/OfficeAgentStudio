import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import readline from 'node:readline';
import {
  REPO_ROOT,
  STUDIO_METADATA,
  discoverProducts,
  parseCliArgs,
  resolveHostLaunch,
  terminateProcess
} from './products.config.mjs';

const { flags } = parseCliArgs(process.argv.slice(2));
const requestedProduct = String(flags.product || 'all');
const fromBuild = Boolean(flags['from-build']);
const skipStdio = Boolean(flags['skip-stdio']);
const publishRoot = flags.publishDir
  ? path.resolve(REPO_ROOT, String(flags.publishDir))
  : path.join(REPO_ROOT, 'publish');

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function assert(condition, message) {
  if (!condition) {
    throw new Error(`ASSERTION FAILED: ${message}`);
  }
}

async function waitHostReady(baseUrl, stderrBuf, timeoutMs = 20000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`${baseUrl}/api/git/graph?workspaceId=smoke&documentId=smoke`);
      await res.body?.cancel();
      if (res.ok) return;
    } catch {}
    await sleep(250);
  }
  throw new Error(`Host at ${baseUrl} did not become ready. stderr:\n${stderrBuf.join('')}`);
}

async function postMcp(url, method, params, sessionId, protocolVersion = STUDIO_METADATA.mcpProtocolVersion) {
  const headers = {
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
    'Mcp-Method': method,
    'Mcp-Protocol-Version': protocolVersion
  };
  if (sessionId) headers['Mcp-Session-Id'] = sessionId;

  const response = await fetch(url, {
    method: 'POST',
    headers,
    body: JSON.stringify({ jsonrpc: '2.0', id: Date.now(), method, params })
  });
  const text = await response.text();
  if (!response.ok) {
    throw new Error(`MCP ${method} ${url} HTTP ${response.status}: ${text}`);
  }
  const jsonText = text.includes('data:')
    ? text.split(/\r?\n/).find((line) => line.startsWith('data:'))?.slice(5).trim() ?? '{}'
    : text;
  return { response, body: jsonText ? JSON.parse(jsonText) : {} };
}

async function verifyMcpEndpoint(baseUrl, mcpPath, expectedCount, requiredTools = [], forbiddenTools = []) {
  const endpointUrl = `${baseUrl}${mcpPath}`;
  const init = await postMcp(endpointUrl, 'initialize', {
    protocolVersion: STUDIO_METADATA.mcpProtocolVersion,
    capabilities: {},
    clientInfo: { name: 'product-smoke', version: STUDIO_METADATA.version }
  });

  const serverVersion = init.body?.result?.serverInfo?.version;
  assert(
    serverVersion === STUDIO_METADATA.version,
    `${mcpPath} expected serverInfo.version=${STUDIO_METADATA.version}, got ${serverVersion}`
  );

  const sessionId = init.response.headers.get('mcp-session-id');
  const listed = await postMcp(endpointUrl, 'tools/list', {}, sessionId);
  const tools = listed.body?.result?.tools ?? [];
  const names = new Set(tools.map((t) => t.name));

  assert(
    tools.length === expectedCount,
    `${mcpPath} expected ${expectedCount} tools, got ${tools.length}`
  );

  for (const required of requiredTools) {
    assert(names.has(required), `${mcpPath} missing required tool '${required}'`);
  }
  for (const forbidden of forbiddenTools) {
    assert(!names.has(forbidden), `${mcpPath} leaked cross-product tool '${forbidden}'`);
  }

  return tools.length;
}

async function verifyWebUiAndCsp(baseUrl, product, launchDir = null) {
  const routes = product.standalone ? ['/', product.viewRoute] : [product.fallbackRoute];
  for (const route of routes) {
    const res = await fetch(`${baseUrl}${route}`);
    const html = await res.text();
    assert(res.ok, `${product.name} WebUI ${route} returned HTTP ${res.status}`);

    // Security headers
    assert(res.headers.get('x-frame-options') === 'DENY', `${product.name} ${route} missing X-Frame-Options: DENY`);
    assert(res.headers.get('x-content-type-options') === 'nosniff', `${product.name} ${route} missing X-Content-Type-Options: nosniff`);
    assert(res.headers.get('referrer-policy') === 'no-referrer', `${product.name} ${route} missing Referrer-Policy: no-referrer`);

    // Strict CSP meta tag, zero inline event handlers, and zero inline style="..." attributes
    assert(
      html.includes('Content-Security-Policy') && html.includes("script-src 'self'"),
      `${product.name} ${route} HTML missing strict Content-Security-Policy meta tag`
    );
    const inlineHandlerMatch = /\son(?:click|error|load|change|submit|input)\s*=/i.exec(html);
    assert(!inlineHandlerMatch, `${product.name} ${route} HTML contains forbidden inline event handler: ${inlineHandlerMatch?.[0]}`);

    if (product.standalone) {
      const inlineStyleMatch = /\sstyle\s*=\s*["']/i.exec(html);
      assert(!inlineStyleMatch, `${product.name} ${route} HTML contains forbidden inline style attribute: ${inlineStyleMatch?.[0]}`);
      const expectedScript = `./${product.kind}-app.js`;
      assert(
        html.includes(expectedScript),
        `${product.name} ${route} HTML did not load dedicated standalone entrypoint '${expectedScript}'`
      );
    }
  }

  // Required isolated static assets
  for (const asset of product.staticAssets) {
    const assetRes = await fetch(`${baseUrl}${asset}`);
    await assetRes.body?.cancel();
    assert(assetRes.ok, `${product.name} static asset ${asset} returned HTTP ${assetRes.status}`);
  }

  // Forbidden cross-product static assets (must return 404 & not exist in wwwroot on disk)
  if (product.standalone && Array.isArray(product.forbiddenAssets)) {
    for (const forbidden of product.forbiddenAssets) {
      const fRes = await fetch(`${baseUrl}${forbidden}`);
      await fRes.body?.cancel();
      assert(fRes.status === 404, `${product.name} leaked forbidden asset ${forbidden} (HTTP ${fRes.status})`);

      if (launchDir) {
        const diskPath = path.join(launchDir, 'wwwroot', forbidden.replace(/^\/+/, ''));
        assert(!fs.existsSync(diskPath), `${product.name} leaked forbidden asset on disk: ${diskPath}`);
      }
    }
  }
}

async function verifySkillsApi(baseUrl, label, { standalone = false, kind = null } = {}) {
  const res = await fetch(`${baseUrl}/api/skills`);
  assert(res.ok, `${label} /api/skills returned HTTP ${res.status}`);
  const data = await res.json();
  const skills = Array.isArray(data) ? data : data.skills ?? [];
  if (standalone) {
    assert(skills.length >= 1, `${label} expected >=1 isolated skill, got ${skills.length}`);
    for (const skill of skills) {
      const name = skill?.metadata?.name ?? skill?.name ?? '';
      if (kind && name) {
        assert(
          name.toLowerCase().includes(kind) || (Array.isArray(skill?.metadata?.appAffinity) && skill.metadata.appAffinity.includes(kind)),
          `${label} returned unexpected skill '${name}' for product '${kind}'`
        );
      }
    }
  } else {
    assert(
      skills.length === STUDIO_METADATA.totalSkills,
      `${label} expected ${STUDIO_METADATA.totalSkills} skills, got ${skills.length}`
    );
  }
  return skills.length;
}

async function verifyStdio(launchDir, assemblyName, baseUrl, expectedToolCount) {
  const launch = resolveHostLaunch(launchDir, assemblyName, ['--stdio', '--endpoint', baseUrl]);
  const proc = spawn(launch.command, launch.args, {
    cwd: launchDir,
    stdio: ['pipe', 'pipe', 'pipe'],
    windowsHide: true
  });

  const stderrLogs = [];
  proc.stderr.on('data', (chunk) => stderrLogs.push(chunk.toString()));

  const rl = readline.createInterface({ input: proc.stdout });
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

  const sendRpc = (id, method, params = {}) => new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      pending.delete(id);
      reject(new Error(`Stdio RPC timeout id=${id} method=${method}. stderr: ${stderrLogs.join('')}`));
    }, 10000);
    pending.set(id, (msg) => {
      clearTimeout(timer);
      resolve(msg);
    });
    proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });

  try {
    const r1 = await sendRpc(1, 'ping');
    assert(!r1.error && r1.result !== undefined, `stdio ping failed: ${JSON.stringify(r1)}`);

    const protocolMeta = {
      _meta: {
        'io.modelcontextprotocol/protocolVersion': STUDIO_METADATA.stdioProtocolVersion,
        'io.modelcontextprotocol/clientCapabilities': {}
      }
    };

    const r2 = await sendRpc(2, 'server/discover', protocolMeta);
    const serverInfo = r2.result?._meta?.['io.modelcontextprotocol/serverInfo'];
    assert(
      serverInfo?.version === STUDIO_METADATA.version,
      `stdio server/discover expected version ${STUDIO_METADATA.version}, got ${serverInfo?.version}`
    );

    const r3 = await sendRpc(3, 'tools/list', protocolMeta);
    const count = r3.result?.tools?.length ?? 0;
    assert(
      count === expectedToolCount,
      `stdio tools/list expected ${expectedToolCount} tools, got ${count}`
    );
    return count;
  } finally {
    rl.close();
    await terminateProcess(proc);
  }
}

function resolveLaunchDir(product, discovery) {
  if (fromBuild) {
    return path.join(product.projectDir, 'bin', 'Debug', 'net10.0');
  }
  return product.standalone
    ? path.join(publishRoot, product.publishSubdir)
    : publishRoot;
}

async function runWithHost({ label, launchDir, workingDir, assemblyName, port }, fn) {
  const baseUrl = `http://127.0.0.1:${port}`;
  const tempDataDir = fs.mkdtempSync(path.join(os.tmpdir(), `oas-smoke-${label.toLowerCase()}-`));
  const launch = resolveHostLaunch(launchDir, assemblyName, ['--urls', baseUrl]);
  const stderr = [];
  const host = spawn(launch.command, launch.args, {
    cwd: workingDir || launchDir,
    env: { ...process.env, Studio__DataDir: tempDataDir },
    stdio: ['ignore', 'ignore', 'pipe'],
    windowsHide: true
  });
  host.stderr.on('data', (chunk) => stderr.push(chunk.toString()));

  try {
    await waitHostReady(baseUrl, stderr);
    return await fn(baseUrl);
  } finally {
    await terminateProcess(host);
    host.stderr?.destroy();
    host.unref();
    try {
      fs.rmSync(tempDataDir, { recursive: true, force: true });
    } catch {}
  }
}

const discovery = discoverProducts(REPO_ROOT);
const selected = requestedProduct.toLowerCase() === 'all'
  ? discovery.products
  : discovery.products.filter(
      (p) => p.name.toLowerCase() === requestedProduct.toLowerCase() || p.kind === requestedProduct.toLowerCase()
    );

if (selected.length === 0) {
  throw new Error(`Unknown product '${requestedProduct}'. Expected all | ExcelAgent | WordAgent | PdfAgent | PptAgent.`);
}

console.log(`[smoke-product] topology=${discovery.mode} source=${fromBuild ? 'build' : 'publish'} products=${selected.map((p) => p.name).join(',')}`);

if (discovery.mode === 'unified-fallback') {
  const launchDir = resolveLaunchDir(selected[0], discovery);
  const workingDir = fromBuild ? discovery.unifiedHost.projectDir : launchDir;
  const port = flags.port ? Number(flags.port) : (selected.length === 1 ? selected[0].defaultPort : discovery.unifiedHost.defaultPort);

  await runWithHost(
    { label: 'Studio.Host', launchDir, workingDir, assemblyName: discovery.unifiedHost.assemblyName, port },
    async (baseUrl) => {
      console.log(`[smoke-product] Studio.Host ready at ${baseUrl}`);

      for (const product of selected) {
        await verifyWebUiAndCsp(baseUrl, product);
        const count = await verifyMcpEndpoint(
          baseUrl,
          product.mcpPath,
          product.expectedToolCount,
          product.requiredTools,
          product.forbiddenTools
        );
        console.log(`  [PASS] ${product.name} (fallback via ${product.fallbackRoute}, ${product.mcpPath}=${count} tools, CSP+assets OK)`);
      }

      const totalCount = await verifyMcpEndpoint(baseUrl, '/mcp', STUDIO_METADATA.totalMcpTools);
      const skillCount = await verifySkillsApi(baseUrl, 'Studio.Host');
      console.log(`  [PASS] Unified /mcp=${totalCount} tools, /api/skills=${skillCount} skills`);

      if (!skipStdio) {
        const stdioCount = await verifyStdio(launchDir, discovery.unifiedHost.assemblyName, baseUrl, STUDIO_METADATA.totalMcpTools);
        console.log(`  [PASS] --stdio proxy verified (v${STUDIO_METADATA.version}, ${stdioCount} tools)`);
      }
    }
  );
} else {
  for (const product of selected) {
    const launchDir = resolveLaunchDir(product, discovery);
    const workingDir = fromBuild ? product.projectDir : launchDir;
    const port = flags.port ? Number(flags.port) : product.defaultPort;

    await runWithHost(
      { label: product.name, launchDir, workingDir, assemblyName: product.assemblyName, port },
      async (baseUrl) => {
        await verifyWebUiAndCsp(baseUrl, product, launchDir);
        const count = await verifyMcpEndpoint(
          baseUrl,
          product.mcpPath,
          product.expectedToolCount,
          product.requiredTools,
          product.forbiddenTools
        );
        const skillCount = await verifySkillsApi(baseUrl, product.name, { standalone: true, kind: product.kind });
        if (!skipStdio) {
          await verifyStdio(launchDir, product.assemblyName, baseUrl, product.expectedToolCount);
        }
        console.log(`  [PASS] ${product.name} @ :${port} (${product.mcpPath}=${count} tools, skills=${skillCount}, CSP+assets+stdio OK)`);
      }
    );
  }
}

console.log('[smoke-product] ALL PRODUCT SMOKE CHECKS PASSED.');
