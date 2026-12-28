# OfficeAgentStudio v2.0 并发开发规划

> 状态：**已全部落地并通过验证（v2.0.0）** — 实际落地 MCP 工具共 **44** 个（基线 32 + 前置 Excel 深化 2 + v2.0 新增 10），`OfficeAgentStudio.sln` **59/59** xUnit 测试通过。  
> 基线分支：`main`（commit `a035b76`）  
> 文档定位：供后续多 Git Worktree / 多 Agent 并发开发直接按任务书执行（以下为初始规划存档，工具总数差异说明见顶部）

---

## 1. 背景与目标

### 1.1 v1.0 现有基线

- **技术栈**：.NET 10 Web 宿主（`src/Studio.Host`）+ 零构建原生 ES Module 前端（`src/Studio.Host/wwwroot`）+ SQLite 热轨快照（`hot.db`）+ 原生 Git 冷轨 OOXML 归档（`cold-repo`）。
- **MCP 能力**：共注册 **32 个 MCP 工具**，对外提供 `/mcp/excel`（12）、`/mcp/word`（11）、`/mcp/pdf`（10）、`/mcp/ppt`（11）四个独立套件端点及 `/mcp` 全量兼容入口，同时支持 `--stdio` 代理。
- **验证基线**：`OfficeAgentStudio.sln` 下现有 **33 项 xUnit 测试**通过；支持 `scripts/publish-local.ps1` 与 `scripts/smoke-published.mjs` 离线单目录发布冒烟。

### 1.2 v2.0 三大深化目标

| 轨道 | 目标 | 核心价值 |
| :--- | :--- | :--- |
| **Track 1：Agent Skills 底座** | 引入兼容 `SKILL.md` 标准的声明式 Skill 引擎，覆盖内置 Chat Agent 与外部 MCP 端点 | 让现有工具及后续新增工具具备可复用、可扩展的 SOP 编排能力 |
| **Track 2：PPT 深度引擎** | 修复分组编辑/样式继承/富文本丢失，补齐新建页、形状、图片、表格与原生图表创作能力 | 从“改字工具”升级为高保真 PPT 设计与审校引擎 |
| **Track 3：PDF 物理读写与版面** | 接入物理 PDF 写回与冷轨归档，升级页面工程、双栏/线框表格抽取、视觉读页与前端懒渲染 | 从“旁路高亮阅读器”升级为真 PDF 办公工作台 |

---

## 2. 现状源码诊断与核心缺口

### 2.1 PDF 现状与短板

- [`src/Studio.Host/Adapters/Pdf/PdfDocumentStore.cs`](../src/Studio.Host/Adapters/Pdf/PdfDocumentStore.cs)
  - `AddHighlightOrAnnotationAsync`、`FillFormOrOrganizeAsync`（`fill_form` / `reorder_pages` / `extract_pages`）目前仅写入旁路 `{documentId}.overlay.json` 与热轨 SQLite，**下载 `.pdf` 拿到的仍是原文件**，未接入物理 PDF 写回与 `NativeGitColdRepository` 冷轨归档。
  - 缺少多文件合并、按页码/书签拆分、页面旋转、水印与不可逆涂黑脱敏（Redaction），以及真实 AcroForm 字段读取与回填能力。
- [`src/Studio.Host/Adapters/Pdf/PdfPigInspector.cs`](../src/Studio.Host/Adapters/Pdf/PdfPigInspector.cs)
  - `ExtractTables` 仅按行内横向间距 `> 14.0pt` 切列，面对双栏论文、无线框财报、合并单元格和跨页表容易错列。
  - 面对扫描件或复杂图表页，缺少向多模态 Agent 提供页面/区域图像快照的通道。
- [`src/Studio.Host/wwwroot/adapters/pdf-viewer.js`](../src/Studio.Host/wwwroot/adapters/pdf-viewer.js)
  - `renderPagesWithPdfium` 一次性把全部页面渲染到 Canvas，百页级文档易卡顿或触发 PDFium WASM OOM。
  - 缺少透明文本选择层（不支持划词复制/选中高亮）、书签大纲导航栏，以及已有高亮批注的编辑/删除交互。

### 2.2 PPT 现状与短板

- [`src/Studio.Host/Adapters/Ppt/OpenXmlPptEngine.cs`](../src/Studio.Host/Adapters/Ppt/OpenXmlPptEngine.cs)
  - **分组形状“可读不可改”**：读取路径 `CollectElementsRecursive` 会递归展开 `P.GroupShape` 并做 `GroupAffine` 仿射变换，但写入定位 `LocateShapeById` 仅遍历顶层 `shapeTree.ChildElements`，商业模板中分组内文本框编辑会直接报错。
  - **富文本与版式继承丢失**：`UpdateShapeText` 直接清空全部 `A.Paragraph` 并用首段首个 `A.RunProperties` 覆盖，导致项目符号（Bullets）、多级缩进、局部高亮色和超链接丢失。
  - 样式提取未解析 `ThemePart`（`ColorScheme` / `FontScheme`）、`SchemeColor` + 亮度变换（`lumMod` / `lumOff`），也未处理 `SlideLayout` → `SlideMaster` 占位符的坐标/字号/颜色继承。
  - 缺少按 `SlideLayout` 新建页、形状增删移缩放/改样式、插图/换图、表格行列编辑与新建表、以及原生 Chart XML 柱/折/饼图读写能力。
- [`src/Studio.Host/Adapters/Ppt/PptDocumentStore.cs`](../src/Studio.Host/Adapters/Ppt/PptDocumentStore.cs)
  - 已具备 `.media-cache` 无锁解包缓存与 `_projectionCache`，后续新增写操作需确保统一使缓存失效并同步冷热双轨。
- [`src/Studio.Host/wwwroot/adapters/ppt-viewer.js`](../src/Studio.Host/wwwroot/adapters/ppt-viewer.js)
  - 当前为投影 DOM 画布（`cqw` 字号缩放），尚不支持项目符号、主题色/圆角卡片还原、形状拖拽移动/缩放及双栏备注编辑。

### 2.3 Agent 与 Skills 现状与短板

- [`src/Studio.Host/Agent/OpenAiAgentService.cs`](../src/Studio.Host/Agent/OpenAiAgentService.cs)
  - `BuildSystemPrompt` 为硬编码静态模板，无法按任务按需注入领域 SOP。
  - `MaxToolRounds` 固定为 `8`，对于“先读取大纲 → 多页规划/生成 → 排版审计 → 自动修正”等复杂多步任务明显不足。
- [`src/Studio.Host/Mcp/McpToolRegistry.cs`](../src/Studio.Host/Mcp/McpToolRegistry.cs) 与 [`src/Studio.Host/Mcp/StudioMcpToolExecutor.cs`](../src/Studio.Host/Mcp/StudioMcpToolExecutor.cs)
  - 工具清单为静态 JSON 定义，无声明式 Skill 发现、按需加载（Progressive Disclosure）及 MCP `Resources` / `Prompts` 暴露机制。

---

## 3. 并发拓扑与分支规划

采用 **「Wave 0 串行解耦 → Wave 1 三路独立 Worktree 并发 → Wave 2 串行轻汇合」** 拓扑，保证三路开发期间物理文件零重叠。

```mermaid
flowchart LR
    M["main (v1.0)"] --> W0["Wave 0 (串行)\n热点解耦 + PDFsharp + 契约冻结"]
    W0 --> T1["Track 1: feat/agent-skills\nV:\\ws\\worktrees\\oas-skills"]
    W0 --> T2["Track 2: feat/ppt-deepening\nV:\\ws\\worktrees\\oas-ppt"]
    W0 --> T3["Track 3: feat/pdf-deepening\nV:\\ws\\worktrees\\oas-pdf"]
    T1 --> W2["Wave 2 (串行汇合)\nDI/路由/前端壳接线 + 全量回归"]
    T2 --> W2
    T3 --> W2
    W2 --> M2["main (v2.0)"]
```

| 轨道 | Git 分支 | Worktree 路径 | 职责范围 |
| :--- | :--- | :--- | :--- |
| Track 1 | `feat/agent-skills` | `V:\ws\worktrees\oas-skills` | Skills 引擎、内置 SOP、Agent 渐进注入与前端管理面板 |
| Track 2 | `feat/ppt-deepening` | `V:\ws\worktrees\oas-ppt` | PPT 引擎保真修复、创作工具集与画布增强 |
| Track 3 | `feat/pdf-deepening` | `V:\ws\worktrees\oas-pdf` | PDF 物理写回、页面工程、版面表格与阅读器升级 |

> 建树参考命令（在主仓执行）：
> ```powershell
> git worktree add V:\ws\worktrees\oas-skills -b feat/agent-skills
> git worktree add V:\ws\worktrees\oas-ppt    -b feat/ppt-deepening
> git worktree add V:\ws\worktrees\oas-pdf    -b feat/pdf-deepening
> ```

---

## 4. Wave 0：前置解耦与跨轨契约冻结

Wave 0 在集成分支/主干串行完成，目的是消除全部共享热点写冲突，并让 Track 1 的 `SKILL.md` 从第一天起即可引用 Track 2/3 的冻结工具名。

### 4.1 锁定 NuGet 依赖

- 在 [`src/Studio.Host/Studio.Host.csproj`](../src/Studio.Host/Studio.Host.csproj) 添加纯托管 PDF 写库 `PDFsharp`（6.x，MIT 协议），与现有 `PdfPig`（读库）互补，避免额外原生 DLL 打包风险。
- 在 `Studio.Host.csproj` 中预先声明内置技能目录发布复制规则：
  ```xml
  <ItemGroup>
    <Content Include="skills\builtin\**\*" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
  ```
  > 注：若选择将 `skills/` 放在仓根而非 `src/Studio.Host/`，请相应调整 `<Content>` 路径与 `Link`，确保 `publish/skills/builtin/` 被正确复制。

### 4.2 6 处共享热点文件拆解方案

| 共享热点文件 | 解耦方案 |
| :--- | :--- |
| `src/Studio.Host/Studio.Host.csproj` | 仅 Wave 0 修改（添加 `PDFsharp` 与 `skills/builtin` 复制规则），Wave 1 三轨均不触碰 |
| `src/Studio.Host/Program.cs` | Wave 1 冻结不动，DI 单例注册与 `Map*Endpoints()` 统一留至 Wave 2 接线 |
| `src/Studio.Host/Mcp/McpToolRegistry.cs` | 改为 `public static partial class McpToolRegistry`，预留 `BuildSkillTools()`、`BuildPptDeepTools()`、`BuildPdfDeepTools()` 三个扩展位；三轨各自新建独立文件实现 |
| `src/Studio.Host/Mcp/StudioMcpToolExecutor.cs` | 改为 `public sealed partial class StudioMcpToolExecutor`，三轨各自新建 `StudioMcpToolExecutor.{Skills,Ppt,Pdf}.cs` 承载新增分发方法 |
| `src/Studio.Host/Endpoints/OfficeFormatEndpoints.cs` | Wave 1 冻结不动，三轨各自新建 `{Skill,PptDeep,PdfDeep}Endpoints.cs` 暴露新路由，Wave 2 统一挂载 |
| `wwwroot/app.js`、`index.html`、`i18n.js` | Wave 1 三轨均不触碰前端壳层；Track 1 新建独立 `skills-panel.js`，Track 2/3 各自仅修改自己的 `adapters/{ppt,pdf}-viewer.js` 与独立 CSS |

### 4.3 跨轨 MCP 工具命名与职责契约（冻结）

在原有 **32** 个工具基础上，规划新增 **10** 个 MCP 工具（完成后全量 **42** 个工具）：

| 工具名 | 所属轨道 | 可见端点 | 职责 | 高危审批（SEP-2322） |
| :--- | :--- | :--- | :--- | :--- |
| `skill_list` | Track 1 | 全部 `/mcp/*` | 列出当前套件可用 Skills 及其 `references/` 文件清单 | 否（只读） |
| `skill_load` | Track 1 | 全部 `/mcp/*` | 按需读取指定 `SKILL.md` 正文或 `references/` 子文件 | 否（只读） |
| `ppt_create_slide` | Track 2 | `/mcp/ppt`、`/mcp` | 基于母版已有 `SlideLayout` 新建幻灯片并填充占位符 | 否 |
| `ppt_manage_shapes` | Track 2 | `/mcp/ppt`、`/mcp` | 新增/移动/缩放/删除形状与圆角卡片，设置填充/边框/文字样式/z-order | 删除/批量清空走审批 |
| `ppt_manage_media` | Track 2 | `/mcp/ppt`、`/mcp` | 插入图片或替换现有 `Picture`（防变形等比适配 + 安全体积校验） | 否 |
| `ppt_manage_tables_and_charts` | Track 2 | `/mcp/ppt`、`/mcp` | 新建表格、增删行列与样式；读写原生 OOXML 柱/折/饼图数据序列 | 否 |
| `pdf_export_baked` | Track 3 | `/mcp/pdf`、`/mcp` | 将 Overlay 高亮/批注/表单值/页面顺序物理烘焙为可下载 `.pdf` 并归档冷轨 | 否 |
| `pdf_manage_pages` | Track 3 | `/mcp/pdf`、`/mcp` | 物理执行 `merge` / `split` / `rotate` / `watermark` / `redact`（不可逆涂黑） | `redact` 与覆盖删除走审批 |
| `pdf_inspect_forms` | Track 3 | `/mcp/pdf`、`/mcp` | 读取真实 AcroForm 字段名、类型、候选项与归一化坐标 | 否（只读） |
| `pdf_render_page_image` | Track 3 | `/mcp/pdf`、`/mcp` | 经 `CanvasRpcBridge` 请求前端 PDFium 渲染指定页（或区域裁剪）PNG base64 | 否（只读） |

### 4.4 解除硬编码工具总数 `32` 断言

已核实存在 2 处硬编码断言，需在 Wave 0 改为弹性断言（如 `>= 32` + 按套件断言必含核心工具名），避免 Wave 1 单轨合入前提前红灯，待 Wave 2 再锁定最终精确数量（42）：

- [`tests/Studio.Host.Tests/PdfInspectorTests.cs`](../tests/Studio.Host.Tests/PdfInspectorTests.cs) 第 169–171 行：`Assert.Equal(32, McpToolRegistry.GetToolsForKinds(...).Count)`
- [`tests/Studio.Host.Tests/PptEngineTests.cs`](../tests/Studio.Host.Tests/PptEngineTests.cs) 第 131 行：`Assert.Equal(32, McpToolRegistry.GetToolsForKinds(null).Count)`

---

## 5. Wave 1：三轨详细任务书

### Track 1：Agent Skills 底座（`feat/agent-skills`）

#### 独占文件边界
- **新增后端**：
  - `src/Studio.Host/Skills/SkillModels.cs`
  - `src/Studio.Host/Skills/SkillFrontmatterParser.cs`
  - `src/Studio.Host/Skills/SkillCatalogService.cs`
  - `src/Studio.Host/Mcp/McpSkillTools.cs`
  - `src/Studio.Host/Mcp/StudioMcpToolExecutor.Skills.cs`
  - `src/Studio.Host/Endpoints/SkillEndpoints.cs`
- **修改后端（仅此轨触碰）**：
  - `src/Studio.Host/Agent/OpenAiAgentService.cs`
- **新增内置技能**：
  - `skills/builtin/pdf-deep-analysis/SKILL.md`（及 `references/`）
  - `skills/builtin/pdf-contract-review/SKILL.md`
  - `skills/builtin/ppt-deck-builder/SKILL.md`
  - `skills/builtin/ppt-polish-and-audit/SKILL.md`
- **新增前端（不改 `app.js`/`index.html`/`i18n.js`）**：
  - `src/Studio.Host/wwwroot/skills-panel.js`
  - `src/Studio.Host/wwwroot/styles/skills.css`
- **新增测试**：
  - `tests/Studio.Host.Tests/SkillsEngineTests.cs`

#### `SKILL.md` 标准 Frontmatter 规范
```yaml
---
name: ppt-deck-builder
description: 生成或重构汇报型 PPT 时使用，提供叙事大纲规划、母版选型、排版生成与审计自检 SOP。
apps: [ppt]                  # excel / word / pdf / ppt / all
triggers: ["汇报PPT", "deck", "重构排版"]
max_rounds: 16               # 允许动态抬高 OpenAiAgentService 轮次上限（默认 8，封顶 20）
recommended_tools: [ppt_inspect_deck, ppt_create_slide, ppt_manage_shapes, ppt_audit_layout]
---
```

#### 核心交付清单
1. **多源发现与优先级**：`skills/builtin/` < `.officegit/skills/` < `Studio:ExternalSkillDirs`（可挂载本机 `agent-hub` 技能目录），支持轻缓存或按需热刷新。
2. **渐进式披露（Progressive Disclosure）**：
   - **L1 目录注入**：`OpenAiAgentService.BuildSystemPrompt` 仅注入匹配当前 `activeKinds` 的已启用 Skill 摘要（`name` + `description`），提示模型命中任务时优先调用 `skill_load`。
   - **L2 按需拉取**：通过共享工具 `skill_list` 与 `skill_load(name, reference_path?)` 拉取完整 `SKILL.md` 正文或指定 `references/` 文件。
   - **L3 显式触发与轮次放宽**：支持前端 `/skill-name` 或请求参数显式激活 Skill；加载后按 Frontmatter `max_rounds` 动态提升 `OpenAiAgentService` 工具调用上限（8 → 最高 20）。
3. **MCP 同步暴露**：提供扩展方法供 Wave 2 在 `StudioMcpServerExtensions` 注册 MCP `Prompts` / `Resources`，使外部 Agent 连入 `/mcp/pdf` 或 `/mcp/ppt` 时也能复用同一份技能目录。
4. **前端管理面板（独立 ES Module）**：`skills-panel.js` 提供技能启用/禁用切换、正文预览、`/skill` 快捷候选过滤与本地 `.md`/目录导入 UI 契约，供 Wave 2 挂入主壳。
5. **首批 4 套内置 Skills**：
   - `pdf-deep-analysis`：结构与安全告警扫描 → 关键词检索 → 表格抽取 → 高亮溯源 → 带页码引用摘要。
   - `pdf-contract-review`：风险条款排查 → 分色高亮批注 → 风险矩阵汇总（涉及脱敏时提醒审批）。
   - `ppt-deck-builder`：母版与主题审视 → 大纲规划 → `ppt_create_slide` / 形状 / 图表生成 → `ppt_audit_layout` 验收闭环。
   - `ppt-polish-and-audit`：批量读整稿 → 字号配色与对齐统一 → 修复溢出重叠 → 补齐演讲者备注。

#### 安全与边界
- 复用 `DocumentIdGuard` 思路严格校验 `name` 与 `reference_path`，禁止路径穿越（`..`、绝对路径、符号链接逃逸）。
- 限制单个 `SKILL.md` 与 `references/` 读取字节上限（防止 Prompt 注入膨胀上下文）。

#### 独立验收命令
```powershell
dotnet test OfficeAgentStudio.sln --filter SkillsEngineTests --nologo
```
验证点：Frontmatter 解析、多源同名覆盖优先级、路径穿越拦截、体积上限截断、L1/L2 注入、`max_rounds` 动态放宽、4 套内置 Skill 完整性。

---

### Track 2：PPT 深度引擎与画布（`feat/ppt-deepening`）

#### 独占文件边界
- **修改/新增后端**：
  - `src/Studio.Host/Adapters/Ppt/PptModels.cs`
  - `src/Studio.Host/Adapters/Ppt/OpenXmlPptEngine.cs`
  - `src/Studio.Host/Adapters/Ppt/PptStyleResolver.cs`（新增）
  - `src/Studio.Host/Adapters/Ppt/PptChartTableEngine.cs`（新增）
  - `src/Studio.Host/Adapters/Ppt/PptDocumentStore.cs`
  - `src/Studio.Host/Mcp/McpPptTools.cs`（新增）
  - `src/Studio.Host/Mcp/StudioMcpToolExecutor.Ppt.cs`（新增）
  - `src/Studio.Host/Endpoints/PptDeepEndpoints.cs`（新增）
- **修改/新增前端（不改 `app.js`/`index.html`/`i18n.js`）**：
  - `src/Studio.Host/wwwroot/adapters/ppt-viewer.js`
  - `src/Studio.Host/wwwroot/styles/ppt-deep.css`（新增）
- **新增测试**：
  - `tests/Studio.Host.Tests/PptDeepEngineTests.cs`

#### 核心交付清单
- **P0 — 底层 OOXML 保真度修复**：
  1. 统一递归 `ShapeId` 遍历与定位器（读写共用同一套递归顺序），彻底修复 `P.GroupShape` 内形状“可读不可改”的问题。
  2. 新增 `PptStyleResolver`：完整解析 `ThemePart` 的 `ColorScheme` / `FontScheme`、`SchemeColor` + `lumMod` / `lumOff` 亮度变换，以及从 `SlideLayout` → `SlideMaster` 继承的 Placeholder 坐标、默认字号与颜色。
  3. 富文本段落保留：引入结构化段落模型（支持多级 `level` 缩进、Bullets、`align` 及局部 `runs` 加粗/色彩），避免改写文字时清空模板层级。
- **P1 — 新增 4 个高价值创作 MCP 工具**：
  1. `ppt_create_slide`：按母版 `SlideLayout` 名称新建页并填充占位符内容。
  2. `ppt_manage_shapes`：新增/移动/缩放/删除形状与圆角卡片，设置填充色、边框、文字颜色、字号、对齐和 z-order。
  3. `ppt_manage_media`：插图/换图（自动管理 `ImagePart` 与关系 ID、保持宽高比裁剪防拉伸）。
  4. `ppt_manage_tables_and_charts`：创建表格、增删行列、设置表头底色；读写原生 OOXML 柱状图/折线图/饼图系列数据。
  - 所有写操作统一走临时文件 staging → 热轨 SQLite + 冷轨 Git 双轨提交 → 失效 `_projectionCache`。
- **P2 — 前端画布增强**：
  - `ppt-viewer.js` 支持项目符号、主题色/圆角卡片还原、形状点击拖拽移动/缩放定位、双栏备注编辑与布局预警联动高亮。

#### 安全与审批边界
- `ppt_manage_shapes` 执行删除或批量清空时接入 `ApprovalGateService`（SEP-2322）。
- `ppt_manage_media` 复用 `ArchiveSafetyGuard` 校验图片格式与大小上限，禁止未受控外部 URI 拉取。

#### 独立验收命令
```powershell
dotnet test OfficeAgentStudio.sln --filter PptDeepEngineTests --nologo
```
验证点：`GroupShape` 内形状编辑 round-trip、主题色与 `SlideLayout`/`SlideMaster` 继承投影、富文本项目符号保留、新建页 + 插图 + 表格增删行列 + 图表数据读写，且产物通过 `OpenXmlValidator` 零 schema 错误校验。

---

### Track 3：PDF 物理读写、版面与阅读器（`feat/pdf-deepening`）

#### 独占文件边界
- **修改/新增后端**：
  - `src/Studio.Host/Adapters/Pdf/PdfModels.cs`
  - `src/Studio.Host/Adapters/Pdf/PdfPigInspector.cs`
  - `src/Studio.Host/Adapters/Pdf/PdfPhysicalWriter.cs`（新增）
  - `src/Studio.Host/Adapters/Pdf/PdfTableLayoutEngine.cs`（新增）
  - `src/Studio.Host/Adapters/Pdf/PdfDocumentStore.cs`
  - `src/Studio.Host/Mcp/McpPdfTools.cs`（新增）
  - `src/Studio.Host/Mcp/StudioMcpToolExecutor.Pdf.cs`（新增）
  - `src/Studio.Host/Endpoints/PdfDeepEndpoints.cs`（新增）
- **修改/新增前端（不改 `app.js`/`index.html`/`i18n.js`）**：
  - `src/Studio.Host/wwwroot/adapters/pdf-viewer.js`
  - `src/Studio.Host/wwwroot/styles/pdf-deep.css`（新增）
- **新增测试**：
  - `tests/Studio.Host.Tests/PdfDeepEngineTests.cs`

#### 核心交付清单
- **P0 — 物理 PDF 写回与冷轨归档**：
  1. 新增 `PdfPhysicalWriter`（基于 `PDFsharp`）：支持将 Overlay 高亮、批注、表单值与页面重排**烘焙（burn-in）导出为物理 `.pdf`**（对应 `pdf_export_baked`）。
  2. 为 `PdfDocumentStore` 预留接入 `NativeGitColdRepository` 的可选构造函数参数（避免 Wave 1 改动 `Program.cs`），物理修改写入同步热轨 SQLite 与冷轨 Git。
  3. 新增 `pdf_manage_pages`：支持多文档 `merge`、`split`（页码区间/书签）、`rotate`、`watermark` 与不可逆涂黑脱敏 `redact`。
  4. 新增 `pdf_inspect_forms`：读取真实 AcroForm 字段名、类型、候选项与归一化坐标，并与 `pdf_fill_form_or_organize` 真写回打通。
- **P1 — 版面/表格/视觉通道升级**：
  1. 新增 `PdfTableLayoutEngine`：基于 XY-Cut 列投影修复双栏阅读顺序；结合 `page.Paths` 矢量线段与列对齐聚类提升表格抽取精度；支持按页导出带页码锚点的 Markdown。
  2. 新增 `pdf_render_page_image`：通过 `CanvasRpcBridge` 请求前端已加载的 PDFium WASM 渲染指定页（或归一化区域裁剪）并返回 PNG base64 给多模态 Agent；无活跃前端画布时返回清晰降级提示，保持零额外服务端原生依赖。
- **P2 — 前端大文档体验升级**：
  - `pdf-viewer.js` 改为 `IntersectionObserver` 视口懒渲染与离屏 Canvas 回收，支撑百页级文档。
  - 叠加透明文本选择层（支持划词复制、划词高亮与全文检索定位跳转）。
  - 补齐左侧书签大纲/缩略图栏与高亮批注编辑/删除交互。

#### 安全与审批边界
- `pdf_manage_pages` 的 `redact`（不可逆涂黑）与覆盖删除动作必须通过 `ApprovalGateService`（SEP-2322）。
- 延续 `PdfPigInspector.DefaultUntrustedNotice` 防提示词注入机制，隐藏/微字号文本默认过滤，不在 Markdown 或检索结果中泄漏指令载荷。

#### 独立验收命令
```powershell
dotnet test OfficeAgentStudio.sln --filter PdfDeepEngineTests --nologo
```
验证点：烘焙导出后重新用 `PdfPig` 校验页序/文本/批注、`merge`/`split`/`rotate`/水印物理文件校验、双栏阅读序与有线框表格抽取精度、`redact` 审批拦截、AcroForm 字段读写、无画布时 `pdf_render_page_image` 优雅降级。

---

## 6. Wave 2：串行汇合与总验收门禁

### 6.1 合入顺序

按依赖与风险从低到高依次合入集成分支：

1. 合入 **Track 1**（`feat/agent-skills`）
2. 合入 **Track 2**（`feat/ppt-deepening`）
3. 合入 **Track 3**（`feat/pdf-deepening`）

### 6.2 接线清单

- **后端接线**：
  - [`src/Studio.Host/Program.cs`](../src/Studio.Host/Program.cs)：注册 `SkillCatalogService`、`PdfPhysicalWriter`，向 `PdfDocumentStore` 注入 `NativeGitColdRepository`，调用 `MapSkillEndpoints()`、`MapPptDeepEndpoints()`、`MapPdfDeepEndpoints()`。
  - [`src/Studio.Host/Mcp/StudioMcpServerExtensions.cs`](../src/Studio.Host/Mcp/StudioMcpServerExtensions.cs)：挂载 Skill 的 MCP `Prompts` / `Resources` 暴露扩展。
  - [`src/Studio.Host/Mcp/StudioMcpToolExecutor.cs`](../src/Studio.Host/Mcp/StudioMcpToolExecutor.cs)：在 `IsToolAllowedForSuite` 中放行 `skill_*` 至所有 `/mcp/*` 端点，接入 `skill_`、`ppt_` 新工具、`pdf_` 新工具分发路由。
- **前端壳层接线**：
  - [`src/Studio.Host/wwwroot/index.html`](../src/Studio.Host/wwwroot/index.html)、[`src/Studio.Host/wwwroot/app.js`](../src/Studio.Host/wwwroot/app.js)、[`src/Studio.Host/wwwroot/i18n.js`](../src/Studio.Host/wwwroot/i18n.js)：挂载 `skills-panel.js` 与对应 CSS、接入聊天框 `/skill` 自动补全、注册 `pdf_render_page_image` 的 WebSocket RPC 回调处理。
- **测试断言更新**：
  - 在 `PdfInspectorTests.cs`、`PptEngineTests.cs` 中锁定最终工具总数（预计 **42** 个）与按套件精确工具集合。
  - 同步检查 [`scripts/test-stdio.mjs`](../scripts/test-stdio.mjs) 中的预期工具数量与 Schema 断言。

### 6.3 总验收门禁

```powershell
# 1. 全量单元测试（旧 33 项 + 三轨新增测试全绿）
dotnet test OfficeAgentStudio.sln --nologo

# 2. stdio MCP 代理与全量工具 Schema 验收
node scripts/test-stdio.mjs

# 3. 本地离线发布与五路由/MCP 冒烟
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

- **人工/端到端冒烟**：
  - PPT 应用内输入 `/ppt-deck-builder` 走通“读母版 → 建页/加形状 → 布局审计 → 导出 `.pptx` 且 PowerPoint 正常打开无修复提示”。
  - PDF 应用内输入 `/pdf-deep-analysis` 走通“扫描结构 → 抽表 → 高亮批注 → 物理烘焙导出 `.pdf` 并校验批注落地”。

---

## 7. 关键技术避坑清单

1. **旧测试魔法数字 `32`**：`PdfInspectorTests.cs`（L169–171）与 `PptEngineTests.cs`（L131）硬编码了 `32`；Wave 0 必须先改为弹性断言，否则单轨独立开发/合入时会产生假失败。
2. **离线发布漏拷内置 Skills**：`Studio.Host.csproj` 必须为 `skills/builtin/**/*` 配置 `CopyToOutputDirectory=PreserveNewest`，并在 `smoke-published.mjs` 验收阶段确认 `publish/skills/builtin/` 存在且 `skill_list` 返回 4 项。
3. **`OpenXmlValidator` 元素顺序强校验**：OOXML 对子元素顺序极为敏感（如 `ShapeProperties`、`ChartPart` 关系 ID）；Track 2 的所有写操作单测都必须执行 `OpenXmlValidator`，防止桌面 PowerPoint 打开时提示“文件需要修复”。
4. **`PDFsharp` 中文字体解析（`IFontResolver`）**：`PDFsharp` 默认仅内置西文 Standard14 字体；Track 3 烘焙中文水印/批注/表单时需实现 `IFontResolver`（Windows 下可安全回退系统字体 `msyh.ttc` / `simhei.ttf`），避免中文乱码或抛异常。
5. **跨轨道文件边界纪律**：Wave 1 各 Agent 严格禁止顺手修改 `app.js`、`Program.cs`、`OfficeFormatEndpoints.cs` 等冻结文件，任何跨轨需求统一登记为 Wave 2 接线项。

---

## 8. 阶段收口同步清单

三轨全部合入 `main` 并通过 Wave 2 总验收门禁后：

1. 先清理不再需要的临时 Worktree（`git worktree remove`）。
2. 预演回写 I 盘唯一事实源（SSOT）：
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File V:\ws\runtime\sync-to-i.ps1 -DryRun
   ```
3. 确认差异无误后执行正式同步回写 I 盘 `03_Repos`。
4. 更新 `CHANGELOG.md`（v2.0.0 条目）并执行 `git push` 备份到远端。
