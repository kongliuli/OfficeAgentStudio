# Changelog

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
