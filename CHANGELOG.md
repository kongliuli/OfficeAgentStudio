# Changelog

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
