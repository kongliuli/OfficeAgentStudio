# Office Agent Studio — 4 独立产品 Agent 接入与实战验收指南

## 0. 4 款独立产品宿主、默认端口与 MCP 端点总览（共 44 个 MCP 工具）

项目基于 `Studio.Core`（`IMcpToolModule` 插件装配）+ `Studio.Web.Core` 拆分为 4 个完全独立产品宿主（无 4 合 1 启动台），每个产品仅装配本产品引擎、路由与专属 `/mcp/{kind}` 端点：

| 产品宿主 | 中文名 | 默认端口 | Streamable HTTP 端点 | 工具数 | 组成说明 |
| :--- | :--- | ---: | :--- | ---: | :--- |
| **`ExcelAgent`** | 智办表格 | `5181` | `http://127.0.0.1:5181/mcp/excel` | 16 | 4 共享 + 2 Skills + 10 Excel（`excel_write_table`、`excel_transform_range`、多光标聚焦等） |
| **`WordAgent`** | 智办文档 | `5182` | `http://127.0.0.1:5182/mcp/word` | 13 | 4 共享 + 2 Skills + 7 Word（原生修订、批注、查找替换、章节/表格插入等） |
| **`PdfAgent`** | 智办 PDF | `5183` | `http://127.0.0.1:5183/mcp/pdf` | 16 | 4 共享 + 2 Skills + 10 PDF（物理烘焙导出、页面管理/脱敏、AcroForm、表格提取、视觉读页） |
| **`PptAgent`** | 智办演示 | `5184` | `http://127.0.0.1:5184/mcp/ppt` | 17 | 4 共享 + 2 Skills + 11 PPT（母版建页、形状/媒体管理、表格与原生 OOXML 图表） |

> 提示：所有 4 个产品均支持 **Streamable HTTP** 与 **`--stdio` 代理**双传输模式；推荐仅绑定 `127.0.0.1` 处理敏感本地文档。

---

## 1. 独立启动对应产品宿主

在仓库根目录 `<repo-root>` 按需启动所需产品（可同时并行运行，互不冲突）：

```powershell
# 按需启动任意单个或多个独立产品
dotnet run --project src/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

若使用独立发布包（`node scripts/publish-products.mjs --product all` 或 `scripts/publish-local.ps1 -Product all`），可直接启动 `publish/<Product>/<Product>`（Windows 下为 `<Product>.exe`）：

```powershell
./publish/ExcelAgent/ExcelAgent --urls http://127.0.0.1:5181
./publish/WordAgent/WordAgent   --urls http://127.0.0.1:5182
./publish/PdfAgent/PdfAgent     --urls http://127.0.0.1:5183
./publish/PptAgent/PptAgent     --urls http://127.0.0.1:5184
```

---

## 2. 接入本地 MCP 网关（如 Magpie `localhost:3425`）

### 方式 A：Streamable HTTP 直连（推荐，按产品独立挂载）

```toml
[mcp.servers.office-excel]
transport = "http"
url = "http://127.0.0.1:5181/mcp/excel"
protocol_version = "2025-11-25"

[mcp.servers.office-word]
transport = "http"
url = "http://127.0.0.1:5182/mcp/word"
protocol_version = "2025-11-25"

[mcp.servers.office-pdf]
transport = "http"
url = "http://127.0.0.1:5183/mcp/pdf"
protocol_version = "2025-11-25"

[mcp.servers.office-ppt]
transport = "http"
url = "http://127.0.0.1:5184/mcp/ppt"
protocol_version = "2025-11-25"
```

### 方式 B：独立 `--stdio` 代理模式

以 `ExcelAgent` 为例（其余产品替换为 `WordAgent`/`PdfAgent`/`PptAgent` 及对应端口 `5182`/`5183`/`5184`）：

```toml
[mcp.servers.office-excel-stdio]
transport = "stdio"
command = "dotnet"
args = [
  "<repo-root>/src/ExcelAgent/bin/Debug/net10.0/ExcelAgent.dll",
  "--stdio",
  "--endpoint",
  "http://127.0.0.1:5181"
]
```

---

## 3. 接入 Cursor（`.cursor/mcp.json`）与 Claude Desktop（`claude_desktop_config.json`）

### Streamable HTTP 配置（推荐）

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

### `--stdio` 代理配置（以发布版二进制为例）

```json
{
  "mcpServers": {
    "office-excel": {
      "command": "<repo-root>/publish/ExcelAgent/ExcelAgent.exe",
      "args": ["--stdio", "--endpoint", "http://127.0.0.1:5181"]
    },
    "office-word": {
      "command": "<repo-root>/publish/WordAgent/WordAgent.exe",
      "args": ["--stdio", "--endpoint", "http://127.0.0.1:5182"]
    },
    "office-pdf": {
      "command": "<repo-root>/publish/PdfAgent/PdfAgent.exe",
      "args": ["--stdio", "--endpoint", "http://127.0.0.1:5183"]
    },
    "office-ppt": {
      "command": "<repo-root>/publish/PptAgent/PptAgent.exe",
      "args": ["--stdio", "--endpoint", "http://127.0.0.1:5184"]
    }
  }
}
```

> Linux / macOS 下将 `.exe` 去掉或改用 `"command": "dotnet"` 并将 `<Product>.dll` 作为 `args` 首项即可。

---

## 4. 真实 Agent 高频单文档实战验收清单

所有 4 个产品均采用统一的 **48px 极简顶部栏 + 右侧 4-Tab 上下文栏（AI 助手 / 版本线 LayerFS / 技能 Agent Skills / 动态光标 Presence）+ 底部悬浮重播胶囊（AI Motion Replay）**，逐产品验收要点如下：

1. **Agent Skills 渐进式披露（全部 4 产品通用）**：
   - 调用 `skill_list` 确认返回内置 Skill（`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`），再调用 `skill_load` 加载正文与 `references/` 文档；或在右侧 AI 助手输入 `/pdf-deep-analysis` 显式激活。
2. **`ExcelAgent`（`http://127.0.0.1:5181/`，全宽 Univer 工作区）**：
   - 在顶部栏导入真实 `.xlsx`，确认无 Word/PDF/PPT 资源加载，验证 `WorkbookComplexityGuard` 状态与只读锁定提示。
   - 让 Agent 调用 `excel_inspect_workbook` → `excel_write_table` / `excel_apply_edits` / `excel_transform_range` → `excel_audit_formulas`，配合 `workspace_focus_viewport` 在右侧 **动态光标 Presence** 标签与画布上观察多光标 HUD 及底部重播胶囊。
   - 触发删除行列（`excel_modify_structure`）时验证弹出 SEP-2322 人机审批卡片，点击「批准」后放行。
3. **`WordAgent`（`http://127.0.0.1:5182/`，左侧大纲 + 中央纸张排版 + 右侧 AI/批注）**：
   - 导入本地 `.docx`，验证左侧文档大纲跳转与中央纸张居中排版（最终态 / 修订态切换）。
   - 让 Agent 调用 `word_inspect_outline` → `word_propose_edit` → `word_manage_comments`，检查红删绿增渲染与右侧批注/审批卡片。
   - 在右侧 **版本线 LayerFS** 标签对比两个 Commit 的语义 Diff，点击历史节点验证 `.docx` 从冷轨回滚还原。
4. **`PdfAgent`（`http://127.0.0.1:5183/`，左侧缩略图/书签 + 轻量 PDF 操作条 + 高清阅读区）**：
   - 导入本地 `.pdf`，确认左侧缩略图/书签大纲、`IntersectionObserver` 懒渲染、可选中文本层与轻量 PDF 操作条。
   - 让 Agent 调用 `pdf_inspect_structure` → `pdf_read_pages` / `pdf_extract_tables` → `pdf_annotate_and_highlight`，以及 `pdf_inspect_forms`、`pdf_export_baked`、`pdf_manage_pages`（`redact` / 覆写会触发 SEP-2322 审批）。
5. **`PptAgent`（`http://127.0.0.1:5184/`，左侧幻灯片轨 + 16:9 舞台 + 底部演讲者备注 + 右侧版式体检）**：
   - 导入或新建 `.pptx`，确认左侧幻灯片轨、中央 16:9 舞台与底部演讲者备注协同联动。
   - 调用 `ppt_create_slide`、`ppt_manage_shapes`、`ppt_manage_media`、`ppt_manage_tables_and_charts` 与 `ppt_audit_layout`，验证样式继承、原生图表写入与版式体检提示；删除形状或 `clear_all` 会触发 SEP-2322 审批。

---

## 5. 自动化端到端冒烟验证

```powershell
# 验证单个产品的健康检查、安全响应头、/mcp/{kind} 隔离性与 --stdio 代理
node scripts/smoke-product.mjs --product excel
node scripts/smoke-product.mjs --product word
node scripts/smoke-product.mjs --product pdf
node scripts/smoke-product.mjs --product ppt

# 运行全仓自动化回归门禁（含单测 + 4 产品冒烟 + 发布包验证）
node scripts/regression-gate.mjs --with-publish
```
