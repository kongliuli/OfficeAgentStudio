# Office Agent Studio · 智办 AI 办公套件

> **Local-first, model-agnostic Office Agent workbench with live AI motion replay, LayerFS-style Office-Git time machine, and 4 isolated MCP suite endpoints.**  
> **离线优先、模型无关的 AI 办公套件：支持实时 AI 动画演示与过程重播、类 LayerFS 分层版本线、四款独立 Office 应用与 4 个独立 MCP 套件端点。**

<p align="center">
  <img src="docs/media/studio-demo.gif" alt="Office Agent Studio Demo Animation" width="92%" />
</p>

<p align="center">
  <em>启动台双语切换 → 智办表格 → AI Ghost Pointer 实时动画与重播控制条 → LayerFS 分层版本线 → 智办文档原生修订</em>
</p>

---

## 核心特性 / Highlights

- **四款独立轻量应用（默认零关联）**：独立启动台 `/` 分别进入 **智办表格**（`?app=excel`）、**智办文档**（`?app=word`）、**智办 PDF**（`?app=pdf`）、**智办演示**（`?app=ppt`），各自拥有独立文档列表、独立 AI 上下文与独立版本线，面向非专业用户，桌面零代码/零哈希干扰。
- **多 Agent 并发光标 HUD & 真实逐帧重播**：AI 操作文档时伴随可视化光标漫游、选区高亮框与涟漪脉冲，支持多 Agent 并发光标注册表（`/api/canvas/cursors`）、跳转/跟随与 TTL 自动淡出；每次完整对话任务合并为 **1 个完整版本层** 并附带中文/英文小总结，随时支持 0.5x / 1x / 2x 逐帧重播。
- **Agent Skills 渐进式披露引擎（共 13 套）**：兼容 `SKILL.md` 标准，内置 **7** 套领域 Skill（`excel-sheet-organizer`、`word-contract-redline`、`word-report-formatter`、`pdf-deep-analysis`、`pdf-contract-review`、`ppt-deck-builder`、`ppt-polish-and-audit`），并默认通过 `Studio:ExternalSkillDirs` 挂载 **6** 套 GitHub 高星开源 Office Skill（来自 `anthropics/skills` 213k★ 的 `xlsx`/`docx`/`pptx`/`pdf`/`doc-coauthoring` 与 `ComposioHQ/awesome-claude-skills` 82k★ 的 `invoice-organizer`，见 `src/Studio.Host/Skills/community/UPSTREAM.md`）；支持前端 Skills 面板浏览、L1 目录注入、`/skill-name` 显式激活与 `skill_list` / `skill_load` 全端点暴露。
- **类 LayerFS 分层 Git 拓扑线**：热轨 SQLite（增量补丁 + Base/Delta 分层）+ 冷轨原生 Git（OOXML 规范化归档），SVG 彩色泳道与贝塞尔分叉线可视化展示，支持悬停高亮依赖链、任意节点分叉、对比与四格式统一回滚。
- **按四套件独立开放的 MCP 宿主（48 个工具）**：支持 Streamable HTTP 与 `--stdio` 双传输模式，对外提供 4 个严格隔离的独立套件端点：
  - `/mcp/excel`（16 工具：4 共享 + 2 Skills + 10 表格，含批量建表 `excel_write_table`、区域变换 `excel_transform_range`、公式环检测与多光标聚焦）
  - `/mcp/word`（17 工具：4 共享 + 2 Skills + 11 文档，含排版/列表样式 `word_format_blocks`、表格深度 CRUD/合并 `word_manage_table`、页眉页脚/页面设置/批注回复删除/Markdown 导出 `word_manage_sections` 与图片嵌入 `word_insert_media`）
  - `/mcp/pdf`（16 工具：4 共享 + 2 Skills + 10 PDF，含 PDFsharp 物理烘焙导出、页面合并/拆分/旋转/水印/脱敏、AcroForm 读写、XY-Cut 双栏与表格 Markdown 提取及视觉读页）
  - `/mcp/ppt`（17 工具：4 共享 + 2 Skills + 11 演示，含 Theme/Master 样式继承、递归 `GroupShape` 编辑、母版建页、形状/媒体管理与原生 OOXML 图表表格）
  - `/mcp`（保留全量 48 工具动态兼容入口）
- **极速大文件导入 & 高保真渲染**：零拷贝流式落盘 + 后台异步冷轨归档 + PPT 媒体一次性解包无锁缓存（22 MB / 90 图商业 PPTX 实测 0.4s 导入）；PPT 画布采用 CSS `cqw` 矢量等比字号缩放与无裁切文本框还原；PDF 阅读器支持 `IntersectionObserver` 懒渲染、可选中文本层与书签大纲导航。
- **Google Material 3 极简浅色 UI & 中英双语 i18n**：零构建原生 HTML/CSS/JS，一键无刷新切换 **简体中文 / English**，内置 Markdown 表格渲染与安全审批闸门（SEP-2322）。

---

## 界面预览 / Screenshots

| 独立应用启动台（Launcher） | AI 操作动画与重播（Motion Replay） | LayerFS 分层版本线（Version Graph） |
| :---: | :---: | :---: |
| ![Launcher](docs/media/launcher.png) | ![Motion Replay](docs/media/excel-motion-replay.png) | ![LayerFS](docs/media/layerfs-history.png) |

---

## 快速启动 / Quick Start

> 环境要求：.NET 10 SDK、Git（用于冷轨归档）

```powershell
# 启动本地工作台（纯离线，零前端构建）
dotnet run --project src/Studio.Host/Studio.Host.csproj --urls http://127.0.0.1:5180
```

打开浏览器访问：
- **独立应用启动台**：`http://127.0.0.1:5180/`（右上角支持一键切换 `EN / 中文`）
- **智办表格**：`http://127.0.0.1:5180/?app=excel`
- **智办文档**：`http://127.0.0.1:5180/?app=word`
- **智办 PDF**：`http://127.0.0.1:5180/?app=pdf`
- **智办演示**：`http://127.0.0.1:5180/?app=ppt`

点击右上角 **⚙ 模型设置** 填入任意 OpenAI 兼容接口（本地 Ollama / DeepSeek / OpenAI / 硅基流动等）即可开始对话，配置仅保存在本地浏览器。

---

## 外部 Agent 接入独立 MCP 套件

支持 Claude Desktop、Cursor、Antigravity 等任意 MCP 客户端按需只挂载单个套件端点：

```json
{
  "mcpServers": {
    "office-excel": { "url": "http://127.0.0.1:5180/mcp/excel" },
    "office-word":  { "url": "http://127.0.0.1:5180/mcp/word" },
    "office-pdf":   { "url": "http://127.0.0.1:5180/mcp/pdf" },
    "office-ppt":   { "url": "http://127.0.0.1:5180/mcp/ppt" }
  }
}
```

完整接入文档与 `--stdio` 代理用法见 [`docs/agent-integration.md`](docs/agent-integration.md)。

---

## 独立单品后端宿主 / Independent Product Hosts

除一体化 `Studio.Host` 外，解决方案还提供 **4 个严格隔离的独立 .NET 10 后端可执行项目**（各自仅注册本品引擎/存储、HTTP 路由、内置 Skill 与单一 `/mcp/{kind}` 端点，可并行独立运行与发布）：

| 产品项目 | 默认地址 | MCP 端点 | 默认数据目录 | 内置 Skill | 独立发布脚本 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `src/Products/ExcelAgent` | `http://127.0.0.1:5181` | `/mcp/excel` (16 工具) | `.officegit-excel` | `excel-sheet-organizer` | `scripts/publish-excel.ps1` |
| `src/Products/WordAgent` | `http://127.0.0.1:5182` | `/mcp/word` (17 工具，含 `WordDeepEngine`) | `.officegit-word` | `word-contract-redline`, `word-report-formatter` | `scripts/publish-word.ps1` |
| `src/Products/PdfAgent` | `http://127.0.0.1:5183` | `/mcp/pdf` (16 工具) | `.officegit-pdf` | `pdf-contract-review`, `pdf-deep-analysis` | `scripts/publish-pdf.ps1` |
| `src/Products/PptAgent` | `http://127.0.0.1:5184` | `/mcp/ppt` (17 工具) | `.officegit-ppt` | `ppt-deck-builder`, `ppt-polish-and-audit` | `scripts/publish-ppt.ps1` |

```powershell
# 示例：独立启动 WordAgent 或使用其 --stdio MCP 代理
dotnet run --project src/Products/WordAgent/WordAgent.csproj
dotnet run --project src/Products/WordAgent/WordAgent.csproj -- --stdio --endpoint http://127.0.0.1:5182
```

---

## 自动化测试 / Verification

```powershell
# 运行全部 71 项 xUnit 单元测试（Core / Word 深度 / PDF / PPT / Skills 含外部挂载 / Excel 多光标 / 安全加固 / 四单品隔离）
dotnet test OfficeAgentStudio.sln --nologo
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

## License

MIT

