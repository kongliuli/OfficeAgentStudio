# Office Agent Studio (`v2.1.0`) — 真实 Agent 接入与实战验收指南

## 0. 四产品独立端点与工具总览（共 56 个 MCP 工具 / 15 套 Skills）

`OfficeAgentStudio` 面向 **4 款独立产品**（`ExcelAgent`、`WordAgent`、`PdfAgent`、`PptAgent`）提供严格隔离的 MCP 端点与 `--stdio` 代理，共享统一后端核心（`Studio.Core`）与前端核心（`Studio.Web.Core`）：

| 独立产品 | 默认端口 | MCP 端点 | 工具数 | 组成说明 |
| :--- | ---: | :--- | ---: | :--- |
| **ExcelAgent** | `5181` | `/mcp/excel` | **19** | 4 共享 + 2 Skills + 13 Excel（含 `excel_analyze_cross_sheet_refs`、`excel_debug_formula`、`excel_create_pivot_summary`、`excel_write_table`、`excel_transform_range`、多光标聚焦） |
| **WordAgent** | `5182` | `/mcp/word` | **17** | 4 共享 + 2 Skills + 11 Word（`WordDeepEngine`：`word_format_blocks`、`word_manage_table`、`word_manage_sections`、`word_insert_media`；大纲章节拖拽/键盘重排、批注 AI 采纳/改写、模板 `{{placeholder}}` 填充与批量套打） |
| **PdfAgent** | `5183` | `/mcp/pdf` | **19** | 4 共享 + 2 Skills + 13 PDF（PDFsharp 物理烘焙导出、页面管理/脱敏、多文档对比 `pdf_compare_documents`、扫描件版面分析与视觉读页 `pdf_analyze_layout_and_vision`、AcroForm 单份/批量自动填报 `pdf_batch_fill_forms`、XY-Cut 表格提取、视觉读页） |
| **PptAgent** | `5184` | `/mcp/ppt` | **19** | 4 共享 + 2 Skills + 13 PPT（母版建页、形状/媒体、表格与原生 OOXML 图表、母版一键换肤 `ppt_manage_theme`、长文档/大纲成稿 `ppt_generate_deck_from_outline`） |
| **Studio.Host**（一体化兼容宿主） | `5180` | `/mcp` 与 `/mcp/{kind}` | **56** | 提供全部 4 个隔离端点及全量兼容入口 `/mcp` |

> **端口说明**：下述示例使用 `<REPO_ROOT>` 表示本地仓库根目录（禁止写死个人盘符路径）。若运行当前 `main` 分支的 `Studio.Host`，将端口统一设为 `5180`；若运行已拆分的独立产品宿主，分别对应 `5181`（Excel）、`5182`（Word）、`5183`（PDF）、`5184`（PPT）。

---

## 1. 启动本地宿主

在仓库根目录执行：

```bash
# 当前 main 分支（统一宿主 Studio.Host，端口 5180）
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180

# 四产品独立宿主模式（按需启动单个或多个产品）
dotnet run --project src/Products/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/Products/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/Products/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/Products/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

---

## 2. 接入 Magpie 网关或其他 Streamable HTTP MCP 客户端

推荐优先使用 **Streamable HTTP** 直连单产品隔离端点（工具上下文更精简、无跨格式干扰）：

```toml
# 方式 A：Streamable HTTP 直连（推荐）
[mcp.servers.excel-agent]
transport = "http"
url = "http://127.0.0.1:5181/mcp/excel"   # 当前 main 统一宿主请使用 5180
protocol_version = "2025-11-25"

[mcp.servers.word-agent]
transport = "http"
url = "http://127.0.0.1:5182/mcp/word"
protocol_version = "2025-11-25"

[mcp.servers.pdf-agent]
transport = "http"
url = "http://127.0.0.1:5183/mcp/pdf"
protocol_version = "2025-11-25"

[mcp.servers.ppt-agent]
transport = "http"
url = "http://127.0.0.1:5184/mcp/ppt"
protocol_version = "2025-11-25"

# 方式 B：Stdio 代理模式（跨平台通用）
[mcp.servers.office-agent-studio-stdio]
transport = "stdio"
command = "dotnet"
args = [
  "<REPO_ROOT>/src/Studio.Host/bin/Debug/net10.0/Studio.Host.dll",
  "--stdio",
  "--endpoint",
  "http://127.0.0.1:5180"
]
```

---

## 3. 接入 Cursor（`.cursor/mcp.json`）与 Claude Desktop（`claude_desktop_config.json`）

### Streamable HTTP 配置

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

### Stdio 代理配置（使用 `dotnet` 或本地发布二进制）

```json
{
  "mcpServers": {
    "office-agent-studio": {
      "command": "dotnet",
      "args": [
        "<REPO_ROOT>/src/Studio.Host/bin/Debug/net10.0/Studio.Host.dll",
        "--stdio",
        "--endpoint",
        "http://127.0.0.1:5180"
      ]
    }
  }
}
```

若已使用 `node scripts/publish-products.mjs`（或 Windows 下 `scripts/publish-local.ps1`）生成单目录发布版，可将 `command` 直接替换为：
- Windows：`<REPO_ROOT>/publish/Studio.Host.exe`（独立宿主模式为 `<REPO_ROOT>/publish/ExcelAgent/ExcelAgent.exe` 等）
- Linux / macOS：`<REPO_ROOT>/publish/Studio.Host`（独立宿主模式为 `<REPO_ROOT>/publish/ExcelAgent/ExcelAgent` 等）

`args` 简化为 `["--stdio", "--endpoint", "http://127.0.0.1:5180"]`（或对应产品端口 `5181`–`5184`）。

### 2.1 直连独立单品后端宿主（推荐用于单品独立部署）

当使用 4 个独立后端项目（`ExcelAgent` / `WordAgent` / `PdfAgent` / `PptAgent`）时，各单品仅暴露自身的 `/mcp/{kind}`（不映射 `/mcp` 或其他品类的 `/mcp/{other}`），且 `--stdio` 默认自动指向本品端点：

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

Stdio 代理示例（以独立发布的 `WordAgent` 为例）：

```json
{
  "mcpServers": {
    "word-agent-stdio": {
      "command": "publish/WordAgent/WordAgent.exe",
      "args": ["--stdio", "--endpoint", "http://127.0.0.1:5182"]
    }
  }
}
```

---

## 4. 真实 Agent 高频单文档实战验收清单

1. **Agent Skills 渐进式披露与本地可视化 CRUD（15 套）**：
   - 调用 `skill_list` 确认返回 **15** 套可用 Skill（9 套内置：`excel-sheet-organizer`、`excel-formula-and-pivot-analyst`、`word-contract-redline`、`word-report-formatter`、`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`、`ppt-outline-to-deck`；6 套外部挂载社区 Skill：`xlsx`、`docx`、`pptx`、`pdf`、`doc-coauthoring`、`invoice-organizer`）。
   - 调用 `skill_load` 加载正文与引用文档（如 `pdf` 的 `references/FORMS.md`），或在右侧 4-Tab 面板的 Skills 标签 / 对话输入框输入 `/excel-sheet-organizer`、`/word-contract-redline`、`/ppt-outline-to-deck` 显式激活；支持在 Skills 面板对本地 `SKILL.md` 进行可视化 CRUD，并按需切换快捷触发与 MCP 暴露开关。
2. **Excel 报表清洗、跨表溯源、动态透视表与公式自愈（`ExcelAgent` / `/mcp/excel`，19 工具）**：
   - 导入 `.xlsx`，验证 `WorkbookComplexityGuard` 状态与只读保护。
   - 调用 `excel_inspect_workbook` → `excel_write_table` / `excel_apply_edits` / `excel_transform_range` → `excel_audit_formulas` → `excel_analyze_cross_sheet_refs`（跨表引用图谱）/ `excel_debug_formula`（公式根因排错）/ `excel_create_pivot_summary`（原生公式动态透视表），配合 `workspace_focus_viewport`（支持 `cursor_id` / `agent_name` / `color` / `action`）观察多光标 HUD、公式溯源与多区域高亮动画重播及浮动重播胶囊。
   - 触发删除行列（`excel_modify_structure`）验证 SEP-2322 人机审批闸门。
3. **Word 合同原生修订、深度排版、大纲重排、批注 AI 改写与模板套打（`WordAgent` / `/mcp/word`，17 工具）**：
   - 打开 `.docx`，确认 48px 极简顶栏、三栏工作台（支持拖拽/键盘重排章节的大纲目录、正文纸面与页眉页脚/字数徽章、支持批注 AI 采纳/改写与回复删除的审阅批注栏）、模板 `{{placeholder}}` 单份填充与批量套打抽屉、快捷排版栏与 Markdown 预览弹窗正常。
   - 调用 `word_inspect_outline` → `word_propose_edit` → `word_format_blocks` → `word_manage_table` → `word_manage_sections`（页眉页脚/页面设置/批注回复删除/Markdown 导出）→ `word_insert_media`；执行 `delete_table` 或 `delete_blocks` 触发 SEP-2322 审批。
   - 在右侧 LayerFS 版本图谱对比语义 Diff 并一键回滚冷轨 `.docx`。
4. **PDF 财报/合同审阅、多文档对比、扫描件视觉读页与批量填报（`PdfAgent` / `/mcp/pdf`，19 工具）**：
   - 打开 `.pdf`，确认懒渲染、可选中文本层、书签大纲、对比审阅抽屉、版面/视觉读页抽屉与 AcroForm 单份/批量填报抽屉。
   - 调用 `pdf_inspect_structure` → `pdf_analyze_layout_and_vision`（扫描件识别与版面区块）→ `pdf_read_pages` / `pdf_render_page_image` / `pdf_extract_tables` → `pdf_compare_documents`（多版本差异对比）→ `pdf_annotate_and_highlight`，以及 `pdf_inspect_forms`、`pdf_batch_fill_forms`（JSON/CSV 批量填报与扁平化）、`pdf_export_baked`、`pdf_manage_pages`（`redact` / 覆写触发 SEP-2322 审批）。
5. **PPT 深度编辑、母版换肤、演讲者模式与大纲成稿（`PptAgent` / `/mcp/ppt`，19 工具）**：
   - 打开 `.pptx`，调用 `ppt_create_slide`、`ppt_manage_shapes`、`ppt_manage_media`、`ppt_manage_tables_and_charts`，验证样式继承、递归 `GroupShape` 编辑与原生 OOXML 图表写入；删除形状或 `clear_all` 触发 SEP-2322 审批。
   - 调用 `ppt_manage_theme`（或 `GET/POST /api/ppt/theme`）一键切换 6 套内置主题皮肤或自定义配色/字体，验证真实 OpenXML `ThemePart` 持久化与整套换肤；调用 `ppt_generate_deck_from_outline`（或 `POST /api/ppt/generate-from-outline` / `ppt-outline-to-deck` Skill）将 Markdown/长文档一键生成多版式整套演示文稿；在前端验证演讲者模式（全屏、计时器、下一页预览、备注提词器与即时编辑写回）。

---

## 5. 自动化回归门禁

```bash
node scripts/regression-gate.mjs --clean
```

该门禁会自动执行：文档同步与硬编码路径校验 → 106 项 xUnit 单测 → 12 项 Studio.Web.Core 静态审计 → 17 项 Excel Bridge 单测 → `--stdio` 代理验证 → 跨平台发布与四产品全量冒烟（含 CSP/安全头/静态资源/隔离 MCP 工具数/15 套 Skills）。
