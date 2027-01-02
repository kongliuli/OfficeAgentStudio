# Office Agent Studio (v2.1) — 真实 Agent 接入与实战验收指南

## 0. 独立套件端点与工具总览（共 48 个 MCP 工具）

| 端点 | 工具数 | 组成说明 |
| :--- | ---: | :--- |
| `/mcp/excel` | 16 | 4 共享 + 2 Skills + 10 Excel（含 `excel_write_table`、`excel_transform_range`、多光标聚焦） |
| `/mcp/word` | 17 | 4 共享 + 2 Skills + 11 Word（含 `word_format_blocks`、`word_manage_table`、`word_manage_sections`、`word_insert_media`） |
| `/mcp/pdf` | 16 | 4 共享 + 2 Skills + 10 PDF（物理烘焙导出、页面管理/脱敏、AcroForm、表格提取、视觉读页） |
| `/mcp/ppt` | 17 | 4 共享 + 2 Skills + 11 PPT（母版建页、形状/媒体管理、表格与原生 OOXML 图表） |
| `/mcp` | 48 | 全量兼容入口（支持 Streamable HTTP 与 `--stdio` 代理） |

## 1. 接入本地 Magpie 网关（`localhost:3425`）

先启动 `Studio.Host` 后台工作台并在浏览器打开 `http://127.0.0.1:5180/`：

```powershell
set "PATH=C:\Program Files\dotnet;C:\Program Files\Git\cmd;%PATH%"
dotnet run --project "V:\ws\active\suites\suite-office-agent\OfficeAgentStudio\src\Studio.Host\Studio.Host.csproj" --urls http://127.0.0.1:5180
```

在 Magpie 路由配置中注册 `office-agent-studio`（二选一，推荐 Streamable HTTP 以便按工作区动态过滤工具）：

```toml
# 方式 A：Streamable HTTP 直连（推荐，可替换为 /mcp/excel /mcp/word /mcp/pdf /mcp/ppt）
[mcp.servers.office-agent-studio]
transport = "http"
url = "http://127.0.0.1:5180/mcp"
protocol_version = "2025-11-25"

# 方式 B：Stdio 代理模式
[mcp.servers.office-agent-studio-stdio]
transport = "stdio"
command = "C:\\Program Files\\dotnet\\dotnet.exe"
args = [
  "V:\\ws\\active\\suites\\suite-office-agent\\OfficeAgentStudio\\src\\Studio.Host\\bin\\Debug\\net10.0\\Studio.Host.dll",
  "--stdio",
  "--endpoint",
  "http://127.0.0.1:5180"
]
```

---

## 2. 接入 Cursor（`.cursor/mcp.json`）与 Claude Desktop（`claude_desktop_config.json`）

```json
{
  "mcpServers": {
    "office-agent-studio": {
      "command": "C:\\Program Files\\dotnet\\dotnet.exe",
      "args": [
        "V:\\ws\\active\\suites\\suite-office-agent\\OfficeAgentStudio\\src\\Studio.Host\\bin\\Debug\\net10.0\\Studio.Host.dll",
        "--stdio",
        "--endpoint",
        "http://127.0.0.1:5180"
      ]
    }
  }
}
```

若已使用 `scripts/publish-local.ps1` 打包单目录发布版，可将 `command` 直接替换为 `V:\ws\active\suites\suite-office-agent\OfficeAgentStudio\publish\Studio.Host.exe`，`args` 简化为 `["--stdio", "--endpoint", "http://127.0.0.1:5180"]`。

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

## 3. 真实 Agent 高频单文档实战验收清单

1. **Agent Skills 渐进式披露**：
   - 调用 `skill_list` 确认返回 **13** 套可用 Skill（7 套内置：`excel-sheet-organizer`、`word-contract-redline`、`word-report-formatter`、`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`；6 套外部挂载 GitHub 社区 Skill：`xlsx`、`docx`、`pptx`、`pdf`、`doc-coauthoring`、`invoice-organizer`），再调用 `skill_load` 加载正文与引用文档（如 `pdf` 的 `references/FORMS.md`）；或在对话输入 `/excel-sheet-organizer`、`/xlsx`、`/word-contract-redline` 显式激活。
2. **Excel 报表清洗、多光标与公式自愈**：
   - 在顶部工具栏导入真实 `.xlsx`，验证 `WorkbookComplexityGuard` 状态与只读锁定提示。
   - 让 Agent 调用 `excel_inspect_workbook` → `excel_write_table` / `excel_apply_edits` / `excel_transform_range` → `excel_audit_formulas`，配合 `workspace_focus_viewport`（支持 `cursor_id` / `agent_name` / `color` / `action`）观察多光标 HUD 与选区框。
   - 触发删除行列（`excel_modify_structure`）时验证弹出 SEP-2322 人机审批卡片，点击「批准」后放行。
3. **Word 合同原生修订、深度排版与回滚**：
   - 上传本地 `.docx` 并在顶部切换至「Word 修订视图」，确认左侧大纲导航、快捷排版栏、页眉页脚/字数徽章与 Markdown 预览弹窗正常。
   - 让 Agent 调用 `word_inspect_outline` → `word_propose_edit` → `word_format_blocks` → `word_manage_table` → `word_manage_sections`（页眉页脚/页面设置/批注回复删除/Markdown 导出）→ `word_insert_media`；执行 `delete_table` 或 `delete_blocks` 会触发 SEP-2322 审批。
   - 在左侧时间轴对比两个 Commit 的语义 Diff，点击历史节点验证 `.docx` 从冷轨回滚还原。
4. **PDF 财报阅读、物理写回与脱敏**：
   - 上传本地 `.pdf` 并切换至「PDF 阅读画布」，确认懒渲染、可选中文本层与书签大纲。
   - 让 Agent 调用 `pdf_inspect_structure` → `pdf_read_pages` / `pdf_extract_tables` → `pdf_annotate_and_highlight`，以及 `pdf_inspect_forms`、`pdf_export_baked`、`pdf_manage_pages`（`redact` / 覆写会触发 SEP-2322 审批）。
5. **PPT 深度编辑与原生图表**：
   - 上传或创建 `.pptx`，调用 `ppt_create_slide`、`ppt_manage_shapes`、`ppt_manage_media`、`ppt_manage_tables_and_charts`，验证样式继承与图表写入；删除形状或 `clear_all` 会触发 SEP-2322 审批。
