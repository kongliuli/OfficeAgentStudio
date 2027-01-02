# OfficeAgentStudio v3.0.0 Deployment Guide

本文档说明 **OfficeAgentStudio v3.0.0** 的 CI/CD 流水线、Release 产物校验、独立二进制部署、Docker 单产品镜像构建、Docker Compose 四产品编排，以及健康检查与 MCP 接入端点。

---

## 1. 四产品端口、健康检查与 MCP 端点总览

每个产品均为完全隔离的独立 .NET 10 进程，仅加载自身 MCP 工具、内置 Skills 与 `wwwroot` 前端资源：

| 产品 / Service | 默认端口 | Web 工作台路由 | 健康检查端点 (`HTTP 200`) | Streamable HTTP MCP 端点 | 默认工作区数据目录 |
| --- | :---: | --- | --- | --- | --- |
| **ExcelAgent** (`excel-agent`) | `5181` | `/` 或 `/excel` | `GET /api/skills` | `POST /mcp/excel` | `.officegit-excel` (容器内 `/data`) |
| **WordAgent** (`word-agent`) | `5182` | `/` 或 `/word` | `GET /api/skills` | `POST /mcp/word` | `.officegit-word` (容器内 `/data`) |
| **PdfAgent** (`pdf-agent`) | `5183` | `/` 或 `/pdf` | `GET /api/skills` | `POST /mcp/pdf` | `.officegit-pdf` (容器内 `/data`) |
| **PptAgent** (`ppt-agent`) | `5184` | `/` 或 `/ppt` | `GET /api/skills` | `POST /mcp/ppt` | `.officegit-ppt` (容器内 `/data`) |

> **说明**：
> - `GET /api/skills` 由 `StudioCoreSkillEndpoints` 在全部 4 个独立宿主上注册，无副作用且返回 JSON（`200 OK`），用于 Docker `HEALTHCHECK` 与负载均衡探活。
> - 也可使用 `GET /api/git/graph?workspaceId=health&documentId=health` 验证 SQLite 热轨快照引擎就绪状态。

---

## 2. GitHub Actions CI/CD 流水线与产物校验

### 2.1 持续集成（`.github/workflows/ci.yml`）
- **触发条件**：`push` 到 `main`、针对 `main` 的 `pull_request`、`workflow_dispatch`（自动取消同一分支的过期并发运行）。
- **运行环境**：`ubuntu-latest` + .NET `10.0.x` SDK + Node.js `22` LTS，**无需任何外部 LLM API Key**。
- **执行步骤**：
  1. `dotnet build OfficeAgentStudio.sln -c Release --nologo`
  2. `dotnet test OfficeAgentStudio.sln -c Release --no-build --nologo`
  3. `node scripts/regression-gate.mjs --clean`（含文档同步/卫生审计、xUnit、CSP/i18n 静态审计、Excel Bridge 单测、stdio MCP 代理测试及 4 产品隔离发布与冒烟检查）

### 2.2 多平台发布（`.github/workflows/release.yml`）
- **触发条件**：
  - 推送 `v*` 标签（例如 `git tag v3.0.0 && git push origin v3.0.0`）：自动打包全部产物并创建/更新 GitHub Release（若存在 `docs/RELEASE_NOTES_<TAG>.md` 则自动作为 Release 说明）。
  - 手动触发 `workflow_dispatch`：
    - 填写 `tag`（可选 `release_name` / `prerelease`）：打包并发布至对应 GitHub Release。
    - 留空 `tag`：仅构建并上传为 GitHub Actions Workflow Artifacts（`release-bundle`），用于发版前演练。
- **发布矩阵（4 产品 × 3 平台 = 12 个独立归档包）**：
  - `ExcelAgent` / `WordAgent` / `PdfAgent` / `PptAgent`
  - `linux-x64`（`.tar.gz`）、`osx-arm64`（`.tar.gz`）、`win-x64`（`.zip`）
  - 附带统一校验清单 `SHA256SUMS.txt`

### 2.3 下载产物 SHA256 校验

```bash
# Linux
sha256sum -c SHA256SUMS.txt --ignore-missing

# macOS
shasum -a 256 -c SHA256SUMS.txt --ignore-missing
```

```powershell
# Windows PowerShell
Get-FileHash .\ExcelAgent-v3.0.0-win-x64.zip -Algorithm SHA256
# 与 SHA256SUMS.txt 中对应行的哈希值比对
```

---

## 3. 单产品独立二进制部署（Linux / macOS / Windows）

### 3.1 前置依赖
- **.NET 10 ASP.NET Core Runtime**（发布的归档包为框架依赖模式 `--self-contained false`，体积更小）
- **Git**（用于 Office-Git 冷轨归档初始化，须在 `PATH` 中或通过 `STUDIO_GIT_PATH` 指定）

### 3.2 本地构建或解压 Release 归档包

方式 A：直接从 GitHub Release 下载并解压：

```bash
# Linux / macOS 示例（以 ExcelAgent 为例）
mkdir -p ./ExcelAgent
tar -xzf ExcelAgent-v3.0.0-linux-x64.tar.gz -C ./ExcelAgent
```

方式 B：从源码使用统一跨平台脚本发布：

```bash
# 发布全部 4 个产品至 publish/<Product>/
node scripts/publish-products.mjs --configuration Release

# 或仅发布指定产品与目标运行时
node scripts/publish-products.mjs --product ExcelAgent --runtime linux-x64 --configuration Release
```

### 3.3 启动与常用环境变量

| 环境变量 | 说明 | 示例 |
| --- | --- | --- |
| `ASPNETCORE_URLS` | 监听地址与端口（未设置时默认绑定 `127.0.0.1:<DefaultPort>`） | `http://0.0.0.0:5181` |
| `Studio__DataDir` | SQLite 热轨与 Git 冷轨持久化目录 | `/var/lib/oas/excel` |
| `Studio__DefaultWorkspaceId` | 默认工作区 ID | `excel-main` |
| `Studio__DefaultDocumentId` | 默认文档 ID | `fin-model-01` |
| `STUDIO_GIT_PATH` | 可选：显式指定 `git` 可执行文件路径 | `/usr/bin/git` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 可选：OpenTelemetry OTLP 上报地址 | `http://localhost:4317` |

启动示例：

```bash
# Linux / macOS
cd ./ExcelAgent
ASPNETCORE_URLS="http://0.0.0.0:5181" \
Studio__DataDir="$HOME/.oas-data/excel" \
dotnet ./ExcelAgent.dll
```

```powershell
# Windows PowerShell
Set-Location .\ExcelAgent
$env:ASPNETCORE_URLS = "http://127.0.0.1:5181"
$env:Studio__DataDir = "$env:USERPROFILE\.oas-data\excel"
.\ExcelAgent.exe
```

---

## 4. 单产品 Docker 镜像构建与运行

`deploy/docker/Dockerfile.product` 采用多阶段构建（`mcr.microsoft.com/dotnet/sdk:10.0` → `mcr.microsoft.com/dotnet/aspnet:10.0`），以非 root 用户 `app` 运行，并通过 `ProductHost.targets` 严格隔离单个产品的二进制、`skills/builtin/` 与 `wwwroot/`。

### 4.1 构建单个产品镜像（在仓库根目录执行）

```bash
# ExcelAgent (:5181)
docker build -f deploy/docker/Dockerfile.product \
  --build-arg PRODUCT=ExcelAgent \
  --build-arg PORT=5181 \
  -t office-agent-studio/excel-agent:3.0.0 .

# WordAgent (:5182)
docker build -f deploy/docker/Dockerfile.product \
  --build-arg PRODUCT=WordAgent \
  --build-arg PORT=5182 \
  -t office-agent-studio/word-agent:3.0.0 .

# PdfAgent (:5183)
docker build -f deploy/docker/Dockerfile.product \
  --build-arg PRODUCT=PdfAgent \
  --build-arg PORT=5183 \
  -t office-agent-studio/pdf-agent:3.0.0 .

# PptAgent (:5184)
docker build -f deploy/docker/Dockerfile.product \
  --build-arg PRODUCT=PptAgent \
  --build-arg PORT=5184 \
  -t office-agent-studio/ppt-agent:3.0.0 .
```

### 4.2 运行单个容器并验证健康状态

```bash
docker run -d \
  --name oas-excel-agent \
  --restart unless-stopped \
  -p 5181:5181 \
  -v oas-excel-data:/data \
  office-agent-studio/excel-agent:3.0.0

# 验证健康检查与隔离 Skills
curl -fsS http://127.0.0.1:5181/api/skills
```

---

## 5. Docker Compose 一键编排四产品

### 5.1 准备环境变量（可选）

```bash
cp deploy/docker/.env.example deploy/docker/.env
# 按需修改端口、工作区 ID 或 OTLP 地址（切勿将真实密钥提交至仓库）
```

### 5.2 启动、查看状态与停止

```bash
# 构建并后台启动全部 4 个独立产品容器
docker compose -f deploy/docker/docker-compose.yml up -d --build

# 查看容器运行与 HEALTHCHECK 状态
docker compose -f deploy/docker/docker-compose.yml ps

# 查看单个产品日志
docker compose -f deploy/docker/docker-compose.yml logs -f excel-agent

# 停止并移除容器（保留持久化数据卷）
docker compose -f deploy/docker/docker-compose.yml down
```

启动后即可访问：
- ExcelAgent：`http://127.0.0.1:5181/excel`
- WordAgent：`http://127.0.0.1:5182/word`
- PdfAgent：`http://127.0.0.1:5183/pdf`
- PptAgent：`http://127.0.0.1:5184/ppt`

---

## 6. MCP 客户端接入与健康验证

### 6.1 Streamable HTTP MCP 探活示例

```bash
# 初始化 ExcelAgent MCP 会话
curl -i -X POST http://127.0.0.1:5181/mcp/excel \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -H "Mcp-Method: initialize" \
  -H "Mcp-Protocol-Version: 2025-11-25" \
  -d '{
    "jsonrpc": "2.0",
    "id": 1,
    "method": "initialize",
    "params": {
      "protocolVersion": "2025-11-25",
      "capabilities": {},
      "clientInfo": { "name": "deploy-check", "version": "3.0.0" }
    }
  }'
```

将响应头中的 `mcp-session-id` 传入后续 `tools/list` 请求的 `Mcp-Session-Id` 头即可列出该产品的隔离工具集。

### 6.2 `--stdio` 代理模式（连接本地或容器内 HTTP 宿主）

```bash
# 通过本地发布二进制代理至容器内运行的 ExcelAgent
dotnet ./ExcelAgent/ExcelAgent.dll --stdio --endpoint http://127.0.0.1:5181
```
