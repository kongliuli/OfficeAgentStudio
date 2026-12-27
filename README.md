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
- **AI Ghost Pointer 动画 & 真实逐帧重播**：AI 操作文档时伴随可视化光标漫游与涟漪脉冲，保持原画面与原大小不晃动；每次完整对话任务合并为 **1 个完整版本层** 并附带中文/英文小总结，随时支持 0.5x / 1x / 2x 逐帧重播。
- **类 LayerFS 分层 Git 拓扑线**：热轨 SQLite（增量补丁 + Base/Delta 分层）+ 冷轨原生 Git（OOXML 规范化归档），SVG 彩色泳道与贝塞尔分叉线可视化展示，支持悬停高亮依赖链、任意节点分叉、对比与四格式统一回滚。
- **按四套件独立开放的 MCP 宿主（32 个工具）**：支持 Streamable HTTP 与 `--stdio` 双传输模式，对外提供 4 个严格隔离的独立套件端点：
  - `/mcp/excel`（12 工具：4 共享 + 8 表格，含条件筛选聚合 `excel_query_and_aggregate`、批量查找替换 `excel_search_and_replace`）
  - `/mcp/word`（11 工具：4 共享 + 7 文档，含修订态批量替换 `word_search_and_replace`、章节/表格插入 `word_insert_structure`）
  - `/mcp/pdf`（10 工具：4 共享 + 6 PDF，含防注入全文检索 `pdf_search_text`、坐标聚类表格提取 `pdf_extract_tables`）
  - `/mcp/ppt`（11 工具：4 共享 + 7 演示，含多页批量摘要 `ppt_read_slides_batch`、全稿查找替换 `ppt_search_and_replace`）
  - `/mcp`（保留全量 32 工具动态兼容入口）
- **极速大文件导入 & 高保真渲染**：零拷贝流式落盘 + 后台异步冷轨归档 + PPT 媒体一次性解包无锁缓存（22 MB / 90 图商业 PPTX 实测 0.4s 导入）；PPT 画布采用 CSS `cqw` 矢量等比字号缩放与无裁切文本框还原。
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

## 自动化测试 / Verification

```powershell
# 运行全部 33 项 xUnit 单元测试（Core / Word / PDF / PPT / 安全加固 / 增量 MCP Phase 1）
dotnet test OfficeAgentStudio.sln --nologo
```

## License

MIT

