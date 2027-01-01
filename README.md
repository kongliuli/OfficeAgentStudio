# Office Agent Studio · 智办 AI 办公套件

> **Local-first, model-agnostic Office Agent monorepo: unified `Studio.Core` + `Studio.Web.Core` foundation powering 4 completely independent products (`ExcelAgent`, `WordAgent`, `PdfAgent`, `PptAgent`), each with its own port, dedicated `/mcp/{kind}` endpoint, live AI motion replay, and LayerFS-style Office-Git time machine.**  
> **离线优先、模型无关的 AI 办公同仓架构：基于 `Studio.Core` + `Studio.Web.Core` 统一底座拆分 4 款完全独立产品（无 4 合 1 启动台），支持独立端口运行、专属 `/mcp/{kind}`（HTTP / `--stdio`）接入、实时 AI 动画演示与过程重播及类 LayerFS 分层版本线。**

<p align="center">
  <img src="docs/media/studio-demo.gif" alt="Office Agent Studio Demo Animation" width="92%" />
</p>

<p align="center">
  <em>智办表格 AI Ghost Pointer 实时动画与底部重播胶囊 → LayerFS 分层版本线 → 智办文档纸张排版与原生修订</em>
</p>

---

## 架构概览 / Architecture（同仓统一底座 + 4 独立产品）

项目已从旧版 4 合 1 启动台拆分为**同仓统一底座 + 4 个完全独立产品**架构，彻底移除 4 合 1 启动台，支持单产品独立启动、独立 MCP 接入与独立构建发布：

- **后端统一底座（`Studio.Core`）**：沉淀 `GitEngine`（SQLite 热轨快照 + 原生 Git 冷轨归档）、`Security`（路径边界/OOXML 安全/SEP-2322 审批闸门）、`Skills`（渐进式披露技能引擎）、`Bridge`（Canvas RPC & 多光标注册表）、`Observability`、`OpenAiAgentService`、`StdioMcpProxy`，并通过 `IMcpToolModule` 插件机制按产品按需装配工具。
- **前端统一底座（`Studio.Web.Core`）**：零构建原生 ES Modules、严格 CSP（禁止内联事件处理器）、双语 `i18n.js`（简体中文 / English）与统一 Design Tokens。采用 **48px 极简顶部栏 + 右侧统一 4-Tab 上下文栏（AI 助手 / 版本线 LayerFS / 技能 Agent Skills / 动态光标 Presence）+ 底部悬浮重播胶囊（AI Motion Replay）**，彻底消除多浮层遮挡画布问题。
- **4 款完全独立产品宿主与专属工作台**：

| 产品 | 中文名 | 默认端口 | 专属 MCP 端点 | MCP 工具数 | 专属工作台 UI 布局 |
| :--- | :--- | ---: | :--- | ---: | :--- |
| **`ExcelAgent`** | **智办表格** | `5181` | `/mcp/excel` | 16 | 全宽 Univer 表格工作区（剥离 Word/PDF/PPT 资源）+ 右侧 4-Tab 上下文栏 |
| **`WordAgent`** | **智办文档** | `5182` | `/mcp/word` | 13 | 左侧文档大纲 + 中央纸张居中排版（最终态 / 修订态切换）+ 右侧 AI 与批注栏 |
| **`PdfAgent`** | **智办 PDF** | `5183` | `/mcp/pdf` | 16 | 左侧缩略图/书签大纲 + 轻量 PDF 操作条 + 中央高清阅读区（懒渲染/可选中文本层）+ 右侧 AI 栏 |
| **`PptAgent`** | **智办演示** | `5184` | `/mcp/ppt` | 17 | 左侧幻灯片轨 + 中央 16:9 舞台 + 底部演讲者备注 + 右侧 AI 与版式体检栏 |

---

## 核心特性 / Highlights

- **严格隔离的 4 产品独立宿主**：每个产品后端仅装配本产品引擎、HTTP 路由与专属 `/mcp/{kind}` 端点（共享基础工具 + Skills 工具 + 本产品工具），互不泄漏跨格式工具与前端静态资源。
- **多 Agent 并发光标 HUD & 底部重播胶囊**：AI 操作文档时伴随可视化光标漫游、选区高亮框与涟漪脉冲，支持多 Agent 并发光标注册表（`/api/canvas/cursors`）、跳转/跟随与 TTL 自动淡出；每次完整对话任务合并为 **1 个完整版本层**，通过底部悬浮重播胶囊随时支持 0.5x / 1x / 2x 逐帧重播。
- **Agent Skills 渐进式披露引擎**：兼容 `SKILL.md` 标准，内置 4 套领域 Skill（`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`），支持右侧 4-Tab 面板中的 Skills 标签页浏览、L1 目录注入与 `/skill-name` 显式激活，并通过 `skill_list` / `skill_load` 暴露给全部产品 MCP 端点。
- **类 LayerFS 分层 Git 拓扑线**：热轨 SQLite（增量补丁 + Base/Delta 分层）+ 冷轨原生 Git（OOXML 规范化归档），SVG 彩色泳道与贝塞尔分叉线可视化展示，支持悬停高亮依赖链、任意节点分叉、对比与四格式统一回滚。
- **深度 Office 引擎能力（44 个 MCP 工具）**：
  - **`ExcelAgent`（`/mcp/excel`，16 工具）**：含批量建表 `excel_write_table`、区域变换 `excel_transform_range`、公式环检测与多光标聚焦。
  - **`WordAgent`（`/mcp/word`，13 工具）**：含原生修订态批量替换 `word_search_and_replace`、章节/表格插入 `word_insert_structure` 与批注审批。
  - **`PdfAgent`（`/mcp/pdf`，16 工具）**：含 PDFsharp 物理烘焙导出 `pdf_export_baked`、页面合并/拆分/旋转/水印/不可逆脱敏 `pdf_manage_pages`、AcroForm 读写、XY-Cut 双栏与表格 Markdown 提取及视觉读页 `pdf_render_page_image`。
  - **`PptAgent`（`/mcp/ppt`，17 工具）**：含 Theme/Master/Layout 样式继承、递归 `GroupShape` 编辑、母版建页 `ppt_create_slide`、形状/媒体管理与原生 OOXML 表格和图表。
- **零构建双语 UI & 企业级安全基线**：原生 HTML/CSS/JS + 严格 CSP，一键无刷新切换 **简体中文 / English**，内置路径边界防穿越、OOXML 压缩包限额、PDF 隐藏文本告警与高危操作人机审批闸门（SEP-2322）。

---

## 界面预览 / Screenshots

| AI 操作动画与重播（Motion Replay） | LayerFS 分层版本线（Version Graph） | 多格式专业工作台 |
| :---: | :---: | :---: |
| ![Motion Replay](docs/media/excel-motion-replay.png) | ![LayerFS](docs/media/layerfs-history.png) | ![Studio Preview](docs/media/launcher.png) |

---

## 快速启动 / Quick Start

> 环境要求：.NET 10 SDK、Git（用于冷轨归档）、Node.js 20+（用于自动化回归与冒烟脚本）

按需启动任意单个或多个独立产品（纯离线，零前端构建）：

```powershell
# 智办表格 ExcelAgent (默认端口 5181)
dotnet run --project src/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181

# 智办文档 WordAgent (默认端口 5182)
dotnet run --project src/WordAgent/WordAgent.csproj --urls http://127.0.0.1:5182

# 智办 PDF PdfAgent (默认端口 5183)
dotnet run --project src/PdfAgent/PdfAgent.csproj --urls http://127.0.0.1:5183

# 智办演示 PptAgent (默认端口 5184)
dotnet run --project src/PptAgent/PptAgent.csproj --urls http://127.0.0.1:5184
```

打开浏览器直接访问对应产品工作台（右上角支持一键切换 `EN / 中文` 与 **⚙ 模型设置**，配置仅保存在本地浏览器）：
- **智办表格**：`http://127.0.0.1:5181/`
- **智办文档**：`http://127.0.0.1:5182/`
- **智办 PDF**：`http://127.0.0.1:5183/`
- **智办演示**：`http://127.0.0.1:5184/`

> **过渡兼容说明**：若在合并前的 `Studio.Host` 分支运行，各脚本会自动探测并兼容回退至 `src/Studio.Host/Studio.Host.csproj`。

---

## 外部 Agent 接入独立 MCP 套件

支持 Claude Desktop、Cursor、Antigravity 等任意 MCP 客户端按需挂载单个或多个独立产品端点（Streamable HTTP）：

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

也支持单产品独立 `--stdio` 代理接入（例如 `ExcelAgent --stdio --endpoint http://127.0.0.1:5181`），完整配置与实战验收清单见 [`docs/agent-integration.md`](docs/agent-integration.md)。

---

## 构建发布与自动化回归门禁 / Build, Publish & Verification

```powershell
# 1. 全仓统一自动化回归门禁（脚本语法检查 + dotnet test + 前端单测 + 4 产品 HTTP/MCP/stdio 冒烟）
node scripts/regression-gate.mjs

# 2. 含发布包校验的完整回归门禁
node scripts/regression-gate.mjs --with-publish

# 3. 单产品独立冒烟（支持 excel | word | pdf | ppt | all，支持 --dry-run / --published）
node scripts/smoke-product.mjs --product excel
node scripts/smoke-product.mjs --product all --dry-run

# 4. 跨平台独立发布（支持单产品或全部 4 产品输出至 publish/<Product>/）
node scripts/publish-products.mjs --product all
# 或在 Windows PowerShell 下：
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1 -Product all
node scripts/smoke-published.mjs
```

也可按需单独执行底层单元测试：

```powershell
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
```

## License

MIT
