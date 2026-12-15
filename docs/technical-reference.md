# Li · AI 中台技术文档

> 维护基线：V1.0.27，2026-12-10。本文件用于部署交接和后续复用；具体行为以对应版本源码、迁移和回归检查为准。更新功能时同步修订本文件中的能力、规则、配置和验证记录。

## 1. 技术总览

| 项目 | 当前实现 |
| --- | --- |
| 运行平台 | .NET 10，ASP.NET Core MVC，服务端 Razor；本地 CSS/JavaScript，无前端构建 |
| 数据 | PostgreSQL 数据库 `li`，业务 schema `ai_bot`，EF Core 版本化迁移 |
| 分层 | `Domain` → `Application`；`Infrastructure` 实现接口；`Web` 负责组合、页面和后台任务 |
| 外部集成 | 企业微信机器人 WebSocket；空运报价 MCP（stdio/HTTP）；模型 HTTP |
| MCP 运行 | 仓库 `mcp/air-quote` 为 Node.js >=18 的 stdio 服务，部署时可改用远程 MCP |
| 测试 | `tests/AiBot.Tests` 为可执行自动检查，另有 PostgreSQL 集成模式 |

源码入口：`src/AiBot.Web/Program.cs` 注册服务和后台任务；`src/AiBot.Infrastructure/BotDbContext.cs` 定义数据模型；`src/AiBot.Infrastructure/Migrations/` 保存迁移；`mcp/air-quote/server.mjs` 实现报价工具。

## 2. 模块与数据流

| 模块 | 主要流程与持久化 | 关键约束 |
| --- | --- | --- |
| 企微机器人 | 长连接认证、回调入库 `received_messages`、主动发送入库 `message_logs` | `(RobotId, MessageId)` 去重；发送 operation ID 防重复提交；未知结果不自动重发 |
| 自动回复 | 知识库规则或模型生成，结果记入 `auto_reply_logs` | 每条接收消息一次资格；模型失败按优先级切换；发前再次检查机器人状态 |
| 报价 | 消息分流 → `quote_drafts` 补齐字段 → `QuoteWorker` → MCP → 回复与业务快照 | 缺项先追问；接口仅接收确认字段；原始报价快照供本地二次筛选 |

## 3. 规则索引

### 3.1 消息与模型

- 手动和自动发送内容最大 4096 UTF-8 字节。单次手动发送只接受一个 User ID 或一个群 Chat ID；企微接受请求不等于已读。
- 知识库匹配做全角、大小写与空白规范化；按优先级、机器人专属和匹配词长度决策，不做向量检索。
- AI 自动回复仅送当前消息和系统提示；普通报价对话可携带同会话、同发送人近期成功对话及对应业务结果快照。实时价格仍由报价 API 提供。
- 企微发送、心跳与认证回执等待上限 10 秒；自动发送结果未知不重试。多实例以同一 PostgreSQL 的 advisory lock 选定 Bot ID 连接持有者，主动发送须路由至该实例。

### 3.2 报价

- 必填：目的地、正整数件数、正数总毛重 kg、正数总体积 m³、该票客户原文 `all_content`。结构化机场用大写三字码；多起运机场逗号分隔。缺项、歧义或冲突先确认。
- 客户明确给出总体积时直接采用；否则仅在完整尺寸、单位与件数可核对时逐组计算。体积重 = 总体积 × 167 kg；计费重 = max(总毛重, 体积重)。不使用上一票或估算值填补。
- 同票补充限同机器人、会话和发送人，24 小时后不沿用；完整新询价开新票。货型、包装、航班服务、报关方式分别分类，未明确的可选项省略。
- 特殊货物条件须保留原文证据。锂电细类、限定 PI 或承运适用性不明确时先确认；经客户明确同意可查询“基础参考价”，并标注需人工确认承运。
- 多目的地分别查询；客户明确指定的航司、航程选项、中转点和币种按本票证据筛选。中转、航程选项、币种和已返回报价的二次筛选基于上游原始 `quotes` 在 MCP 本地执行，不重新查上游；不同价格单位不直接比较。
- `quoted` 使用 MCP `customerReply`，`no_quotes` 回复暂无运价；工具失败不生成价格。完整细则以 `mcp/air-quote/SKILL.md` 和应用层 `Quote*` 规则实现为准，规则变更应同步两处并回归。

## 4. 配置与启动

1. 保留根目录 `Directory.Build.props`，安装 .NET 10 SDK、PostgreSQL；如用 stdio 报价 MCP，安装 Node.js >=18。
2. 将 `src/AiBot.Web/appsettings.Local.example.json` 复制为 `appsettings.Local.json`，配置 `ConnectionStrings:Postgres` 和首次管理员密码（12–128 位）。生产凭证优先通过受控环境变量注入，例如 `ConnectionStrings__Postgres`、`QuoteMcp__Token`。
3. 运行 `dotnet build AiBot.sln` 和 `dotnet run --project src/AiBot.Web`，默认本地访问 `http://localhost:5088`。启动自动执行 EF 迁移；若缺少数据库或管理员配置，`/health` 为 503，初始化成功为 200。该接口不持续检测数据库连接。
4. 配置企微机器人 Bot ID/Secret、自动回复模式及模型。报价设置 `QuoteMcp:Transport`（`stdio`/`http`）、`ScriptPath` 或 `Url`、`ToolName` 和凭证。

配置入口与默认示例见 `src/AiBot.Web/appsettings.json`、`appsettings.Local.example.json`。`QuoteWorker:MaxConcurrentQuotes` 默认 4（1–32），`MaxPerConversation` 默认 2，`CandidateWindow` 默认 1000；应依据接口额度压测。`ChatWebSearch:Enabled` 控制普通对话的实时资料搜索，业务报价不以搜索代替接口。修改本地 JSON 后需重启应用。

手动数据库初始化按 `docs/README.md` 的脚本顺序执行；不要只建业务表而遗漏 `__EFMigrationsHistory`。既有部署可由应用自动迁移。发布命令：`dotnet publish src/AiBot.Web -c Release -o artifacts/publish`。

## 5. 安全、运维与恢复

- 机器人 Secret 和模型密钥由 ASP.NET Core Data Protection 保护；密钥环位于应用内容根目录 `App_Data/keys`。备份数据库时同步备份密钥环，多实例共享相同应用名与密钥。Windows 新密钥使用服务身份的 DPAPI；更换身份或丢失密钥可能需重配凭据。
- 管理员密码为 PasswordHasher 哈希；登录失败锁定、IP 限流、Cookie 会话、CSRF、CSP、HTTPS 等由 Web 层实现。生产需配置域名、HTTPS 和可信反向代理。不要将本地配置、密钥或真实数据库放进交付源码包。
- 原文、账号和报价业务结果进入数据库，按组织要求管理访问、备份和保留期限。故障排查先看 `/health`、后台日志、机器人连接状态、报价任务状态和请求摘要；发送“待核实”时先查企微会话再决定人工处理。
- 企微接收缓存不是持久队列，不能保证离线补拉；外部接口失败需检查日志及报价业务后台。

## 6. 验证与维护

```powershell
dotnet build AiBot.sln
dotnet run --project tests/AiBot.Tests --no-build
dotnet run --project tests/AiBot.Tests --no-build -- --postgres
```

第三条需本地 PostgreSQL 建库权限，会创建并清理随机测试数据库；企微使用模拟连接。另可运行 `node mcp/air-quote/test.mjs` 及对应专项 `test-*.mjs` 检查 MCP 规则。当前文档整理不等同于重新完成真实企微或报价联调。最近发布说明见 `docs/releases/V1.0.27.md`，其中记录了当版 PostgreSQL 回归结果。

维护时记录：版本/日期、外部接口契约、字段和规则变更、迁移、配置项、回归样本及真实联调结果。报价规则同时检查应用层与 MCP Skill。不要把规则试点或参考资料直接写成已自动执行的生产能力。
