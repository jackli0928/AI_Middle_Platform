# 邮件分拣第二批交付：分类、评测、订单草稿

日期：2026-12-15。承接 [首批交付](mail-sorting-phase1-delivery.md) 与 [更新方案](mail-sorting-update-plan.md)。本批代码未部署到当前业务数据库或运行进程。

## 已落地能力与结论对应

| 原方案证据 | 本批实现 | 边界 |
| --- | --- | --- |
| E1 地址固定压过内容 | 分开保存 RoutingCategory、ContentCategory、Intents、LockedCategory 和 LockSource；增加询价、其他分类与多意图记录；显式解除旧分类锁定入口 | 仍为规则启发式，不承诺完整语言理解；旧记录不批量解锁 |
| E2 有效值分散 | MailEffectiveFields.Resolve 用于列表摘要、详情、历史版本对照；历史继承继续只采用已确认人工修改；恢复历史值生成新的待复核草稿 | 恢复不覆盖原分析或已生效的订单事件；不恢复未知冲突为确定事实 |
| E5/E6 模型只看固定前缀 | 当前正文与历史引文分开；按字段别名对重叠片段排序，最多选6份可读附件；校验引用同时存在于发送片段和原始来源 | 只做相关片段选取，尚未实现跨订单历史语义检索；所有遗漏有提示 |
| E7 单封数据模型 | 新增订单草稿、邮件票段关联和业务事件；同票多封、一封多票通过人工关联和按字段选择实现 | 不自动判断跨客户订单归属；不自动建正式订单；不自动合并草稿 |
| E8 无标准答案无法测准确率 | 增加 JSONL 离线评测工具、规则导出、测试集隔离检查、分类混淆与字段 precision/recall、数据与规则哈希 | 附带2条合成示例，只证明工具可用；没有真实标注集就没有生产准确率 |
| E9 管线不透明 | 主流程的分析阶段移至 PostgresMailSorting.Pipeline.cs，记录 MIME、历史、规则、解析器、托书、内容意图、所选模型阶段 | 这是显式化和初步拆分，Python仍为兼容适配路径；尚未完成所有阶段的可替换接口及真实样本对照 |

## 使用流程

1. 邮件详情可以查看路由、内容分类、检出意图和分类约束；旧固定分类可通过“解除分类锁定并按内容重新识别”处理。该动作保留人工字段、重置复核，并同步复核分类，避免列表仍显示旧分类。
2. 进入“关联订单草稿 / 按票段拆分”，填写客户/业务范围和草稿名称，或明确选择已有草稿。
3. 输入票段标识及人工关联依据，仅选择属于该票的字段值。可在有冲突的候选中选择该票值，也可使用已确认人工值。缺少证据、未知字段、已清空字段或无效类型会被拒绝。
4. 选择补充、变更、确认资料或取消，生成待核对建议。补充不能覆盖不同已有值；确认/取消不能夹带字段修改。
5. 在草稿详情核对前后值、邮件证据、来源版本后人工应用。提出建议本身不修改草稿。确认资料必须满足字段目录必填要求；“确认资料”不是航空公司订舱已确认。
6. 一封多票邮件为各票分别新建/选择草稿及票段，分别选字段。此方式为人工拆分；尚未实现 AI 自动分票。

模型接口配置与机器人继续共用，但邮件使用自己的 RecognitionModelId、邮件提示词和 IMailAiCompletionClient，不继承机器人模型选择或会话。

## 数据与并发

- 新增迁移 20261215000200_AddMailOrderDrafts：mail_order_draft、mail_order_link、mail_order_event。未改动机器人、报价或知识库数据表。
- 草稿存储当前有效字段，字段携带来源邮件、来源版本、来源类型和证据。事件保存变更前后值和操作人，已应用事件不因重分析自动重放。
- 创建表单携带创建键，相同键重复提交不重复建草稿；同来源版本、票段、订单版本及内容的重复建议返回原事件；重复应用不再次推进版本。
- 应用时锁定草稿和事件，校验目标订单版本和来源邮件版本；任一变化会拒绝旧建议。跨连接并发应用同版本建议只有一项成功。
- 旧建议可以拒绝；已取消草稿不再接受新应用。已应用事件的撤销/补偿、草稿合并及关联迁移尚未实现，不能通过删除审计记录代替。
- 列表最多100份、事件及关联最多200条、邮件历史最多100版；当前为首版有界查询，后续大量数据需要增加分页。

按既有 EF 迁移机制部署，或在此前迁移完成后执行 [010增量脚本](010_add_mail_order_drafts.sql)。新建表以原邮件数据的访问及备份要求保护。不要在未应用迁移的旧库直接启用新页面。

## 离线标注与评测

已按用户提供的桌面“邮件分拣模板”目录读取模板和操作说明，盘点56个EML出现项，内容去重28封，其中26封在12MB限制内完成离线回放，2封超限。包含嵌套ZIP的读取不解压或修改原目录。原始内容、候选与待标注模板保存在本地 output/mail-phase2/corpus，不提交Git。

原目录为业务模板与操作说明，未发现逐字段人工答案表。已生成 private-labeling-template.jsonl：expectedCategory为空、expectedFields为空、fullyAnnotated=false；当前识别结果仅放在 suggested 字段，不能直接算作答案。业务人员确认并完整标注后才可进入准确率评测。

样本回放发现并修正两项新意图规则问题：费用段“报价/运价”误触发询价、尾部UNSUBSCRIBE页脚误触发其他邮件。修正后26封分类分布为18订舱申请、3文件检查、5待分拣；相比本批意图增强前的相同原生解析结果，6封分类改变。这是分布与差异报告，不是准确率。15个附件有不可完整预览提示，未把这些内容视为识别成功。

JSONL 每行一条，字段：id（唯一）、threadId、split（train/dev/test）、subject、body、expectedCategory、expectedFields、fullyAnnotated=true。可选 attachments（name/preview/note）、mailDate（ISO日期）。expectedFields 是此样本全部应提取的原文事实字段；缺失字段省略，不把默认和计算值当原文事实。样本需脱敏并由业务人员确认；同订单的线程还应在人工分组时归入同一数据分区，工具仅能检查所提供的 threadId。

```powershell
dotnet build tests/AiBot.Tests/AiBot.Tests.csproj --no-restore -p:OutDir=D:/Ai_Bot/aibot.Li/output/mail-phase2/tests/bin/net10.0/
dotnet output/mail-phase2/tests/bin/net10.0/AiBot.Tests.dll --mail-sorting --postgres
dotnet output/mail-phase2/tests/bin/net10.0/AiBot.Tests.dll --mail-evaluate tests/AiBot.Tests/Fixtures/mail-evaluation-example.jsonl
# 从邮件规则页导出规则后，可指定规则快照：
dotnet output/mail-phase2/tests/bin/net10.0/AiBot.Tests.dll --mail-evaluate labeled-mails.jsonl --mail-rules mail-rules.json
# 盘点私有模板和嵌套ZIP，输出原文与标注草稿（输出目录不要提交Git）：
dotnet output/mail-phase2/tests/bin/net10.0/AiBot.Tests.dll --mail-corpus 'C:/Users/Administrator/Desktop/邮件分拣模板' output/mail-phase2/corpus
```

评测只统计test分区，拒绝同线程跨分区或不完整标注；输出每类混淆、待复核数量、逐字段分母、precision/recall、冲突及错误样本ID。不调用模型、Python或数据库，因此只评价显式声明的 .NET 规则路径，不将结果外推到其他路径。

## 验证与后续工作

编译0警告0错误；79项邮件专项检查通过，包含空库迁移、原流程回归、分类解锁、并发应用、人工多票拆分、来源过期、幂等、登录和防伪、页面及历史恢复。模型依然使用模拟接口验证协议和隔离，无真实模型语义准确率结论。26封真实模板完成原生离线回放；2条合成评测示例可成功输出报告。

真实样本标注和生产基线仍待输入；跨线程候选关联、跨客户编号作用域规则、订单关联建议、完整管线适配、异步任务、OCR、AI自动分票、草稿合并/补偿、正式订单接口、有限自动化门槛和微调实验尚未交付。应先用标注样本检验本批分类与字段行为，再决定哪些场景允许自动关联或应用。
