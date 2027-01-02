# OfficeAgentStudio — Agent Project Rules

本文件定义 `OfficeAgentStudio` 仓库级工程规范，优先级高于全局默认约定。

## 架构与前端约束

- **后端**：.NET 10 共享核心（`src/Studio.Core`，`IMcpToolModule` 插件化架构）+ 4 个独立产品宿主（`src/Products/ExcelAgent:5181`、`WordAgent:5182`、`PdfAgent:5183`、`PptAgent:5184`）+ 兼容一体化宿主（`src/Studio.Host:5180`），SQLite 热轨快照（`.officegit-*`）+ 原生 Git 冷轨归档，对外暴露 Streamable HTTP 与 `--stdio` MCP 双传输模式。
- **前端**：零构建原生 ES Module（`src/Studio.Web.Core` 公共底座 + `src/Studio.Host/wwwroot` 独立单品工作台 `excel.html` / `word.html` / `pdf.html` / `ppt.html`），禁止引入需要打包编译的框架或构建链。
- **严格 CSP**：禁止使用内联事件处理器（`onclick=`、`onerror=`、`onload=` 等）与危险内联脚本，所有事件统一在 JS 模块中绑定。
- **静态资源版本**：静态 JS/CSS 引用统一保持相同的 `?v=<version>` 查询参数（当前为 `?v=2.1.1`），避免浏览器缓存混载。
- **双语 i18n**：新增或修改任何用户可见文案时，同步更新 `src/Studio.Host/wwwroot/i18n.js` 的 `zh-CN` 与 `en-US` 词条。

## Code-Done = Docs-Synced（代码完成同步提供文档更新）

凡涉及以下任一变更，在声明完成或执行 `git commit` 前，**必须**同步检查并更新对应测试断言与文档：

1. **新增 / 删除 / 重命名 MCP 工具或端点**：同步更新对应 xUnit 测试断言、`README.md`、`README.en.md`、`docs/agent-integration.md` 与 `CHANGELOG.md`。
2. **新增 / 调整内置 Skills**：确认 `src/Studio.Core/Skills/builtin/` 下文件随构建与发布正确输出至 `skills/builtin/`（4 个独立产品按 `ProductHost.targets` 仅输出本品 Skills），并同步说明。
3. **测试套件数量或验证命令变化**：同步更新 `README.md`、`README.en.md`、`docs/QUICKSTART.md` 中的测试数与验证命令。
4. **发布脚本、端口或仓库路径变更**：同步更新 `docs/agent-integration.md` 与 `docs/QUICKSTART.md`，禁止保留失效路径。
5. **规划文档与最终落地存在差异时**：在对应 `docs/` 规划文档顶部补注最终落地状态与差异说明。

## 标准验证门禁

```bash
# 跨平台一键全量回归门禁（Docs-Sync/硬编码路径检查 + 106 项 xUnit + 12 项 Studio.Web.Core 静态审计 + 17 项 Excel Bridge + stdio + 发布与四产品冒烟）
node scripts/regression-gate.mjs --clean
```

```powershell
# 或按步骤独立执行
dotnet test OfficeAgentStudio.sln --nologo
node --test src/Studio.Web.Core/tests/static-audit.test.mjs
node scripts/test-excel-bridge-unit.mjs
node scripts/test-stdio.mjs
node scripts/publish-products.mjs
node scripts/smoke-product.mjs --product all
# Windows PowerShell 兼容发布命令：
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1
node scripts/smoke-published.mjs
```

## 仓库卫生

- 禁止提交构建产物与运行态数据：`bin/`、`obj/`、`publish/`、`TestResults/`、`.officegit/`、`src/Studio.Host/.officegit/`、`node_modules/`。
- 向 I 盘（SSOT）回写前清理临时的 `publish/` 与 `.officegit/` 目录，避免将二进制与运行态 SQLite 库镜像至云盘。
- 禁止将密码、API Key、`.env` 或凭证写入仓库文件。
