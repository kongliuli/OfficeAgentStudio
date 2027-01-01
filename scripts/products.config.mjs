import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const REPO_ROOT = path.resolve(__dirname, '..');

/**
 * 4 independent product definitions aligned with the OfficeAgentStudio split architecture:
 *   - Studio.Core (shared backend foundation) + Studio.Web.Core (shared zero-build frontend core)
 *   - 4 standalone product hosts: ExcelAgent, WordAgent, PdfAgent, PptAgent
 *
 * Each product supports auto-discovery of its standalone host project and falls back to
 * `src/Studio.Host/Studio.Host.csproj` when running on a pre-merge branch.
 */
export const PRODUCTS = Object.freeze({
  excel: Object.freeze({
    kind: 'excel',
    name: 'ExcelAgent',
    displayNameZh: '智办表格',
    displayNameEn: 'ExcelAgent',
    defaultPort: 5181,
    mcpPath: '/mcp/excel',
    minToolCount: 14,
    requiredTools: [
      'excel_inspect_workbook',
      'excel_read_range',
      'excel_apply_edits',
      'excel_write_table',
      'excel_transform_range',
      'skill_list',
      'skill_load'
    ],
    forbiddenPrefixes: ['word_', 'pdf_', 'ppt_'],
    candidateProjects: [
      'src/ExcelAgent/ExcelAgent.csproj',
      'src/Products/ExcelAgent/ExcelAgent.csproj',
      'src/Hosts/ExcelAgent/ExcelAgent.csproj',
      'src/Studio.Excel/Studio.Excel.csproj'
    ],
    candidateAssemblies: ['ExcelAgent', 'Studio.Excel'],
    legacyUiRoute: '/excel'
  }),
  word: Object.freeze({
    kind: 'word',
    name: 'WordAgent',
    displayNameZh: '智办文档',
    displayNameEn: 'WordAgent',
    defaultPort: 5182,
    mcpPath: '/mcp/word',
    minToolCount: 11,
    requiredTools: [
      'word_inspect_outline',
      'word_propose_edit',
      'word_manage_comments',
      'word_search_and_replace',
      'skill_list',
      'skill_load'
    ],
    forbiddenPrefixes: ['excel_', 'pdf_', 'ppt_'],
    candidateProjects: [
      'src/WordAgent/WordAgent.csproj',
      'src/Products/WordAgent/WordAgent.csproj',
      'src/Hosts/WordAgent/WordAgent.csproj',
      'src/Studio.Word/Studio.Word.csproj'
    ],
    candidateAssemblies: ['WordAgent', 'Studio.Word'],
    legacyUiRoute: '/word'
  }),
  pdf: Object.freeze({
    kind: 'pdf',
    name: 'PdfAgent',
    displayNameZh: '智办 PDF',
    displayNameEn: 'PdfAgent',
    defaultPort: 5183,
    mcpPath: '/mcp/pdf',
    minToolCount: 14,
    requiredTools: [
      'pdf_inspect_structure',
      'pdf_read_pages',
      'pdf_extract_tables',
      'pdf_export_baked',
      'pdf_manage_pages',
      'skill_list',
      'skill_load'
    ],
    forbiddenPrefixes: ['excel_', 'word_', 'ppt_'],
    candidateProjects: [
      'src/PdfAgent/PdfAgent.csproj',
      'src/Products/PdfAgent/PdfAgent.csproj',
      'src/Hosts/PdfAgent/PdfAgent.csproj',
      'src/Studio.Pdf/Studio.Pdf.csproj'
    ],
    candidateAssemblies: ['PdfAgent', 'Studio.Pdf'],
    legacyUiRoute: '/pdf'
  }),
  ppt: Object.freeze({
    kind: 'ppt',
    name: 'PptAgent',
    displayNameZh: '智办演示',
    displayNameEn: 'PptAgent',
    defaultPort: 5184,
    mcpPath: '/mcp/ppt',
    minToolCount: 15,
    requiredTools: [
      'ppt_inspect_deck',
      'ppt_create_slide',
      'ppt_manage_shapes',
      'ppt_manage_media',
      'ppt_manage_tables_and_charts',
      'skill_list',
      'skill_load'
    ],
    forbiddenPrefixes: ['excel_', 'word_', 'pdf_'],
    candidateProjects: [
      'src/PptAgent/PptAgent.csproj',
      'src/Products/PptAgent/PptAgent.csproj',
      'src/Hosts/PptAgent/PptAgent.csproj',
      'src/Studio.Ppt/Studio.Ppt.csproj'
    ],
    candidateAssemblies: ['PptAgent', 'Studio.Ppt'],
    legacyUiRoute: '/ppt'
  })
});

export const PRODUCT_KEYS = Object.freeze(Object.keys(PRODUCTS));
export const LEGACY_HOST_PROJECT = 'src/Studio.Host/Studio.Host.csproj';

export function normalizeProductKey(raw) {
  if (!raw) return null;
  const key = String(raw).trim().toLowerCase();
  if (key === 'all') return 'all';
  if (PRODUCTS[key]) return key;
  for (const [k, def] of Object.entries(PRODUCTS)) {
    if (def.name.toLowerCase() === key) return k;
  }
  return null;
}

export function resolveSelectedProducts(rawProduct = 'all') {
  const normalized = normalizeProductKey(rawProduct);
  if (!normalized) {
    throw new Error(
      `Unknown product '${rawProduct}'. Expected one of: all, ${PRODUCT_KEYS.join(', ')} (or ExcelAgent/WordAgent/PdfAgent/PptAgent).`
    );
  }
  return normalized === 'all' ? PRODUCT_KEYS.map((k) => PRODUCTS[k]) : [PRODUCTS[normalized]];
}

export function getDefaultRuntimeIdentifier() {
  const arch = process.arch === 'arm64' ? 'arm64' : 'x64';
  if (process.platform === 'win32') return `win-${arch}`;
  if (process.platform === 'darwin') return `osx-${arch}`;
  return `linux-${arch}`;
}

/**
 * Resolves the concrete csproj, assembly name, and standalone vs legacy Studio.Host mode
 * for a given product.
 */
export function resolveProductTarget(productDef, options = {}) {
  const root = options.root || REPO_ROOT;
  const envProjectKey = `OFFICE_AGENT_${productDef.kind.toUpperCase()}_PROJECT`;
  const envPortKey = `OFFICE_AGENT_${productDef.kind.toUpperCase()}_PORT`;

  const port = Number(options.port || process.env[envPortKey] || productDef.defaultPort);
  if (!Number.isInteger(port) || port < 1 || port > 65535) {
    throw new Error(`Invalid port for ${productDef.name}: ${port}`);
  }

  let projectPath = null;
  let isStandaloneHost = false;

  const explicitProject = options.project || process.env[envProjectKey];
  if (explicitProject) {
    const resolved = path.isAbsolute(explicitProject)
      ? explicitProject
      : path.resolve(root, explicitProject);
    if (!fs.existsSync(resolved)) {
      throw new Error(`Configured project for ${productDef.name} not found: ${resolved}`);
    }
    projectPath = resolved;
    isStandaloneHost = path.basename(resolved).toLowerCase() !== 'studio.host.csproj';
  } else {
    for (const rel of productDef.candidateProjects) {
      const abs = path.join(root, rel);
      if (fs.existsSync(abs)) {
        projectPath = abs;
        isStandaloneHost = true;
        break;
      }
    }
  }

  if (!projectPath) {
    const legacyAbs = path.join(root, LEGACY_HOST_PROJECT);
    if (fs.existsSync(legacyAbs)) {
      projectPath = legacyAbs;
      isStandaloneHost = false;
    }
  }

  const assemblyName = projectPath
    ? path.basename(projectPath, '.csproj')
    : productDef.name;

  const publishDir = options.publishDir
    ? path.resolve(root, options.publishDir)
    : path.join(root, 'publish', isStandaloneHost ? productDef.name : 'Studio.Host');

  const configuration = options.configuration || 'Debug';
  const projectDir = projectPath ? path.dirname(projectPath) : null;
  const builtDllPath = projectDir
    ? path.join(projectDir, 'bin', configuration, 'net10.0', `${assemblyName}.dll`)
    : null;

  return {
    product: productDef,
    port,
    baseUrl: `http://127.0.0.1:${port}`,
    mcpUrl: `http://127.0.0.1:${port}${productDef.mcpPath}`,
    projectPath,
    projectDir,
    assemblyName,
    isStandaloneHost,
    publishDir,
    builtDllPath
  };
}

/**
 * Finds the launchable command + args for a published directory (cross-platform:
 * supports Windows .exe, Linux/macOS apphost binary, or `dotnet <Assembly>.dll`).
 */
export function resolvePublishedLaunchSpec(target, dotnetExe = process.env.DOTNET_EXE || 'dotnet') {
  const names = target.isStandaloneHost
    ? [target.assemblyName, ...target.product.candidateAssemblies]
    : ['Studio.Host', target.assemblyName];

  const uniqueNames = [...new Set(names.filter(Boolean))];
  const dir = target.publishDir;

  for (const name of uniqueNames) {
    if (process.platform === 'win32') {
      const exe = path.join(dir, `${name}.exe`);
      if (fs.existsSync(exe)) {
        return { command: exe, baseArgs: [], cwd: dir, artifactPath: exe };
      }
    } else {
      const bin = path.join(dir, name);
      if (fs.existsSync(bin) && fs.statSync(bin).isFile()) {
        return { command: bin, baseArgs: [], cwd: dir, artifactPath: bin };
      }
    }
    const dll = path.join(dir, `${name}.dll`);
    if (fs.existsSync(dll)) {
      return { command: dotnetExe, baseArgs: [dll], cwd: dir, artifactPath: dll };
    }
  }

  return null;
}

export function parseCliArgs(argv) {
  const flags = {};
  const positionals = [];
  for (let i = 0; i < argv.length; i++) {
    const token = argv[i];
    if (!token.startsWith('--')) {
      positionals.push(token);
      continue;
    }
    const eq = token.indexOf('=');
    if (eq !== -1) {
      flags[token.slice(2, eq)] = token.slice(eq + 1);
      continue;
    }
    const key = token.slice(2);
    const next = argv[i + 1];
    if (next && !next.startsWith('--')) {
      flags[key] = next;
      i++;
    } else {
      flags[key] = true;
    }
  }
  return { flags, positionals };
}
