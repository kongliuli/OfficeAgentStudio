# Office Agent Studio (v0.3) — 真实 Agent 接入与实战验收指南

## 1. 接入本地 Magpie 网关（`localhost:3425`）

先启动 `Studio.Host` 后台工作台并在浏览器打开 `http://localhost:5080/`：

```powershell
set "PATH=C:\Program Files\dotnet;C:\Program Files\Git\cmd;%PATH%"
dotnet run --project "V:\熔铸源码仓\02-源码仓\OfficeAgentStudio\src\Studio.Host\Studio.Host.csproj" --urls http://localhost:5080
```

在 Magpie 路由配置中注册 `office-agent-studio`（二选一，推荐 Streamable HTTP 以便按工作区动态过滤工具）：

```toml
# 方式 A：Streamable HTTP 直连（推荐）
[mcp.servers.office-agent-studio]
transport = "http"
url = "http://localhost:5080/mcp"
protocol_version = "2026-07-28"

# 方式 B：Stdio 代理模式
[mcp.servers.office-agent-studio-stdio]
transport = "stdio"
command = "C:\\Program Files\\dotnet\\dotnet.exe"
args = [
  "V:\\熔铸源码仓\\02-源码仓\\OfficeAgentStudio\\src\\Studio.Host\\bin\\Debug\\net10.0\\Studio.Host.dll",
  "--stdio",
  "--endpoint",
  "http://localhost:5080"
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
        "V:\\熔铸源码仓\\02-源码仓\\OfficeAgentStudio\\src\\Studio.Host\\bin\\Debug\\net10.0\\Studio.Host.dll",
        "--stdio",
        "--endpoint",
        "http://localhost:5080"
      ]
    }
  }
}
```

若已使用 `scripts/publish-local.ps1` 打包单目录发布版，可将 `command` 直接替换为 `V:\熔铸源码仓\02-源码仓\OfficeAgentStudio\publish\Studio.Host.exe`，`args` 简化为 `["--stdio", "--endpoint", "http://localhost:5080"]`。

---

## 3. 真实 Agent 高频单文档实战验收清单

1. **Excel 报表清洗与公式自愈**：
   - 在顶部工具栏导入真实 `.xlsx`，验证 `WorkbookComplexityGuard` 状态与只读锁定提示。
   - 让 Agent 调用 `excel_inspect_workbook` → `excel_apply_edits` → `excel_audit_formulas`，观察虚拟光标与公式错误自愈。
   - 触发删除行列（`excel_modify_structure`）时验证弹出 SEP-2322 人机审批卡片，点击「批准」后放行。
2. **Word 合同原生修订与回滚**：
   - 上传本地 `.docx` 并在顶部切换至「Word 修订视图」。
   - 让 Agent 调用 `word_inspect_outline` → `word_propose_edit` → `word_manage_comments`，检查红删绿增渲染与右侧审批卡片。
   - 在左侧时间轴对比两个 Commit 的语义 Diff，点击历史节点验证 `.docx` 从冷轨回滚还原。
3. **PDF 财报阅读与隐写防护**：
   - 上传本地 `.pdf` 并切换至「PDF 阅读画布」。
   - 让 Agent 调用 `pdf_inspect_structure` → `pdf_read_pages` → `pdf_annotate_and_highlight`，验证蓝色阅读框滚屏定位与缩放后高亮框零偏移。
