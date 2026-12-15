using AiBot.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailSorting
{
    public async Task<IReadOnlyList<MailTrainingReviewCase>> TrainingReviewCasesAsync(CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var ids = new List<Guid>();
        await using (var command = new NpgsqlCommand("SELECT id FROM ai_bot.sorted_mail WHERE review->>'confirmed'='true' ORDER BY received_at DESC,id LIMIT 100", Connection))
        await using (var reader = await command.ExecuteReaderAsync(ct)) while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        var rows = new List<MailTrainingReviewCase>();
        foreach (var id in ids)
        {
            var mail = (await FindAsync(id, ct))!;
            if (mail.Review?.Confirmed != true) continue;
            var sources = new Dictionary<string, string> { ["subject"] = mail.Subject, ["body"] = MailIntentRules.CurrentBody(mail.Analysis.Body) };
            for (var i = 0; i < mail.Analysis.Attachments.Count; i++) sources["attachment-" + i] = mail.Analysis.Attachments[i].Preview;
            var accepted = new Dictionary<string, MailTrainingEvidence>(); var qa = new List<string>();
            foreach (var (key, effective) in MailEffectiveFields.Resolve(mail.Analysis, mail.Review, confirmedOnly: true))
            {
                if (effective.Source.Contains("默认") || effective.Source.Contains("自动计算")) continue;
                var candidate = mail.Analysis.Fields.First(f => f.Key == key).Candidates.FirstOrDefault(c => MailValueNormalizer.Equivalent(key, c.Value, effective.Value));
                var raw = candidate?.RawValue ?? candidate?.Value;
                var source = candidate is null ? default : sources.FirstOrDefault(s => candidate.Evidence.Length > 0 && s.Value.Contains(candidate.Evidence, StringComparison.Ordinal));
                if (candidate is null || candidate.SourceMailId is not null || raw is null || source.Key is null || !candidate.Evidence.Contains(raw, StringComparison.Ordinal)) { qa.Add(key + ":历史继承、人工补录或缺少可验证当前原文"); continue; }
                accepted[key] = new(effective.Value, raw, source.Key, candidate.Evidence, source.Value.IndexOf(candidate.Evidence, StringComparison.Ordinal), candidate.Evidence.Length);
            }
            qa.Add("业务人员仍需完整标注字段、核对订单分组及附件；复核状态不能代替训练质量审核。");
            rows.Add(new(mail.Id.ToString("N"), mail.Analysis.References.LastOrDefault() ?? mail.Fingerprint, "test", mail.Subject, mail.Analysis.Body,
                mail.Review!.Category, new Dictionary<string, string>(), false, accepted, qa, mail.Analysis.Attachments, mail.Revision));
        }
        return rows;
    }
}
