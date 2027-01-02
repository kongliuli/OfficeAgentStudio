# Changelog

## Unreleased (Integrated 4-Product Architecture + v3.0 Deepening)

- **ExcelAgent v3.0 Core Capabilities (`ExcelWorkbookAnalyzer` & Animated Formula Lineage)**:
  - Added `ExcelWorkbookAnalyzer` for deterministic multi-sheet cross-reference graph analysis (quoted sheet names, precedents/dependents, broken sheet refs, cross-sheet circular reference detection), root-cause formula error debugging (`#DIV/0!`, `#REF!`, `#NAME?`, `#VALUE!`, `#N/A`, `#NUM!`, multi-hop root-cause tracing, actionable fix suggestions), and dynamic formula-backed pivot/summary tables (`SUMIFS`/`COUNTIFS`/`AVERAGEIFS`/`MINIFS`/`MAXIFS` with styled headers & grand totals).
  - Registered 3 new Excel MCP tools (`excel_analyze_cross_sheet_refs`, `excel_debug_formula`, `excel_create_pivot_summary`) with hybrid canvas RPC + headless persisted-snapshot fallback and SEP-2322 approval gating on pivot writes; added built-in `excel-formula-and-pivot-analyst` Skill (`ExcelAgent` now exposes **19** tools).
  - Added `excel-visual-effects.js` (`ExcelVisualEffectsController`) with semantic multi-region selection highlights, animated SVG Bezier formula lineage/error connectors, interactive trace stepper bar, cross-sheet jump pills, strict CSP compliance, bilingual `zh-CN`/`en-US` i18n parity, and full `AgentMotionReplayEngine` integration.

- **v3.0 Route 4 (`PdfAgent` Core Capability Deepening)**:
  - **Multi-Document Diff Review (`PdfDiffEngine`)**: Added page-by-page LCS & bigram-similarity diffing with normalized bounding boxes (`added` / `removed` / `modified`, extra pages), MCP tool `pdf_compare_documents`, `POST /api/pdf/compare`, and frontend Compare drawer with direct revised-PDF upload, filter chips, and canvas diff highlights.
  - **Scanned/Image Page Layout Analysis & Visual Reading Enhancement (`PdfLayoutVisionEngine`)**: Added scanned/image-heavy page detection (character count, text density, embedded image coverage ratio, scan confidence, recommended reading mode), XY-Cut semantic region segmentation (`title` / `body` / `table` / `image` / `stamp` / `signature` / `header_footer`), MCP tool `pdf_analyze_layout_and_vision`, `GET /api/pdf/layout-analysis`, and frontend Layout & Vision drawer with scanned badge, region overlays, region focus navigation, and CSP-safe visual reading presets (`normal` / `contrast` / `crisp` / `softdark`).
  - **Batch AcroForm Auto-Fill & Flatten (`PdfBatchFormEngine`)**: Added JSON/RFC-4180 CSV batch AcroForm filling with auto/explicit field mapping, `/Ff` bit-2 `Required` field validation, optional CJK-safe PDF flattening via `StudioPdfFontResolver`, MCP tool `pdf_batch_fill_forms`, `POST /api/pdf/forms/batch-fill`, enhanced `pdf-contract-review` Skill SOP, and frontend Forms drawer with field metadata badges + Batch Auto-Fill tab.
  - Expanded total MCP tools to **56** (`/mcp/excel` **19**, `/mcp/word` **17**, `/mcp/pdf` **19**, `/mcp/ppt` **19**), skills to **15** (9 built-in + 6 community), and xUnit tests to **106**.
- **v3.0 Route 5 (`PptAgent` Core Capability Deepening)**: Added Speaker/Presenter Mode (dual timers, next-slide preview, blackout, teleprompter notes sync), Master Theme Skinning (`ppt_manage_theme`, 6 OpenXML `ThemePart` presets), and Outline-to-Deck (`ppt_generate_deck_from_outline`, `POST /api/ppt/generate-from-outline`, built-in `ppt-outline-to-deck` Skill) adapted onto `Studio.Web.Core`.
- **v3.0 Route 3 (`WordAgent` Core Capability Deepening)**: Added outline drag-and-drop / keyboard section reordering, comment AI adopt/rewrite, and template `{{placeholder}}` fill & batch mail-merge (`.zip` / merged `.docx`) adapted onto `Studio.Web.Core`.
- **v3.0 Route 1 (`Studio.Web.Core` Unification & Asset Isolation)**: Removed legacy workbench shells and isolated per-product static assets in `src/Products/*/*.csproj` (`forbiddenAssets` verified both over HTTP 404 and on disk).
- **v3.0 Route 6 (`Studio.Core` SSE Streaming & Visual Skills CRUD)**: Added Server-Sent Events streaming chat with live canvas sync and visual local `SKILL.md` CRUD in the Skills tab.
- **Loop 1 (`Studio.Core` & `IMcpToolModule`)**: Extracted product-agnostic backend infrastructure (`GitEngine`, `Security`, `Skills`, `Bridge`, `Observability`, `Workspace`, `Agent`, `Mcp`) into `src/Studio.Core` and refactored all 48 MCP tools into pluggable `IMcpToolModule` plugins (`StudioCorePluginArchitectureTests`).
- **Loop 2 (4 Isolated Product Backend Hosts)**: Split the backend into 4 independent .NET 10 executable host projects (`src/Products/ExcelAgent`, `src/Products/WordAgent`, `src/Products/PdfAgent`, `src/Products/PptAgent`) wired into `OfficeAgentStudio.sln`, with `ProductHostProfile`, `ProductHostScope`, `ProductHostBootstrapper`, `ProductHost.targets` (isolated builtin skills + `wwwroot/` packaging), per-product publish scripts (`scripts/publish-product.ps1`, `publish-excel.ps1`, `publish-word.ps1`, `publish-pdf.ps1`, `publish-ppt.ps1`), and 5 isolation tests (`ProductHostIsolationTests`).
- **Loop 3 (`Studio.Web.Core`)**: Extracted zero-build native ES Module frontend core and minimal contextual shell under `src/Studio.Web.Core` with strict CSP and i18n parity static audits (`src/Studio.Web.Core/tests/static-audit.test.mjs`).
- **Loop 4 (`ExcelAgent` & `WordAgent` Standalone UIs)**: Added standalone `/excel` and `/word` workbenches (`excel.html`, `word.html`, `excel-app.js`, `word-app.js`, `workbench-shared.js`, `WorkbenchContractsTests`) with isolated branch snapshots.
- **Loop 5 (`PdfAgent` & `PptAgent` Standalone UIs)**: Added standalone `/pdf` and `/ppt` workbenches (`pdf.html`, `ppt.html`, `pdf-app.js`, `ppt-app.js`, `workbench-shell.js`) with merged bilingual i18n (`537` synchronized keys) and multi-cursor anchor projections.
- **Loop 6 (Docs-Sync & Cross-Platform Regression Gate)**: Added `scripts/products.config.mjs`, `scripts/publish-products.mjs`, `scripts/smoke-product.mjs`, and `scripts/regression-gate.mjs`; aligned `StudioTelemetry.ServiceVersion` to `2.1.0`; fixed cross-platform Linux font/path handling; removed hardcoded local drive/install paths; expanded total xUnit tests from `66` to `79`.

## v2.1.0

- Added the **Word Deep Engine** (`WordDeepEngine`) with strict `OpenXmlValidator(Office2019)` compliance: rich paragraph/run formatting & native bullet/decimal lists, hyperlink/Chinese heading/outline-level extraction, table CRUD + rectangular cell merge (`GridSpan`/`VerticalMerge`) + styling, headers/footers with native `PAGE` numbering, page setup (`A4`/`Letter`/`Legal`, orientation, margins), metadata properties, block/table deletion, comment reply/delete, Base64 PNG/JPEG image embedding with aspect-ratio preservation & captions, and clean Markdown export.
- Fixed `<w:tblBorders>` child ordering (`top`/`left`/`bottom`/`right`/`insideH`/`insideV`) and added `<w:tblGrid>` + ragged-row padding in `OpenXmlWordEngine.InsertStructure("table")`.
- Added 4 Word MCP tools (`word_format_blocks`, `word_manage_table`, `word_manage_sections`, `word_insert_media`) with SEP-2322 approval gates on `delete_table` and `delete_blocks`, 5 REST endpoints (`/api/word/format`, `/api/word/table`, `/api/word/sections`, `/api/word/media`, `/api/word/markdown`), and 2 built-in Word Skills (`word-contract-redline`, `word-report-formatter`).
- Upgraded `word-viewer.js` with a 3-column workbench (outline TOC, paper with header/footer strips & page-setup/word-count chip, review pane with comment reply/delete), selected-block quick formatting bar, rich inline rendering, Markdown preview dialog, and bilingual i18n keys (`word-deep.css`).
- Added built-in `excel-sheet-organizer` Skill and mounted 6 upstream high-star GitHub Office Skills (`xlsx`, `docx`, `pptx`, `pdf` + `references/REFERENCE.md` & `FORMS.md`, `doc-coauthoring` from `anthropics/skills` 213k★, and `invoice-organizer` from `ComposioHQ/awesome-claude-skills` 82k★) via `Studio:ExternalSkillDirs` (`skills/community`, documented in `src/Studio.Host/Skills/community/UPSTREAM.md`), with automatic app-affinity inference in `SkillCatalogService` (`13` total skills).
- Expanded total MCP tools from 44 to 48 (`/mcp/word` 13 → 17), skills from 4 to 13 (7 built-in + 6 mounted community external), and xUnit tests from 59 to 66.

## v2.0.0

- Deepened Excel MCP tooling (`excel_write_table`, `excel_transform_range`, cursor pagination, rich cell styles, merges/sheet copy, DFS formula cycle detection) and introduced the unified multi-cursor presence engine & HUD (`CanvasCursorRegistry`, `/api/canvas/cursors`, `replay-engine.js`).
- Added the progressive-disclosure Agent Skills engine (`SkillCatalogService`, `skill_list` / `skill_load`, `/api/skills/*`, `/skill-name` trigger, frontend Skills panel) with 4 built-in skills (`pdf-deep-analysis`, `pdf-contract-review`, `ppt-deck-builder`, `ppt-polish-and-audit`).
- Upgraded PowerPoint editing with `PptStyleResolver` (Theme/Master/Layout inheritance), recursive `GroupShape` traversal, rich paragraph/bullet preservation, `PptChartTableEngine` (tables & native OOXML charts verified with 0 `OpenXmlValidator` errors), and 4 new MCP tools (`ppt_create_slide`, `ppt_manage_shapes`, `ppt_manage_media`, `ppt_manage_tables_and_charts`).
- Upgraded PDF processing with `PdfPhysicalWriter` (PDFsharp 6.1.1 baked export, merge/split/rotate/watermark/redaction, AcroForm read/write, CJK font resolver), `PdfTableLayoutEngine` (XY-Cut dual-column reading order & bordered/borderless table Markdown export), lazy-rendered reader with text layer & bookmarks, and 4 new MCP tools (`pdf_export_baked`, `pdf_manage_pages`, `pdf_inspect_forms`, `pdf_render_page_image`).
- Expanded total MCP tools from 32 to 44 (`/mcp/excel` 16, `/mcp/word` 13, `/mcp/pdf` 16, `/mcp/ppt` 17) and xUnit tests from 33 to 59.
- Fixed `smoke-published.mjs` Windows child-process teardown hang, aligned `Studio.Host.csproj` `Skills\builtin` casing with `LinkBase="skills\builtin"` for cross-platform builds, added project `AGENTS.md`, and synchronized docs.

## v1.0.0

- Added a security baseline for safe document identifiers, bounded OOXML archives, XML entity protection, and single-use approval tickets.
- Added deterministic Excel, Word, PDF, and PowerPoint stress fixtures with round-trip and SQLite history coverage.
- Hardened the stdio MCP proxy and verified the full 32-tool contract on the isolated local endpoint.
- Added portable publish output, five view-route smoke coverage, and MCP initialize/tools-list checks.
- Added bilingual release documentation and offline architecture diagrams.

## v0.5.0

- Added PDF and PowerPoint projections, dynamic MCP tool filtering, and SEP-2322 approval flows.

## v0.4.0

- Added local Office-Git history, Word tracked changes, and the first launcher UI.

## v0.1.0

- Initial local-first Office Agent Studio prototype.
