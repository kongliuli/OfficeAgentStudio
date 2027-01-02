# Office Agent Studio (`v2.1.0`) · 智办 AI 办公套件

> **Local-first, model-agnostic Office Agent workbench with `WordDeepEngine`, `ExcelWorkbookAnalyzer`, 56 MCP tools, 15 Agent Skills, live AI motion replay, and LayerFS-style Office-Git time machine.**  
> **离线优先、模型无关的 AI 办公套件（`v2.1.0`）：提供 `WordDeepEngine`、`ExcelWorkbookAnalyzer`、56 个 MCP 工具、15 套 Agent Skills、实时 AI 动画演示与公式溯源重播、类 LayerFS 分层版本线，以及面向四款独立产品的隔离 MCP 宿主。**

<p align="center">
  <img src="docs/media/studio-demo.gif" alt="Office Agent Studio Demo Animation" width="92%" />
</p>

<p align="center">
  <em>双语切换 → 智办表格 → AI Ghost Pointer 实时动画与浮动重播胶囊 → LayerFS 分层版本线 → 智办文档深度排版与原生修订</em>
</p>

---

## 四款独立产品架构 / 4-Product Architecture

`OfficeAgentStudio` 采用同仓四产品解耦架构，共享统一后端核心（`Studio.Core`）与零构建原生 ES Module 前端核心（`Studio.Web.Core`），不再依赖四合一启动台门户：

| 独立产品 | 文档类型 | 默认端口 | 独立 MCP 端点 | MCP 工具数 | 核心工作台能力 |
| :--- | :--- | ---: | :--- | ---: | :--- |
| **ExcelAgent**（智办表格） | `.xlsx` | `5181` | `/mcp/excel` | **19** | 跨表引用图谱 `excel_analyze_cross_sheet_refs`、公式根因排错 `excel_debug_formula`、原生公式动态透视表 `excel_create_pivot_summary`、多区域高亮与公式溯源动画、批量建表/区域变换 |
| **WordAgent**（智办文档） | `.docx` | `5182` | `/mcp/word` | **17** | `WordDeepEngine` 深度排版/原生列表、大纲拖拽/键盘重排、批注 AI 采纳/改写与回复删除、模板 `{{placeholder}}` 单份填充与批量套打、表格 CRUD 与单元格合并、页眉页脚/页面设置、图片嵌入、Markdown 导出、三栏文档工作台 |
| **PdfAgent**（智办 PDF） | `.pdf` | `5183` | `/mcp/pdf` | **19** | PDFsharp 物理烘焙导出、页面合并/拆分/旋转/水印/不可逆脱敏、多文档差异对比、扫描件版面分析与视觉读页增强、AcroForm 单份/批量自动填报与扁平化、XY-Cut 双栏与表格提取、懒渲染阅读器 |
| **PptAgent**（智办演示） | `.pptx` | `5184` | `/mcp/ppt` | **19** | Theme/Master/Layout 样式继承、母版一键换肤 `ppt_manage_theme`、演讲者模式（双计时器+提词器）、大纲一键成稿 `ppt_generate_deck_from_outline`、形状/媒体、表格与原生 OOXML 图表 |

- **极简单产品工作台 UI**：每个产品采用统一 **48px 极简顶栏** + 专注文档主画布 + **右侧 4-Tab 上下文面板**（收敛 LayerFS 分层版本图谱、多光标在线态、AI 过程重播、Agent Skills）+ **浮动 AI 重播胶囊**，坚持零构建原生 ES Module、严格 CSP（零内联事件处理器）与中英双语 i18n。
- **四产品独立宿主与兼容宿主**：4 个独立产品宿主（`src/Products/ExcelAgent:5181`、`WordAgent:5182`、`PdfAgent:5183`、`PptAgent:5184`）已全部合入 `main`，各自默认提供独立前端工作台（`/` 与 `/{kind}`）及隔离的 `/mcp/{kind}` 端点；同时保留一体化兼容宿主 `src/Studio.Host`（默认端口 `5180`，提供 `/excel`、`/word`、`/pdf`、`/ppt`、全部 4 个隔离端点与全量兼容入口 `/mcp` 共 **56** 工具）。

---

## 核心特性 / Highlights (`v2.1.0`)

- **56 个 MCP 工具与严格套件隔离**：支持 Streamable HTTP 与 `--stdio` 双传输模式，每款产品仅暴露 `4 共享 + 2 Skills + 专属格式工具`：
  - `/mcp/excel`（**19** 工具）、`/mcp/word`（**17** 工具）、`/mcp/pdf`（**19** 工具）、`/mcp/ppt`（**19** 工具），兼容入口 `/mcp`（**56** 工具）。
- **Agent Skills 渐进式披露引擎（共 15 套）**：兼容 `SKILL.md` 标准，内置 **9** 套领域 Skill（`excel-sheet-organizer`、`excel-formula-and-pivot-analyst`、`word-contract-redline`、`word-report-formatter`、`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`、`ppt-outline-to-deck`），并默认通过 `Studio:ExternalSkillDirs` 挂载 **6** 套开源社区 Skill（`xlsx`、`docx`、`pptx`、`pdf`、`doc-coauthoring`、`invoice-organizer`，见 `src/Studio.Core/Skills/community/UPSTREAM.md`）；支持 L1 目录注入、`/skill-name` 显式激活与 `skill_list` / `skill_load` 全端点暴露。
- **流式 AI 对话与本地 Skill 可视化 CRUD**：内置 `Studio.Core` SSE 流式对话，并支持前端本地 `SKILL.md` 可视化 CRUD、快捷触发与 MCP 暴露开关配置。
- **多 Agent 并发光标 HUD & 浮动重播胶囊**：AI 操作文档时伴随可视化光标漫游、选区高亮框与涟漪脉冲，支持 `/api/canvas/cursors` 多光标注册、跟随跳转与 0.5x / 1x / 2x 逐帧重播。
- **类 LayerFS 分层 Git 拓扑线**：热轨 SQLite（增量补丁 + Base/Delta 分层）+ 冷轨原生 Git（OOXML 规范化归档），支持悬停高亮依赖链、任意节点分叉、语义对比与四格式统一回滚。
- **安全与审批基线**：路径穿越与保留文件名校验（`DocumentIdGuard`）、有界 OOXML 解压与 XML 实体防护、PDF 隐藏文本提示词注入告警，以及高危破坏性操作（删表、删块、脱敏、清空形状等）的 SEP-2322 单次审批闸门。

---

## 界面预览 / Screenshots

| 应用入口与工作台 | AI 操作动画与重播（Motion Replay） | LayerFS 分层版本线（Version Graph） |
| :---: | :---: | :---: |
| ![Launcher](docs/media/launcher.png) | ![Motion Replay](docs/media/excel-motion-replay.png) | ![LayerFS](docs/media/layerfs-history.png) |

---

## 快速启动 / Quick Start

> 环境要求：.NET 10 SDK、Git（用于冷轨归档）、Node.js 22+（用于自动化回归门禁与冒烟脚本）。无需任何前端构建步骤。

### 当前 `main` 分支启动（`Studio.Host` 统一宿主）

```bash
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

打开浏览器访问：
- **智办表格**：`http://127.0.0.1:5180/excel`
- **智办文档**：`http://127.0.0.1:5180/word`
- **智办 PDF**：`http://127.0.0.1:5180/pdf`
- **智办演示**：`http://127.0.0.1:5180/ppt`

### 四产品独立宿主启动（`src/Products/*`）

```bash
dotnet run --project src/Products/ExcelAgent/ExcelAgent.csproj --urls http://127.0.0.1:5181
dotnet run --project src/Products/WordAgent/WordAgent.csproj   --urls http://127.0.0.1:5182
dotnet run --project src/Products/PdfAgent/PdfAgent.csproj     --urls http://127.0.0.1:5183
dotnet run --project src/Products/PptAgent/PptAgent.csproj     --urls http://127.0.0.1:5184
```

点击顶栏 **⚙ 模型设置** 填入任意 OpenAI 兼容接口（本地 Ollama / DeepSeek / OpenAI 等）即可开始对话，配置仅保存在本地浏览器。

---

## 外部 Agent 接入独立 MCP 套件

支持 Claude Desktop、Cursor、Magpie、Antigravity 等任意 MCP 客户端按需挂载单个产品端点。

**四产品独立端口配置（`5181`–`5184`）**：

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

> 若当前运行的是 `main` 分支的 `Studio.Host`（端口 `5180`），将上述端口替换为 `5180` 即可（`/mcp/excel`、`/mcp/word`、`/mcp/pdf`、`/mcp/ppt` 与 `/mcp` 均已就绪）。完整接入与 `--stdio` 代理配置见 [`docs/agent-integration.md`](docs/agent-integration.md)。

---

## 独立单品后端宿主与自动化回归门禁 / Hosts & Verification

除一体化 `Studio.Host`（`5180`）外，解决方案还提供 **4 个严格隔离的独立 .NET 10 后端可执行项目**（各自仅注册本品引擎/存储、HTTP 路由、内置 Skill 与单一 `/mcp/{kind}` 端点，可并行独立运行与发布）：

| 产品项目 | 默认地址 | MCP 端点 | 默认数据目录 | 内置 Skill | 独立发布脚本 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `src/Products/ExcelAgent` | `http://127.0.0.1:5181` | `/mcp/excel` (19 工具) | `.officegit-excel` | `excel-sheet-organizer`, `excel-formula-and-pivot-analyst` | `scripts/publish-excel.ps1` |
| `src/Products/WordAgent` | `http://127.0.0.1:5182` | `/mcp/word` (17 工具，含 `WordDeepEngine`) | `.officegit-word` | `word-contract-redline`, `word-report-formatter` | `scripts/publish-word.ps1` |
| `src/Products/PdfAgent` | `http://127.0.0.1:5183` | `/mcp/pdf` (19 工具) | `.officegit-pdf` | `pdf-contract-review`, `pdf-deep-analysis` | `scripts/publish-pdf.ps1` |
| `src/Products/PptAgent` | `http://127.0.0.1:5184` | `/mcp/ppt` (19 工具) | `.officegit-ppt` | `ppt-deck-builder`, `ppt-polish-and-audit`, `ppt-outline-to-deck` | `scripts/publish-ppt.ps1` |

```bash
# 一键跨平台回归门禁（文档同步与硬编码路径检查 + 106 项 xUnit + 12 项 WebCore 静态审计 + 17 项 Excel Bridge 单测 + stdio 代理 + 发布与四产品冒烟）
node scripts/regression-gate.mjs --clean

# 或按步骤独立执行：
dotnet test OfficeAgentStudio.sln --nologo
node src/Studio.Web.Core/tests/static-audit.test.mjs
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
node scripts/publish-products.mjs
node scripts/smoke-product.mjs --product all
node scripts/smoke-published.mjs
```

详细操作与 Windows PowerShell 发布命令见 [`docs/QUICKSTART.md`](docs/QUICKSTART.md)。

## License

MIT
