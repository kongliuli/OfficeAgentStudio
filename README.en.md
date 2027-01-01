# Office Agent Studio

Office Agent Studio is a local-first, model-agnostic Office Agent monorepo built on a shared backend foundation (`Studio.Core`) and zero-build native ES Module frontend core (`Studio.Web.Core`), powering **4 completely independent products** (`ExcelAgent`, `WordAgent`, `PdfAgent`, `PptAgent`) with no 4-in-1 launcher. Each product runs on its own port, exposes its own isolated `/mcp/{kind}` surface over Streamable HTTP and `--stdio`, and builds/publishes independently.

## Architecture & Independent Products

- **Shared Backend Core (`Studio.Core`)**: `GitEngine` (hot SQLite incremental snapshots + cold native Git OOXML archive), `Security` (path/archive guards & SEP-2322 approvals), `Skills` (progressive-disclosure `SKILL.md` engine), `Bridge` (Canvas RPC & multi-cursor registry), `Observability`, `OpenAiAgentService`, `StdioMcpProxy`, and the `IMcpToolModule` plugin mechanism.
- **Shared Frontend Core (`Studio.Web.Core`)**: Zero-build native ES Modules, strict CSP (no inline event handlers), bilingual `i18n.js` (`zh-CN` / `en-US`), Design Tokens, and a unified shell: **48px minimal top bar + unified right 4-Tab context sidebar** (AI Assistant / Version Graph LayerFS / Agent Skills / Live Cursors Presence) **+ floating bottom AI Motion Replay capsule**.

| Product | Default Port | Dedicated MCP Endpoint | Tools | Workbench UI Layout |
| :--- | ---: | :--- | ---: | :--- |
| **`ExcelAgent`** | `5181` | `/mcp/excel` | 16 | Full-width Univer spreadsheet workspace (Word/PDF/PPT assets stripped) + right 4-Tab sidebar |
| **`WordAgent`** | `5182` | `/mcp/word` | 13 | Left document outline + centered paper layout (Final / Track Changes toggle) + right AI & comments sidebar |
| **`PdfAgent`** | `5183` | `/mcp/pdf` | 16 | Left thumbnail/bookmark outline + lightweight PDF action bar + center HD reader (lazy canvas + text layer) + right AI sidebar |
| **`PptAgent`** | `5184` | `/mcp/ppt` | 17 | Left slide rail + center 16:9 stage + bottom speaker notes + right AI & layout audit sidebar |

## Highlights

- **44 MCP tools strictly isolated per product**: Each host loads only shared core tools, Agent Skills tools (`skill_list` / `skill_load`), and its own format module via `IMcpToolModule`.
- **Multi-agent concurrent cursors HUD & floating replay capsule**: Live cursor presence (`/api/canvas/cursors`), selection highlights, jump/follow controls, TTL fade-out, and 0.5x / 1x / 2x frame-by-frame AI Motion Replay without overlapping canvas overlays.
- **Progressive-disclosure Agent Skills**: Compatible with `SKILL.md` with 4 built-in skills (`pdf-deep-analysis`, `pdf-contract-review`, `ppt-deck-builder`, `ppt-polish-and-audit`), `/skill-name` trigger, and Skills tab in the right 4-Tab sidebar.
- **Deep format engines**:
  - Excel: `excel_write_table`, `excel_transform_range`, cursor pagination, rich cell styles, DFS formula cycle detection.
  - Word: Native tracked changes (`word_propose_edit`, `word_search_and_replace`), structure insertion, comments & semantic rollback.
  - PDF: PDFsharp physical baked export (`pdf_export_baked`), merge/split/rotate/watermark/redaction (`pdf_manage_pages`), AcroForm read/write, XY-Cut dual-column & table Markdown extraction, visual page rendering (`pdf_render_page_image`).
  - PowerPoint: Theme/Master/Layout style resolution, recursive `GroupShape` traversal, rich bullets, tables, and native OOXML charts.
- **Security baseline**: Path boundary validation, OOXML archive limits, PDF hidden-text alerts, strict CSP, and single-use SEP-2322 approval tickets for destructive actions.

## Start Locally

Requirements: .NET 10 SDK, Git, and Node.js 20+ (for verification and publish scripts). No front-end build step is required.

```powershell
# Start any product independently:
dotnet run --project src/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

Open the corresponding local URL (`http://127.0.0.1:5181/`–`5184/`). Each product opens directly into its dedicated workbench with no 4-in-1 launcher.

> **Pre-merge compatibility**: On branches where standalone host projects are still being merged, the automation scripts in `scripts/` automatically detect and fall back to `src/Studio.Host/Studio.Host.csproj`.

## MCP Configuration

Streamable HTTP (mount only the products you need):

```json
{
  "mcpServers": {
    "office-excel": { "url": "http://127.0.0.1:5181/mcp/excel" },
    "office-word":  { "url": "http://127.0.0.1:5182/mcp/word" },
    "office-pdf":   { "url": "http://127.0.0.1:5183/mcp/pdf" },
    "office-ppt":   { "url": "http://127.0.0.1:5184/mcp/ppt" }
  }
}
```

Each standalone host also supports the `--stdio` proxy (e.g., `ExcelAgent --stdio --endpoint http://127.0.0.1:5181`). Keep endpoints bound to `127.0.0.1` when handling private documents. See [`docs/agent-integration.md`](docs/agent-integration.md) for full MCP & `--stdio` examples.

## Publish & Automated Regression Gate

```powershell
# Full regression gate (script syntax + dotnet test + JS unit tests + 4-product HTTP/MCP/stdio smoke)
node scripts/regression-gate.mjs

# Full regression gate including single-product publish & published artifact smoke
node scripts/regression-gate.mjs --with-publish

# Single-product smoke or dry-run
node scripts/smoke-product.mjs --product excel
node scripts/smoke-product.mjs --product all --dry-run

# Cross-platform publish (outputs to publish/<Product>/)
node scripts/publish-products.mjs --product all
# Windows PowerShell equivalent:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1 -Product all
node scripts/smoke-published.mjs
```

Underlying test commands:

```powershell
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
```

See [`docs/QUICKSTART.md`](docs/QUICKSTART.md) for a first-run walkthrough and `docs/screenshots/` for architecture diagrams. Licensed under MIT.
