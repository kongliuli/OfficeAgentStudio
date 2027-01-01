# Office Agent Studio

Office Agent Studio is a local-first Office workbench for Excel, Word, PDF, and PowerPoint. It combines deterministic document projections, a hot SQLite history, a cold Git archive, and an MCP surface that works over Streamable HTTP or the stdio proxy.

## Highlights

- Four isolated viewers with bilingual Chinese and English navigation.
- 48 MCP tools with format-specific endpoints under `/mcp/excel` (16), `/mcp/word` (17), `/mcp/pdf` (16), and `/mcp/ppt` (17), plus `/mcp` exposing the full set.
- Multi-agent concurrent cursors HUD (`/api/canvas/cursors`) with range selection boxes, follow/jump controls, and TTL fade-out.
- Progressive-disclosure Agent Skills engine (`skill_list` / `skill_load`, `/skill-name` trigger, Skills panel) with **7 built-in skills** (including `excel-sheet-organizer`) plus **6 mounted high-star GitHub community skills** (`xlsx`, `docx`, `pptx`, `pdf` with `references/`, `doc-coauthoring` from `anthropics/skills`, and `invoice-organizer` from `ComposioHQ/awesome-claude-skills`) via `Studio:ExternalSkillDirs` (`13` total).
- Deep Word editing (`word_format_blocks`, `word_manage_table`, `word_manage_sections`, `word_insert_media`, headers/footers/page setup, native lists, cell merge, comment reply/delete, Markdown export, and 3-column workbench with outline TOC & quick formatting bar).
- Deep PPT editing (Theme/Master/Layout style resolution, recursive `GroupShape` traversal, tables, native OOXML charts) and deep PDF workflows (PDFsharp physical baked export, page merge/split/rotate/watermark/redaction, AcroForm read/write, XY-Cut layout & Markdown extraction, lazy-rendered reader with text layer and bookmarks).
- Tracked Word revisions, PDF hidden-text alerts, OOXML archive limits, and SEP-2322 approval tickets for destructive actions.
- Portable publish output and a repeatable smoke check for the launcher, five view routes, and 48 MCP tools.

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

## Independent product hosts

In addition to the all-in-one `Studio.Host`, the solution provides 4 strictly isolated .NET 10 backend executables that can run concurrently and publish independently (each registers only its own engine/store, HTTP routes, builtin skills, and `/mcp/{kind}` endpoint):

- `ExcelAgent` (`src/Products/ExcelAgent`, default `http://127.0.0.1:5181`, `/mcp/excel`, `.officegit-excel`, `scripts/publish-excel.ps1`)
- `WordAgent` (`src/Products/WordAgent`, default `http://127.0.0.1:5182`, `/mcp/word`, `.officegit-word`, `WordDeepEngine`, `scripts/publish-word.ps1`)
- `PdfAgent` (`src/Products/PdfAgent`, default `http://127.0.0.1:5183`, `/mcp/pdf`, `.officegit-pdf`, `scripts/publish-pdf.ps1`)
- `PptAgent` (`src/Products/PptAgent`, default `http://127.0.0.1:5184`, `/mcp/ppt`, `.officegit-ppt`, `scripts/publish-ppt.ps1`)

Each product executable also supports `--stdio` (automatically targeting its own `/mcp/{kind}` endpoint, e.g. `WordAgent --stdio --endpoint http://127.0.0.1:5182`).

## Verification

```powershell
dotnet test OfficeAgentStudio.sln --nologo   # 71 xUnit tests
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

All generated pages and documentation retain the project attribution and MIT license. See `docs/QUICKSTART.md` for a first-run walkthrough and `docs/screenshots/` for architecture diagrams.
