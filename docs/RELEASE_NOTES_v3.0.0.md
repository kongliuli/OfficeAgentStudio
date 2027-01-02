# OfficeAgentStudio v3.0.0 Release Notes

> **Baseline Commit**: `main` @ `61d3f1c` + Release Engineering (CI/CD & Docker)  
> **Runtime**: .NET 10 (`net10.0`) · Zero-Build Native ES Modules (`Studio.Web.Core`) · MCP Streamable HTTP (`2025-11-25`) & `--stdio` (`2026-07-28`)

---

## Executive Summary / 双语摘要

### 中文摘要
**OfficeAgentStudio v3.0.0** 完成了从“一体化实验原型”向“**四产品物理隔离架构 + 深度文档引擎 + 工程化多平台发布**”的全面演进：
- **底座与前端彻底解耦**：`Studio.Core` 新增 `/api/chat` SSE 流式对话与工具状态实时同步、本地 `.officegit/skills/<name>/SKILL.md` 可视化工作流 CRUD；`Studio.Web.Core` 统一提供 48px 极简 4-Tab 壳层与动作回放引擎，四产品 `wwwroot` 实现构建/发布级零跨产品泄漏。
- **四产品核心能力深化**：`ExcelAgent`（跨表血缘/公式排错/动态透视）、`WordAgent`（大纲调序/批注 AI 修订/模板邮件合并）、`PdfAgent`（多文档差异对比/扫描件版面视觉分析/批量 AcroForm 填表与 CJK 扁平化）、`PptAgent`（演讲者模式/OpenXML 母版换肤/大纲一键成稿）。
- **工程化交付就绪**：新增 GitHub Actions CI/Release 多平台自动打包流水线（`linux-x64` / `win-x64` / `osx-arm64` + `SHA256SUMS.txt`）与 4 产品独立 Docker 多阶段镜像 / Docker Compose 一键编排。

### English Summary
**OfficeAgentStudio v3.0.0** delivers a production-grade, physically isolated **4-product Office Agent architecture** with deep native document engines and automated multi-platform delivery:
- **Core & Frontend Architecture**: `Studio.Core` introduces SSE streaming chat (`/api/chat`) with live tool-status sync and local `.officegit/skills/<name>/SKILL.md` visual workflow CRUD; `Studio.Web.Core` unifies all four workbenches under a 48px 4-Tab shell (`mountStudioShell`, `AgentMotionReplayEngine`) with strict build/publish-time `wwwroot` isolation.
- **Four Deepened Product Workbenches**: `ExcelAgent` (cross-sheet lineage, formula root-cause debugging, formula-driven pivots), `WordAgent` (outline drag-and-drop/keyboard reorder, AI comment adoption/rewrite to native OOXML tracked changes, template mail-merge), `PdfAgent` (multi-document diff, scanned layout & vision analysis, batch AcroForm fill & CJK-safe flattening), and `PptAgent` (fullscreen speaker mode, OpenXML master theme skinning, outline-to-deck generation).
- **Release Engineering**: Automated GitHub Actions CI and multi-platform Release pipelines (`linux-x64`, `win-x64`, `osx-arm64` + `SHA256SUMS.txt`) alongside isolated per-product Docker images and Docker Compose orchestration.

---

## 1. 底座与前端架构 / Core & Frontend Architecture

### `Studio.Core`（.NET 10 共享插件内核）
- **SSE 流式对话与工具状态同步**：`/api/chat` 支持 Server-Sent Events 流式输出及实时工具执行状态回传，同时完整兼容非流式 JSON 响应模式，支持在无外部 LLM API Key 的离线模式下稳定运行工作台、Office-Git 与 MCP 工具。
- **可视化工作流 Skills CRUD**：支持对本地 `.officegit/skills/<name>/SKILL.md` 进行创建、编辑、删除与热加载管理，并提供 `quickTrigger` 与 `mcpExposed` 开关（`/api/skills`、`POST`/`PUT`/`DELETE /api/skills/{name}`、`POST`/`PATCH /api/skills/{name}/config`）。
- **双轨 Office-Git 与安全基线**：SQLite 热轨快照 + 原生 Git 冷轨归档（`NativeGitColdRepository`），配合 SEP-2322 审批门禁、路径遍历防护与 `IMcpToolModule` 插件化注册。

### `Studio.Web.Core`（零构建原生 ES Module 前端壳层）
- **统一 48px 顶栏 4-Tab 极简工作台壳**：通过 `mountStudioShell` 统一四个独立产品工作台布局，零构建打包依赖，严格遵守 CSP（禁止内联事件处理器与危险内联脚本）及中英双语 i18n 一致性。
- **动作回放引擎**：内置 `AgentMotionReplayEngine`，支持多光标/选区轨迹与公式血缘动画回放。
- **彻底剥离的 `wwwroot` 产物隔离**：通过 `src/Products/ProductHost.targets` 与各产品 `.csproj` 精确白名单输出前端静态资产与内置 Skills，禁止跨产品静态资源与跨产品 MCP 工具泄漏（HTTP 404 与磁盘双重校验）。

---

## 2. 四产品核心能力深化 / Four Product Deepening

| 产品 / Product | 默认端口 & 路由 | MCP 端点 | MCP 工具数 | 内置 Skills | 核心亮点 |
| --- | --- | --- | :---: | :---: | --- |
| **ExcelAgent** | `:5181/excel` | `/mcp/excel` | **19** | **2** | 跨表引用分析、公式根因排错、动态公式透视汇总、血缘高亮与动作回放 |
| **WordAgent** | `:5182/word` | `/mcp/word` | **17** | **2** | 大纲拖拽/键盘调序、批注 AI 采纳改写（原生 OOXML 修订）、模板批量邮件合并 |
| **PdfAgent** | `:5183/pdf` | `/mcp/pdf` | **19** | **2** | 多文档差异对比、扫描件版面/视觉分析、批量 AcroForm 填表与 CJK 安全扁平化 |
| **PptAgent** | `:5184/ppt` | `/mcp/ppt` | **19** | **3** | 全屏演讲者模式、OpenXML 母版主题换肤引擎、长文档/大纲一键生成演示文稿 |

### ExcelAgent（`:5181/excel`，19 MCP 工具 / 2 内置 Skills）
- **多 Sheet 跨表引用分析**：新增 `excel_analyze_cross_sheet_refs`，构建跨表前驱/后继依赖图，识别带引号工作表名、断链引用与跨表循环引用。
- **公式排错根因分析**：新增 `excel_debug_formula`，针对 `#DIV/0!`、`#REF!`、`#NAME?`、`#VALUE!`、`#N/A`、`#NUM!` 进行多跳根因追踪并给出可执行修复建议。
- **公式驱动 1D/2D 动态透视汇总**：新增 `excel_create_pivot_summary`，基于 `SUMIFS`/`COUNTIFS`/`AVERAGEIFS`/`MINIFS`/`MAXIFS` 生成带表头样式与总计行的动态汇总表（接入 SEP-2322 审批门禁）。
- **交互式血缘高亮与 Skills**：内置 `excel-formula-and-pivot-analyst` Skill，配套 `excel-visual-effects.js` SVG 贝塞尔血缘连线、步进追踪条、跨表跳转胶囊与 `AgentMotionReplayEngine` 回放集成。

### WordAgent（`:5182/word`，17 MCP 工具 / 2 内置 Skills）
- **左侧大纲拖拽 / 键盘调序**：新增 `POST /api/word/outline/reorder`，支持章节级直观调序并实时同步 OOXML 结构。
- **批注 AI 采纳 / 改写与原生修订落盘**：新增 `POST /api/word/comments/apply`，可将审阅批注一键采纳或由 AI 改写后直接落盘为原生 OOXML 修订（Tracked Changes）。
- **`{{field}}` 模板填充与批量邮件合并**：支持占位符提取、单份填充与批量数据邮件合并，导出为 `.zip` 多文档包或 `merged_docx` 合并文档。

### PdfAgent（`:5183/pdf`，19 MCP 工具 / 2 内置 Skills）
- **多文档差异对比**：新增 `pdf_compare_documents` / `POST /api/pdf/compare`，基于逐页 LCS 与 bigram 相似度输出归一化边界框差异（`added` / `removed` / `modified`），支持前端上传修订版 PDF 并高亮差异区域。
- **扫描件版面与视觉分析**：新增 `pdf_analyze_layout_and_vision` / `GET /api/pdf/layout-analysis`，自动识别扫描/图像密集页，执行 XY-Cut 语义区域切分（`title` / `body` / `table` / `image` / `stamp` / `signature` / `header_footer`），并提供 CSP 安全视觉阅读增强预设。
- **批量 AcroForm 填表与 CJK 安全扁平化**：新增 `pdf_batch_fill_forms` / `POST /api/pdf/forms/batch-fill`，支持 JSON/RFC-4180 CSV 批量填表、必填字段校验与基于 `StudioPdfFontResolver` 的 CJK 安全扁平化输出，同步升级 `pdf-contract-review` Skill。

### PptAgent（`:5184/ppt`，19 MCP 工具 / 3 内置 Skills）
- **全屏演讲者模式**：内置双计时器、下一页预览、黑屏控制、提词字号调节与演讲者备注即时回写。
- **OpenXML 母版主题换肤引擎**：新增 `ppt_manage_theme`（及 `/api/ppt/theme`），内置 6 套预设主题并支持自定义配色/字体，直接原地更新 `ThemePart` 并通过 `OpenXmlValidator` 校验。
- **长文档 / 大纲一键生成演示文稿**：新增 `ppt_generate_deck_from_outline`（及 `POST /api/ppt/generate-from-outline`）与内置 `ppt-outline-to-deck` Skill，将结构化大纲快速转换为完整幻灯片组。

---

## 3. 工程验证指标 / Verified Engineering Metrics

以下指标实测于 `main` @ `61d3f1c`：

| 验证项 / Check | 实测结果 / Result |
| --- | --- |
| `dotnet build -c Release` | **0 Warnings / 0 Errors** |
| xUnit 单元测试套件 (`dotnet test`) | **106 / 106** 通过 |
| `Studio.Web.Core` 静态 CSP / i18n 审计 | **12 / 12** 通过 |
| Excel Bridge Node 单元测试 (`test-excel-bridge-unit.mjs`) | **17 / 17** 通过 |
| Stdio MCP 代理验证 (`test-stdio.mjs`) | **3 / 3** 通过（全量 **56** MCP 工具，**15** 内置+社区 Skills = 9 + 6） |
| 4 产品隔离发布 `wwwroot` 体积 | `ExcelAgent` **~13M** · `PdfAgent` **~5.3M** · `PptAgent` **~560K** · `WordAgent` **~532K**（零跨产品资产泄漏） |
| 跨平台全量回归门禁 (`node scripts/regression-gate.mjs --clean`) | **全 6 阶段通过** |
| 四产品无头浏览器端到端冒烟 | **Excel / Word / PDF / PPT 全部通过** |

---

## 4. 发布与部署新增能力 / Release & Deployment Engineering

- **GitHub Actions CI (`.github/workflows/ci.yml`)**：在 `push` 到 `main`、针对 `main` 的 `pull_request` 以及手动触发时，自动执行 `.NET 10` Release 构建、xUnit 单元测试与全量离线 `regression-gate.mjs --clean`。
- **GitHub Actions 多平台发布 (`.github/workflows/release.yml`)**：推送 `v*` Tag 或手动触发时，调用 `scripts/publish-products.mjs` 为 4 个产品分别构建 `linux-x64`（`.tar.gz`）、`win-x64`（`.zip`）、`osx-arm64`（`.tar.gz`）共 12 个独立发布归档包，生成 `SHA256SUMS.txt` 并自动上传至 GitHub Release。
- **4 产品独立 Docker 镜像与编排 (`deploy/docker/`)**：
  - `deploy/docker/Dockerfile.product`：多阶段构建，基于 `mcr.microsoft.com/dotnet/aspnet:10.0` 非 root（`app`）运行，内置 `git`、`curl`、`fonts-dejavu-core` 与 `HEALTHCHECK`（`GET /api/skills`）。
  - `deploy/docker/docker-compose.yml` 与 `deploy/docker/.env.example`：一键启动 4 个独立容器并持久化各自 `/data` 工作区数据卷。

详细部署与运维说明请参阅 [docs/DEPLOYMENT.md](./DEPLOYMENT.md)。
