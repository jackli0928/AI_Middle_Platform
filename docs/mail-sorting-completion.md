# 邮件分拣改造完成与运行验收记录

日期：2026-12-15。邮件分拣工程改造、配置、数据库增量迁移及当前本机应用切换已完成。当前运行地址为 http://localhost:5088 。本记录更新此前分批交付中“未部署、OCR未选择、真实协议故障恢复未验证”的状态。

## 已运行的完整流程

原件入库与持久任务同事务提交 → 后台解析正文/附件 → 当前意图识别 → 规则、邮件模型及票段候选 → 有确认依据的订单上下文 → 字段及业务事件复核 → 人工应用到订单草稿 → 版本、来源、撤销/补偿记录。

邮件识别与OCR共用已有接口配置库，均独立选择当前已启用的千问模型 `qwen4-35b-a3b`；邮件调用、OCR调用、提示词及预算独立于机器人。旧Python解析器默认退出。

OCR现在形成可操作的建议链：上传附件识别 → 显示页码/区域/手写标记并保留原件 → 操作者核对原文 → “生成字段建议” → OCR来源候选强制待复核。未核对、过期来源、陈旧邮件版本均拒绝。原文转录不能自动变成订单事实。

## 已执行的验证

- 构建及发布成功，0警告0错误；164项邮件专项检查通过。
- 在本机独立TLS IMAP/POP测试服务器与随机隔离PostgreSQL数据库演练真实客户端交互：入库前故障、原件/任务提交后但游标保存前故障、重拉、重复轮询。确认不推进失败游标，重试不重复原件或任务。
- IMAP UIDVALIDITY变化后重置游标并重拉，使用Message-ID去重；该反例通过。
- 当前共用邮件模型实际读取合成图片及PDF，均正确转录随机标记 `SYN42`。只证明本次接口/格式及样例识别，不证明扫描件整体准确率。
- 此前已完成26封真实模板模型诊断，明示长输出、超时、精简重试与分票问题；报告见第五批交付记录。
- 当前数据库 `pendingMigrations=[]`，规则已保存识别模型及OCR模型，`AsyncAnalysis=true`、`RouteAsHint=true`。
- 当前应用登录页HTTP 200；数据库初始化完成。现有浏览器会话仍可访问，已检查新订单草稿入口、邮件规则页和两种模型选择。未批量修改历史邮件的人工复核值。

上述协议演练使用环回TLS服务器，不对第三方真实邮箱注入故障；系统运行后的客户邮箱可靠性仍应结合实际网络持续观测。

## 发布与回退依据

发布前已将业务库以PostgreSQL custom格式完整备份，校验SHA-256并恢复到随机隔离库，随后对恢复副本应用全部邮件迁移验证。仅白名单内以下六项增量迁移应用到业务库：

1. `20261215000100_AddMailSortingRevisions`
2. `20261215000200_AddMailOrderDrafts`
3. `20261215000300_AddMailAnalysisJobs`
4. `20261215000400_AddMailOrderCorrections`
5. `20261215000500_AddMailOcrResults`
6. `20261215000600_AddMailOrderMerges`

随后切换为 `output/mail-complete/publish/AiBot.Web.exe`，继续使用原 `src/AiBot.Web` 内容目录、配置和密钥环。保留旧应用副本，未更改机器人模型、密钥或业务配置。

私有回退资料位于 `output/mail-complete/release/`：

- `before-mail-update.dump`、`backup-manifest.json`：备份、校验及隔离恢复验证结果。
- `previous-app/`：旧应用二进制副本。
- `applied.json`、`restart.json`、`environment-after.json`：迁移、策略、应用切换及发布后检查。
- 应用输出及错误日志。上述资料包含运行数据，已排除Git。

需要回退时先停止新进程，再用旧应用副本及原内容目录启动；保留邮件增量表、原件、版本和已确认事件。旧版本不会处理新增持久任务，恢复新版本后再排空。业务变更通过显式补偿撤销；不要直接恢复旧数据库备份覆盖发布后新增业务数据。

## 配置与业务质量状态

邮件自动云模型调用保留发布前的关闭状态。新邮件自动异步执行规则分析，详情页可手动调用所选邮件模型；OCR按钮按次发送所选附件。需要扩大自动云调用范围时，可由操作者在邮件规则页开启对应选项。

目前没有完整人工标准答案，因此真实分类/字段/关联准确率仍是待评测状态。标注、冻结、分路径及上下文对照工具已具备。训练、实测自动放行阈值和正式订单系统写入按原方案依赖业务数据与目标接口契约，当前保留订单草稿和人工确认流程，不作准确率或全自动正式建单承诺。

## 重复检查命令

```powershell
dotnet build tests/AiBot.Tests/AiBot.Tests.csproj --no-restore -p:OutDir=D:/Ai_Bot/aibot.Li/output/mail-complete/verified/bin/net10.0/
dotnet output/mail-complete/verified/bin/net10.0/AiBot.Tests.dll --mail-sorting --postgres
dotnet output/mail-complete/verified/bin/net10.0/AiBot.Tests.dll --mail-environment
```

Windows受限令牌无法取得SSPI/DPAPI凭据时，TLS集成检查及实际密钥探测需在正常用户令牌运行；生产证书校验保持启用，测试证书放宽仅存在于环回测试工厂中。
