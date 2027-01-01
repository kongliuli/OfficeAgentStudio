# OfficeAgentStudio Quickstart

## 1. Check the toolchain

Requirements: .NET 10 SDK, Git, and Node.js 20+ (used by the cross-platform smoke, publish, and regression gate scripts). No front-end build step or `npm install` is required.

```powershell
dotnet --version
node --version
git --version
```

## 2. Run an independent product host

OfficeAgentStudio is split into `Studio.Core` + `Studio.Web.Core` + **4 completely independent products** (no 4-in-1 launcher). Start whichever product(s) you need from the repository root:

```powershell
# ExcelAgent (default port 5181, /mcp/excel)
dotnet run --project src/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181

# WordAgent  (default port 5182, /mcp/word)
dotnet run --project src/WordAgent/WordAgent.csproj --urls http://127.0.0.1:5182

# PdfAgent   (default port 5183, /mcp/pdf)
dotnet run --project src/PdfAgent/PdfAgent.csproj --urls http://127.0.0.1:5183

# PptAgent   (default port 5184, /mcp/ppt)
dotnet run --project src/PptAgent/PptAgent.csproj --urls http://127.0.0.1:5184
```

Visit `http://127.0.0.1:5181/` (Excel), `5182/` (Word), `5183/` (PDF), or `5184/` (PPT). Each workbench shares the unified **48px top bar + right 4-Tab context sidebar** (AI Assistant / Version Graph LayerFS / Agent Skills / Live Cursors Presence) **+ floating bottom replay capsule**, and stores its local `.officegit` data directory beside the executable (overridable via `Studio__DataDir`).

> **Note for pre-merge branches**: If standalone product projects are not yet present in `src/`, all scripts under `scripts/` automatically fall back to `src/Studio.Host/Studio.Host.csproj`.

## 3. Connect an MCP client

Connect your MCP client directly to the product endpoint(s) you need (`http://127.0.0.1:5181/mcp/excel`, `5182/mcp/word`, `5183/mcp/pdf`, `5184/mcp/ppt`), or use each product's `--stdio` proxy (`<Product> --stdio --endpoint http://127.0.0.1:<port>`). See [`docs/agent-integration.md`](agent-integration.md) for Cursor, Claude Desktop, and gateway snippets.

## 4. Publish & run the automated regression gate

```powershell
# Unified regression gate (script syntax + dotnet test + JS unit tests + 4-product HTTP/MCP/stdio smoke)
node scripts/regression-gate.mjs

# Full gate including publish & published artifact verification
node scripts/regression-gate.mjs --with-publish

# Preview resolved product targets and check plan without starting hosts
node scripts/regression-gate.mjs --dry-run
```

Individual commands:

```powershell
# Unit & contract tests
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs

# Single-product smoke check (excel | word | pdf | ppt | all)
node scripts/smoke-product.mjs --product excel

# Cross-platform single-product or all-4-product publish
node scripts/publish-products.mjs --product all
# Or Windows PowerShell:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1 -Product all
node scripts/smoke-published.mjs
```

Publish scripts write isolated packages under `publish/<Product>/` (verifying executables/DLLs, `wwwroot/`, and `skills/builtin/`), never deploy externally, and all smoke scripts use temporary `Studio__DataDir` folders and cleanly terminate spawned processes. Keep `publish/`, `bin/`, `obj/`, and `.officegit/` out of commits.

## 5. Safety notes

Treat imported Office and PDF text as untrusted data. Destructive MCP operations require a matching single-use SEP-2322 approval ticket. Bind endpoints to `127.0.0.1` and never commit credentials or private API keys into repository files.
