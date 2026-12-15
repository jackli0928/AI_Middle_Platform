# 邮件分拣第四批交付：标注、冻结评测与实际模型验证

本批仅调整邮件解析、字段规范化及邮件专项验证工具。模型接口配置继续共用，邮件识别与OCR分别选择模型，调用与机器人分离。

## 结论与证据

- 实际已配置邮件模型的合成请求通过：接口连通、客户/日期提取、规则值及人工保护、多票隔离。多票测试发现模型返回 `42KG` 时数值字段被拒绝，现按字段维度处理单位并保留原始证据；修复后两票分别得到42、55，未写入根字段。错误维度及歧义逗号仍拒绝，避免盲目去除单位造成错误。
- 已保存密钥在完整Windows令牌下可解密并成功调用。受限进程的DPAPI失败不等于保存密钥失效，不需要再次保存。
- 桌面模板26封可解析样本已生成离线人工审阅页；预测值单独展示，不自动充当标准答案。页面初始加载及布局已检查，完整点击流程尚未完成自动验收。
- 当前没有完整人工金标准，因此不能报告真实准确率。新增审阅人、时间、原文引用、字段来源、派生说明、线程与订单分组校验，冻结时剔除预测并生成SHA-256清单。评测校验清单，阻止线程/订单跨分区泄漏，区分原文与派生字段，报告分类及字段指标与Wilson区间。
- 业务库只读检查发现仍缺6项邮件迁移；OCR未选择模型，旧Python及解析器配置路径不存在。未更改业务库或重启运行应用。

## 使用顺序

先构建邮件专项工具：

```powershell
dotnet build tests/AiBot.Tests/AiBot.Tests.csproj --no-restore -p:OutDir=D:/Ai_Bot/aibot.Li/output/mail-phase4/tests/bin/net10.0/
dotnet output/mail-phase4/tests/bin/net10.0/AiBot.Tests.dll --mail-sorting --postgres
```

1. 打开本地 `output/mail-phase4/annotation/review-ready.html`，逐封核对原文与附件，填写标准分类、字段证据、线程/订单组及审阅信息。保存为JSONL。页面禁止联网，不把邮件写入浏览器持久存储；下载文件和页面仍包含原文，应留在本地私有目录。
2. 将已审阅文件冻结（输出须使用新文件名，禁止覆盖旧基线）：

```powershell
dotnet output/mail-phase4/tests/bin/net10.0/AiBot.Tests.dll --mail-freeze output/mail-phase4/annotation/reviewed.jsonl output/mail-phase4/annotation/frozen-v1.jsonl
dotnet output/mail-phase4/tests/bin/net10.0/AiBot.Tests.dll --mail-evaluate output/mail-phase4/annotation/frozen-v1.jsonl --mail-manifest output/mail-phase4/annotation/frozen-v1.jsonl.manifest.json
```

这条评测命令测量本地规则路径，不代表AI、OCR或上下文路径成绩。补充真实确认、变更、取消、多票和扫描件后，应分别验证这些路径，不能混算未执行路径。

3. 在邮件规则中单独选择具有图片/PDF能力的OCR模型并验证；修正旧解析器路径或确认弃用。现有邮件识别模型合成验证已通过，无需重复保存密钥。
4. 在独立测试环境依序应用邮件迁移，验证收件游标、进程中断恢复、人工纠正与撤销。通过后再安排业务发布。
5. 依据冻结测试集与业务损失确定自动放行阈值、客户/字段范围和停止条件。未完成真实评测前保留人工审核；训练及正式业务建单仍需数据与目标系统契约。

## 验证边界

真实接口探测仅发送合成信息，没有发送原始业务邮件。原文审阅包、环境检查报告、密钥和配置均不提交Git。回归检查与真实模型合成测试只能证明所测行为，不能证明业务准确率达标或线上发布完成。
