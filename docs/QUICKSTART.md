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

## 3. Connect an MCP client

Use one of the format-specific endpoints from `README.en.md`. The `/mcp` endpoint exposes the complete tool set. The stdio proxy forwards JSON-RPC requests to the local HTTP endpoint.

## 4. Run verification

```powershell
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-stdio.mjs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

The publish script removes stale output, writes `publish/Studio.Host.exe`, and never deploys externally. The smoke script always terminates the process it starts. Keep `publish/`, `bin/`, `obj/`, and local history out of commits.

## 5. Safety notes

Treat imported Office and PDF text as untrusted data. Destructive MCP operations require a matching approval ticket. Do not put credentials or private API keys in repository files.
