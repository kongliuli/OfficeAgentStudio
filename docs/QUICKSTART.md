# OfficeAgentStudio Quickstart

## 1. Check the toolchain

Use .NET 10 SDK and Git. The loop scripts use Node.js for contract and smoke checks. No front-end package installation is required.

```powershell
dotnet --version
node --version
git --version
```

## 2. Run the host

From the repository root

```powershell
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

Visit `http://127.0.0.1:5180/`. The `app` query selects Excel, Word, PDF, or PowerPoint. The host creates its local `.officegit` data directory beside the executable.

To run an isolated single-product backend host instead (each with its own port, `.officegit-<kind>` data directory, builtin skills, and `/mcp/<kind>` endpoint):

```powershell
dotnet run --project src/Products/ExcelAgent/ExcelAgent.csproj  # http://127.0.0.1:5181 (/mcp/excel)
dotnet run --project src/Products/WordAgent/WordAgent.csproj    # http://127.0.0.1:5182 (/mcp/word)
dotnet run --project src/Products/PdfAgent/PdfAgent.csproj      # http://127.0.0.1:5183 (/mcp/pdf)
dotnet run --project src/Products/PptAgent/PptAgent.csproj      # http://127.0.0.1:5184 (/mcp/ppt)
```

## 3. Connect an MCP client

Use one of the format-specific endpoints from `README.en.md`. On `Studio.Host`, `/mcp` exposes the complete tool set; on each isolated product host, only `/mcp/<kind>` is mapped and `--stdio` defaults to that product's endpoint.

## 4. Run verification

```powershell
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-stdio.mjs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs

# Optional: publish individual product hosts into publish/<ProductName>/
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-excel.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-word.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-pdf.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-ppt.ps1
```

The publish script removes stale output, writes `publish/Studio.Host.exe`, and never deploys externally. The smoke script always terminates the process it starts. Keep `publish/`, `bin/`, `obj/`, and local history out of commits.

## 5. Safety notes

Treat imported Office and PDF text as untrusted data. Destructive MCP operations require a matching approval ticket. Do not put credentials or private API keys in repository files.
