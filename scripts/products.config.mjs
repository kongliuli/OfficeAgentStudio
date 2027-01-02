import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const REPO_ROOT = path.resolve(__dirname, '..');

export const STUDIO_METADATA = Object.freeze({
  version: '2.1.0',
  totalMcpTools: 56,
  totalSkills: 15,
  builtinSkills: 9,
  communitySkills: 6,
  xunitTestCount: 106,
  mcpProtocolVersion: '2025-11-25',
  stdioProtocolVersion: '2026-07-28'
});

export const PRODUCTS = Object.freeze([
  Object.freeze({
    name: 'ExcelAgent',
    kind: 'excel',
    defaultPort: 5181,
    mcpPath: '/mcp/excel',
    fallbackRoute: '/?app=excel',
    viewRoute: '/excel',
    expectedToolCount: 19,
    requiredTools: [
      'excel_inspect_workbook',
      'excel_apply_edits',
      'excel_write_table',
      'excel_transform_range',
      'excel_analyze_cross_sheet_refs',
      'excel_debug_formula',
      'excel_create_pivot_summary',
      'skill_list',
      'skill_load'
    ],
    forbiddenTools: ['word_propose_edit', 'pdf_read_pages', 'ppt_create_slide'],
    staticAssets: [
      '/web-core/index.js',
      '/web-core/styles/tokens.css',
      '/web-core/styles/shell.css',
      '/excel-app.js',
      '/excel-visual-effects.js',
      '/univer-bridge.js',
      '/styles/excel-workbench.css',
      '/vendor/univer-sheets-bundle.mjs',
      '/vendor/univer-sheets-core.css'
    ],
    forbiddenAssets: [
      '/vendor/embedpdf/pdfium.wasm',
      '/vendor/embedpdf/pdfium.browser.mjs',
      '/adapters/word-viewer.js',
      '/adapters/pdf-viewer.js',
      '/adapters/ppt-viewer.js',
      '/word.html',
      '/pdf.html',
      '/ppt.html',
      '/app.js',
      '/styles/studio.css'
    ]
  }),
  Object.freeze({
    name: 'WordAgent',
    kind: 'word',
    defaultPort: 5182,
    mcpPath: '/mcp/word',
    fallbackRoute: '/?app=word',
    viewRoute: '/word',
    expectedToolCount: 17,
    requiredTools: [
      'word_inspect_outline',
      'word_propose_edit',
      'word_format_blocks',
      'word_manage_table',
      'word_manage_sections',
      'word_insert_media',
      'skill_list',
      'skill_load'
    ],
    forbiddenTools: ['excel_apply_edits', 'pdf_read_pages', 'ppt_create_slide'],
    staticAssets: [
      '/web-core/index.js',
      '/web-core/styles/tokens.css',
      '/web-core/styles/shell.css',
      '/word-app.js',
      '/i18n.js',
      '/styles/word-deep.css',
      '/styles/word-workbench.css',
      '/adapters/word-viewer.js'
    ],
    forbiddenAssets: [
      '/vendor/univer-sheets-bundle.mjs',
      '/vendor/embedpdf/pdfium.wasm',
      '/univer-bridge.js',
      '/adapters/pdf-viewer.js',
      '/adapters/ppt-viewer.js',
      '/excel.html',
      '/pdf.html',
      '/ppt.html',
      '/app.js',
      '/styles/studio.css'
    ]
  }),
  Object.freeze({
    name: 'PdfAgent',
    kind: 'pdf',
    defaultPort: 5183,
    mcpPath: '/mcp/pdf',
    fallbackRoute: '/?app=pdf',
    viewRoute: '/pdf',
    expectedToolCount: 19,
    requiredTools: [
      'pdf_inspect_structure',
      'pdf_read_pages',
      'pdf_export_baked',
      'pdf_manage_pages',
      'pdf_inspect_forms',
      'pdf_compare_documents',
      'pdf_analyze_layout_and_vision',
      'pdf_batch_fill_forms',
      'skill_list',
      'skill_load'
    ],
    forbiddenTools: ['excel_apply_edits', 'word_propose_edit', 'ppt_create_slide'],
    staticAssets: [
      '/web-core/index.js',
      '/web-core/styles/tokens.css',
      '/web-core/styles/shell.css',
      '/pdf-app.js',
      '/i18n.js',
      '/styles/pdf-deep.css',
      '/adapters/pdf-viewer.js',
      '/vendor/embedpdf/pdfium.wasm'
    ],
    forbiddenAssets: [
      '/vendor/univer-sheets-bundle.mjs',
      '/univer-bridge.js',
      '/adapters/word-viewer.js',
      '/adapters/ppt-viewer.js',
      '/excel.html',
      '/word.html',
      '/ppt.html',
      '/app.js',
      '/styles/studio.css'
    ]
  }),
  Object.freeze({
    name: 'PptAgent',
    kind: 'ppt',
    defaultPort: 5184,
    mcpPath: '/mcp/ppt',
    fallbackRoute: '/?app=ppt',
    viewRoute: '/ppt',
    expectedToolCount: 19,
    requiredTools: [
      'ppt_inspect_deck',
      'ppt_create_slide',
      'ppt_manage_shapes',
      'ppt_manage_media',
      'ppt_manage_tables_and_charts',
      'ppt_manage_theme',
      'ppt_generate_deck_from_outline',
      'skill_list',
      'skill_load'
    ],
    forbiddenTools: ['excel_apply_edits', 'word_propose_edit', 'pdf_read_pages'],
    staticAssets: [
      '/web-core/index.js',
      '/web-core/styles/tokens.css',
      '/web-core/styles/shell.css',
      '/ppt-app.js',
      '/i18n.js',
      '/styles/ppt-deep.css',
      '/adapters/ppt-viewer.js'
    ],
    forbiddenAssets: [
      '/vendor/univer-sheets-bundle.mjs',
      '/vendor/embedpdf/pdfium.wasm',
      '/univer-bridge.js',
      '/adapters/word-viewer.js',
      '/adapters/pdf-viewer.js',
      '/excel.html',
      '/word.html',
      '/pdf.html',
      '/app.js',
      '/styles/studio.css'
    ]
  })
]);

export const UNIFIED_FALLBACK_HOST = Object.freeze({
  name: 'Studio.Host',
  assemblyName: 'Studio.Host',
  defaultPort: 5180,
  projectRelPath: path.join('src', 'Studio.Host', 'Studio.Host.csproj'),
  mcpPath: '/mcp',
  expectedToolCount: STUDIO_METADATA.totalMcpTools
});

export function getDotnetExe() {
  return process.env.DOTNET_EXE || 'dotnet';
}

export function getDefaultRuntimeId() {
  const arch = process.arch === 'arm64' ? 'arm64' : 'x64';
  if (process.platform === 'win32') return `win-${arch}`;
  if (process.platform === 'darwin') return `osx-${arch}`;
  return `linux-${arch}`;
}

/**
 * Auto-discovers standalone product hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent)
 * under src/ when present; falls back gracefully to Studio.Host while Loops 1-5 are landing.
 */
export function discoverProducts(repoRoot = REPO_ROOT) {
  const resolved = PRODUCTS.map((product) => {
    const candidates = [
      {
        projectPath: path.join(repoRoot, 'src', 'Products', product.name, `${product.name}.csproj`),
        assemblyName: product.name
      },
      {
        projectPath: path.join(repoRoot, 'src', product.name, `${product.name}.csproj`),
        assemblyName: product.name
      },
      {
        projectPath: path.join(repoRoot, 'src', `Studio.${product.name}`, `Studio.${product.name}.csproj`),
        assemblyName: `Studio.${product.name}`
      }
    ];

    const standalone = candidates.find((c) => fs.existsSync(c.projectPath));
    if (standalone) {
      return {
        ...product,
        standalone: true,
        projectPath: standalone.projectPath,
        projectDir: path.dirname(standalone.projectPath),
        assemblyName: standalone.assemblyName,
        publishSubdir: product.name
      };
    }

    const fallbackProj = path.join(repoRoot, UNIFIED_FALLBACK_HOST.projectRelPath);
    return {
      ...product,
      standalone: false,
      projectPath: fallbackProj,
      projectDir: path.dirname(fallbackProj),
      assemblyName: UNIFIED_FALLBACK_HOST.assemblyName,
      publishSubdir: ''
    };
  });

  const standaloneCount = resolved.filter((p) => p.standalone).length;
  const mode = standaloneCount === PRODUCTS.length
    ? 'standalone'
    : standaloneCount > 0
      ? 'hybrid'
      : 'unified-fallback';

  return {
    mode,
    standaloneCount,
    products: resolved,
    unifiedHost: {
      ...UNIFIED_FALLBACK_HOST,
      projectPath: path.join(repoRoot, UNIFIED_FALLBACK_HOST.projectRelPath),
      projectDir: path.join(repoRoot, 'src', 'Studio.Host')
    }
  };
}

/**
 * Resolves the cross-platform command + args to launch a built or published .NET host.
 */
export function resolveHostLaunch(outputDir, assemblyName, extraArgs = []) {
  const exeName = process.platform === 'win32' ? `${assemblyName}.exe` : assemblyName;
  const nativePath = path.join(outputDir, exeName);
  const dllPath = path.join(outputDir, `${assemblyName}.dll`);

  if (fs.existsSync(nativePath)) {
    return { command: nativePath, args: [...extraArgs], binaryPath: nativePath };
  }
  if (fs.existsSync(dllPath)) {
    return { command: getDotnetExe(), args: [dllPath, ...extraArgs], binaryPath: dllPath };
  }
  throw new Error(`Missing host executable/assembly in ${outputDir} (checked ${exeName} and ${assemblyName}.dll)`);
}

export async function terminateProcess(proc) {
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
}

export function findHeadlessBrowser() {
  const envBrowser = process.env.CHROME_EXE || process.env.BROWSER_EXE || process.env.EDGE_EXE;
  if (envBrowser && fs.existsSync(envBrowser)) return envBrowser;

  const candidates = process.platform === 'win32'
    ? [
        'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
        'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
        'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe'
      ]
    : process.platform === 'darwin'
      ? [
          '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
          '/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge'
        ]
      : [
          '/usr/bin/google-chrome',
          '/usr/bin/chromium',
          '/usr/bin/chromium-browser',
          '/usr/bin/microsoft-edge'
        ];

  for (const candidate of candidates) {
    if (fs.existsSync(candidate)) return candidate;
  }
  return null;
}

export function parseCliArgs(argv) {
  const flags = {};
  const positional = [];
  for (let i = 0; i < argv.length; i++) {
    const token = argv[i];
    if (token.startsWith('--')) {
      const key = token.slice(2);
      const next = argv[i + 1];
      if (next !== undefined && !next.startsWith('--')) {
        flags[key] = next;
        i++;
      } else {
        flags[key] = true;
      }
    } else {
      positional.push(token);
    }
  }
  return { flags, positional };
}
