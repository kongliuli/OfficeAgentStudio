# Office Agent Studio (`v2.1.0`)

Office Agent Studio is a local-first, model-agnostic Office Agent workbench for Excel, Word, PDF, and PowerPoint. It combines deterministic document engines (including `WordDeepEngine` and `ExcelWorkbookAnalyzer`), a hot SQLite history, a cold Git archive, **56 MCP tools**, and **15 Agent Skills** over Streamable HTTP and `--stdio`.

## 4-Product Independent Architecture

`OfficeAgentStudio` is organized around **4 completely independent products** in a single monorepo sharing a unified backend core (`Studio.Core`) and zero-build native ES Module frontend core (`Studio.Web.Core`), without a 4-in-1 launcher portal:

| Product | Format | Default Port | MCP Endpoint | MCP Tools | Dedicated Workbench Highlights |
| :--- | :--- | ---: | :--- | ---: | :--- |
| **ExcelAgent** | `.xlsx` | `5181` | `/mcp/excel` | **19** | `excel_analyze_cross_sheet_refs`, `excel_debug_formula`, formula-backed `excel_create_pivot_summary`, animated formula lineage & multi-region highlight replay, `excel_write_table`, `excel_transform_range` |
| **WordAgent** | `.docx` | `5182` | `/mcp/word` | **17** | `WordDeepEngine` (`word_format_blocks`, `word_manage_table`, `word_manage_sections`, `word_insert_media`), 3-column workbench with outline drag/keyboard section reordering, comment AI adopt/rewrite & reply/delete, template `{{placeholder}}` fill & batch mail-merge, headers/footers, Markdown export |
| **PdfAgent** | `.pdf` | `5183` | `/mcp/pdf` | **19** | PDFsharp physical baked export, merge/split/rotate/watermark/redaction, multi-document diff review, scanned-page layout & visual reading assist, batch AcroForm auto-fill & flatten, XY-Cut table Markdown extraction, lazy-rendered reader |
| **PptAgent** | `.pptx` | `5184` | `/mcp/ppt` | **19** | Theme/Master/Layout style resolution, one-click master theme skinning (`ppt_manage_theme`), Speaker Mode console, Outline-to-Deck (`ppt_generate_deck_from_outline`), shapes/media, tables & native OOXML charts |

- **Minimalist Per-Product UI**: Each product uses a clean **48px topbar**, a focused document canvas, a **right-side 4-Tab contextual panel** (converging LayerFS version graph, multi-cursor presence, AI motion replay, and Agent Skills), and a **floating AI replay capsule**, preserving zero-build native ES Modules, strict CSP (no inline event handlers), and bilingual `zh-CN` / `en-US` i18n.
- **4-Product Independent Hosts & Unified Compatibility Host**: All 4 standalone product hosts (`src/Products/ExcelAgent:5181`, `WordAgent:5182`, `PdfAgent:5183`, `PptAgent:5184`) are landed on `main`, each serving its dedicated standalone workbench (`/` and `/{kind}`) and isolated `/mcp/{kind}` endpoint. The all-in-one compatibility host `src/Studio.Host` (port `5180`) remains available for multi-format sessions and `/mcp` (56 tools).

## Highlights (`v2.1.0`)

- **56 MCP Tools**: Strictly isolated per-product endpoints (`19` Excel, `17` Word, `19` PDF, `19` PPT; each includes 4 shared + 2 skill tools), plus `/mcp` exposing all 56 tools.
- **15 Agent Skills** (`skill_list` / `skill_load`, `/skill-name` trigger): **9 built-in skills** (`excel-sheet-organizer`, `excel-formula-and-pivot-analyst`, `word-contract-redline`, `word-report-formatter`, `pdf-deep-analysis`, `pdf-contract-review`, `ppt-deck-builder`, `ppt-polish-and-audit`, `ppt-outline-to-deck`) plus **6 mounted community skills** (`xlsx`, `docx`, `pptx`, `pdf` with `references/`, `doc-coauthoring`, `invoice-organizer`) via `Studio:ExternalSkillDirs`.
- **Streaming Chat & Visual Skill CRUD**: Built-in `Studio.Core` SSE streaming chat alongside visual local `SKILL.md` CRUD with quick-trigger and MCP exposure toggles.
- **Multi-Agent Cursors & Floating Replay Capsule**: Live cursor presence (`/api/canvas/cursors`), selection highlights, follow/jump controls, and 0.5x / 1x / 2x replay.
- **Security & Approvals**: Cross-platform `DocumentIdGuard` path-traversal protection, bounded OOXML archive/XML parsing, PDF hidden-text prompt-injection alerts, and single-use SEP-2322 approval tickets for destructive operations.

## Start Locally

Requirements: .NET 10 SDK, Git, and Node.js 22+ (for verification scripts). No frontend build step is required.

### Current `main` Branch (`Studio.Host`)

```bash
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

Open `http://127.0.0.1:5180/excel`, `/word`, `/pdf`, or `/ppt`.

### Standalone 4-Product Hosts (`src/Products/*`)

```bash
dotnet run --project src/Products/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/Products/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/Products/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/Products/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

## MCP Configuration

### 4-Product Ports (`5181`–`5184`)

```json
{
  "mcpServers": {
    "excel-agent": { "url": "http://127.0.0.1:5181/mcp/excel" },
    "word-agent":  { "url": "http://127.0.0.1:5182/mcp/word" },
    "pdf-agent":   { "url": "http://127.0.0.1:5183/mcp/pdf" },
    "ppt-agent":   { "url": "http://127.0.0.1:5184/mcp/ppt" }
  }
}
```

When running `Studio.Host` on `main`, replace the port with `5180` (e.g., `http://127.0.0.1:5180/mcp/excel`). For `--stdio` bridge usage, see `docs/agent-integration.md`.

## Independent product hosts

In addition to the all-in-one `Studio.Host`, the solution provides 4 strictly isolated .NET 10 backend executables that can run concurrently and publish independently (each registers only its own engine/store, HTTP routes, builtin skills, and `/mcp/{kind}` endpoint):

- `ExcelAgent` (`src/Products/ExcelAgent`, default `http://127.0.0.1:5181`, `/mcp/excel`, `.officegit-excel`, `scripts/publish-excel.ps1`)
- `WordAgent` (`src/Products/WordAgent`, default `http://127.0.0.1:5182`, `/mcp/word`, `.officegit-word`, `WordDeepEngine`, `scripts/publish-word.ps1`)
- `PdfAgent` (`src/Products/PdfAgent`, default `http://127.0.0.1:5183`, `/mcp/pdf`, `.officegit-pdf`, `scripts/publish-pdf.ps1`)
- `PptAgent` (`src/Products/PptAgent`, default `http://127.0.0.1:5184`, `/mcp/ppt`, `.officegit-ppt`, `scripts/publish-ppt.ps1`)

Each product executable also supports `--stdio` (automatically targeting its own `/mcp/{kind}` endpoint, e.g. `WordAgent --stdio --endpoint http://127.0.0.1:5182`).

## Verification

```bash
# Full cross-platform regression gate (docs-sync + 106 xUnit tests + 12 WebCore static audit + 17 Excel Bridge unit + stdio + publish + 4-product smoke)
node scripts/regression-gate.mjs --clean

# Or run individual stages:
dotnet test OfficeAgentStudio.sln --nologo   # 106 xUnit tests
node src/Studio.Web.Core/tests/static-audit.test.mjs   # 12 WebCore static audit
node scripts/test-excel-bridge-unit.mjs                # 17 Excel Bridge unit
node scripts/test-stdio.mjs
node scripts/publish-products.mjs
node scripts/smoke-product.mjs --product all
node scripts/smoke-published.mjs
```

See `docs/QUICKSTART.md` for a first-run walkthrough and `docs/screenshots/` for architecture diagrams.

## License

MIT
