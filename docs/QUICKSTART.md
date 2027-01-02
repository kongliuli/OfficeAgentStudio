# OfficeAgentStudio Quickstart (`v2.1.0`)

## 1. Check the Toolchain

Requirements: **.NET 10 SDK**, **Git** (cold archive), and **Node.js 22+** (verification and smoke scripts). No frontend build chain or `npm install` is required.

```bash
dotnet --version
node --version
git --version
```

## 2. Run Locally

### Current `main` Branch (`Studio.Host` Unified Host)

From the repository root:

```bash
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

Open one of the 4 dedicated workbenches:
- Excel: `http://127.0.0.1:5180/excel`
- Word: `http://127.0.0.1:5180/word`
- PDF: `http://127.0.0.1:5180/pdf`
- PowerPoint: `http://127.0.0.1:5180/ppt`

### 4-Product Independent Hosts (`src/Products/*`)

Each product runs independently with its own port, `.officegit-<kind>` data directory, builtin skills, and isolated `/mcp/{kind}` endpoint:

```bash
dotnet run --project src/Products/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/Products/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/Products/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/Products/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

The host creates its local `.officegit` data directory beside the content root (override with `Studio__DataDir`).

## 3. Connect an MCP Client

Connect directly over Streamable HTTP to `/mcp/excel` (19 tools), `/mcp/word` (17 tools), `/mcp/pdf` (19 tools), or `/mcp/ppt` (19 tools), or use `/mcp` (56 tools) on `Studio.Host`. The `--stdio` proxy forwards JSON-RPC requests to the local HTTP endpoint. See `docs/agent-integration.md` for Magpie, Cursor, and Claude Desktop snippets.

## 4. Run Automated Verification & Release Smoke

### Cross-Platform Regression Gate (Linux / macOS / Windows)

```bash
# Runs docs-sync/path hygiene + 106 xUnit tests + 12 WebCore static audit + 17 Excel bridge unit + stdio proxy + publish + 4-product smoke
node scripts/regression-gate.mjs --clean
```

### Individual Commands

```bash
dotnet test OfficeAgentStudio.sln --nologo
node src/Studio.Web.Core/tests/static-audit.test.mjs
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
node scripts/publish-products.mjs
node scripts/smoke-product.mjs --product all
node scripts/smoke-published.mjs

# Optional: publish individual product hosts into publish/<ProductName>/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-excel.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-word.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-pdf.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-ppt.ps1
```

On Windows PowerShell, you can also publish with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-product.mjs --product all
```

Both `scripts/publish-products.mjs` and `scripts/publish-local.ps1` auto-discover the 4 standalone product hosts (`ExcelAgent`, `WordAgent`, `PdfAgent`, `PptAgent`) under `src/Products/*` (falling back to `Studio.Host` only if standalone projects are absent). Smoke scripts isolate runtime state in a temporary `Studio__DataDir` and always terminate spawned child processes. Keep `publish/`, `bin/`, `obj/`, and `.officegit/` out of commits.

## 5. Safety Notes

Treat imported Office and PDF text as untrusted data. Destructive MCP operations (table/block deletion, PDF redaction, shape clearing, sheet/row deletion) require a single-use SEP-2322 approval ticket. Never commit credentials, `.env` files, or API keys.
