# Office Agent Studio

Office Agent Studio is a local-first Office workbench for Excel, Word, PDF, and PowerPoint. It combines deterministic document projections, a hot SQLite history, a cold Git archive, and an MCP surface that works over Streamable HTTP or the stdio proxy.

## Highlights

- Four isolated viewers with bilingual Chinese and English navigation.
- 32 MCP tools with format-specific endpoints under `/mcp/excel`, `/mcp/word`, `/mcp/pdf`, and `/mcp/ppt`.
- Tracked Word revisions, PDF hidden-text alerts, OOXML archive limits, and SEP-2322 approval tickets for destructive actions.
- Portable publish output and a repeatable smoke check for the launcher, five view routes, and MCP tools.

## Start locally

Requirements are .NET 10 SDK and Git. From the repository root run

```powershell
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

Open `http://127.0.0.1:5180/`. Query parameters select a viewer, for example `/?app=excel`, `/?app=word`, `/?app=pdf`, or `/?app=ppt`.

## MCP configuration

```json
{
  "mcpServers": {
    "office-excel": { "url": "http://127.0.0.1:5180/mcp/excel" },
    "office-word": { "url": "http://127.0.0.1:5180/mcp/word" },
    "office-pdf": { "url": "http://127.0.0.1:5180/mcp/pdf" },
    "office-ppt": { "url": "http://127.0.0.1:5180/mcp/ppt" }
  }
}
```

The stdio bridge can be started with `Studio.Host.exe --stdio --endpoint http://127.0.0.1:5180`. Keep the endpoint local when handling private documents.

## Verification

```powershell
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-stdio.mjs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

All generated pages and documentation retain the project attribution and MIT license. See `docs/QUICKSTART.md` for a first-run walkthrough and `docs/screenshots/` for architecture diagrams.
