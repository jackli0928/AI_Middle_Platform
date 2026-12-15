using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiBot.Domain;
using AiBot.Infrastructure;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

internal static class AirKnowledgeImporter
{
    private const string Actor = "air-document-import";
    private static readonly string[] TkFields = [
        "深冷库", "0–4°C 库", "2–8°C 库", "15–25°C 库", "被动温控操作",
        "主动温控操作", "QEP 认证站点", "CEIV Pharma 认证站点", "GDP 认证站点"
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length != 4 || args[0] is not ("--air-plan" or "--air-apply"))
        {
            Console.Error.WriteLine("用法: --air-plan|--air-apply <TK温控.pdf> <广州始发CZ腹舱计划表.xls> <CZ温控站点汇总.xls>");
            return 2;
        }
        var paths = args[1..].Select(Path.GetFullPath).ToArray();
        if (paths.Any(x => !File.Exists(x))) throw new FileNotFoundException("指定的三份空运资料必须存在。");
        var tk = TkCandidate(paths[0]);
        var schedule = ScheduleCandidate(paths[1]);
        var czTemp = CzTemperatureCandidate(paths[2]);
        var candidates = new[] { tk, schedule, czTemp };
        foreach (var item in candidates)
        {
            if (item.Articles.Any(x => x.Title.Length > 240 || x.Body.Length > 30_000 || x.Locator.Length > 300)
                || item.Articles.GroupBy(x => x.Locator, StringComparer.Ordinal).Any(x => x.Count() > 1))
                throw new InvalidDataException($"{Path.GetFileName(item.Path)} 存在超长或重复来源位置的条目。");
        }
        if (czTemp.Articles.Any(x => Regex.IsMatch(x.Body,
                @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}|(?<!\d)\d{7,}(?!\d)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("CZ 温控站点知识正文中仍有联系方式，已停止导入。");
        if (!tk.Articles.Any(x => x.Title.StartsWith("TK LGW ") &&
                x.Body.Contains("0–4°C 库：原表标记具备，仍须确认"))
            || !tk.Articles.Any(x => x.Title.StartsWith("TK VCP ") &&
                x.Body.Contains("主动温控操作：原表要求向特殊货部门核实"))
            || !schedule.Articles.Any(x => x.Title.StartsWith("CZ657 ") && x.Body.Contains("第二部分锂电"))
            || !czTemp.Articles.Any(x => x.Title.StartsWith("CZ SZX ") && x.Body.Contains("72H")))
            throw new InvalidDataException("关键样本行与原件不符，已停止导入。");
        foreach (var item in candidates)
            Console.WriteLine($"{Path.GetFileName(item.Path)}: {item.Articles.Count} 条待审核条目；SHA-256 {item.Hash}");
        if (args[0] == "--air-plan") return 0;
        await ApplyAsync(candidates);
        return 0;
    }

    private static Candidate TkCandidate(string path)
    {
        using var document = PdfDocument.Open(path);
        var articles = new List<Article>();
        var stations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in document.GetPages())
        {
            var lines = ContentOrderTextExtractor.GetText(page).Split('\n');
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (!Regex.IsMatch(line, "^[A-Z]{3}\\s")) continue;
                line = Regex.Replace(line, @"(?<=\s)\*\s+\*(?=\s|$)", "**");
                line = Regex.Replace(line, @"✔\s+\*(?!\*)", "✔*");
                var parts = Regex.Split(line, @"\s+");
                if (parts.Length < 11 || parts[^9..].Any(x => x is not ("X" or "✔" or "✔*" or "**")))
                    throw new InvalidDataException($"TK 矩阵第 {page.Number} 页行无法可靠拆分：{raw}");
                var code = parts[0];
                if (!stations.Add(code)) throw new InvalidDataException($"TK 站点代码重复：{code}");
                var name = string.Join(' ', parts[1..^9]);
                var statuses = parts[^9..];
                var body = $"来源：Turkish Cargo 站点温控保障矩阵，第 {page.Number} 页，站点 {code} {name}。"
                    + Environment.NewLine + string.Join(Environment.NewLine,
                        TkFields.Select((field, i) => $"{field}：{TkValue(statuses[i])}（原表符号 {statuses[i]}）"))
                    + Environment.NewLine + "原表脚注：* 需询证；** 订舱前向特殊货部门核实。主动温控能力取决于箱型；温控房间可用性在到货日可能变化。";
                articles.Add(new Article($"TK {code} {name} 温控站点能力（历史矩阵）",
                    $"第{page.Number}页 站点 {code}", body,
                    $"仅对应 TK 矩阵中的 {code} 站点；原件版本与当前能力待 TK 核实。", "reference"));
            }
        }
        if (articles.Count != 280) throw new InvalidDataException($"TK 矩阵站点行数变化：{articles.Count}，预期 280。");
        return new Candidate(path, "Turkish Cargo（原件标识）", "全球 TK 站点（历史矩阵）",
            $"Turkish Cargo 站点温控存储、操作及认证能力矩阵，共 {document.NumberOfPages} 页、{articles.Count} 个站点。"
            + "PDF 元数据创建于 2022-11-16，这不是业务生效日期。原表 * 表示需确认，** 表示订舱前向特殊货部门核实；主动温控受箱型限制，温控房间可用性可能变化。",
            articles);
    }

    private static string TkValue(string marker) => marker switch
    {
        "✔" => "原表标记具备",
        "X" => "原表标记不具备",
        "✔*" => "原表标记具备，仍须确认",
        "**" => "原表要求向特殊货部门核实",
        _ => throw new ArgumentException("TK 能力符号无法识别。")
    };

    private static Candidate ScheduleCandidate(string path)
    {
        var rows = ReadSheet(path);
        var articles = new List<Article>();
        var region = "";
        var irregularRows = new List<int>();
        foreach (var row in rows.Where(x => x.Number >= 2))
        {
            if (row.Cell(1).Length > 0) region = row.Cell(1);
            var flight = row.Cell(3);
            if (!Regex.IsMatch(flight, @"^\d{2,5}$"))
                throw new InvalidDataException($"CZ 计划第 {row.Number} 行航班号无效：{flight}");
            var destination = row.Cell(2);
            var time = row.Cell(6);
            var timeValid = Regex.IsMatch(time, @"^\d{1,2}:\d{2}-\d{1,2}:\d{2}(?:[+-]1)?$");
            if (!timeValid) irregularRows.Add(row.Number);
            var body = $"来源：广州始发 CZ 腹舱计划表 Sheet1 (2) 第 {row.Number} 行。"
                + $"\n区域：{region}；始发：广州；目的航站：{destination}；航班号：CZ{flight}。"
                + $"\n原表起止日期：{Display(row.Cell(4))}（未标注年份，不能按当前班期使用）。"
                + $"\n原表班期：{Display(row.Cell(5))}；当地时刻：{Display(time)}"
                + (timeValid ? "。" : "（格式待核，保留原文）。")
                + $"\n原表机型：{Display(row.Cell(7))}；计划备注：{Display(row.Cell(8))}；"
                + $"危险品备注：{Display(row.Cell(9))}。"
                + "\n班期、机型及危险品收运均须按实际航班和现行航司通知复核。";
            articles.Add(new Article($"CZ{flight} 广州→{destination} 腹舱计划（年份待核）",
                $"Sheet1 (2) 第{row.Number}行", body,
                $"广州始发 CZ{flight} 至 {destination}；原表日期缺少年份，禁止作为当前有效班期。", "reference"));
        }
        if (articles.Count != 121) throw new InvalidDataException($"CZ 航班行数变化：{articles.Count}，预期 121。");
        Console.WriteLine($"CZ 腹舱计划：{irregularRows.Count} 行时刻格式需人工复核（行号：{string.Join("、", irregularRows)}），原文已保留。");
        return new Candidate(path, "用户提供；文件未标注发布部门", "广州始发 CZ 腹舱历史计划",
            $"原表共 {articles.Count} 条航班计划，列含区域、航站、航班号、日期、班期、当地时刻、机型、备注及危险品备注。"
            + $"日期只写月日，未标注年份；另有 {irregularRows.Count} 行时刻格式不规范（行号：{string.Join("、", irregularRows)}）。不得据此推断当前航班、机型或危险品承运能力。",
            articles);
    }

    private static Candidate CzTemperatureCandidate(string path)
    {
        var rows = ReadSheet(path);
        var articles = new List<Article>();
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var region = "";
        foreach (var row in rows.Where(x => x.Number >= 4))
        {
            if (row.Cell(1).Length > 0) region = row.Cell(1);
            var city = row.Cell(3);
            if (city.Length == 0) throw new InvalidDataException($"CZ 温控汇总第 {row.Number} 行缺少城市。");
            var code = row.Cell(4);
            if (code.Length > 0 && !Regex.IsMatch(code, "^[A-Z]{3}$"))
                throw new InvalidDataException($"CZ 温控汇总第 {row.Number} 行代码需核对：{code}");
            if (code.Length > 0 && !codes.Add(code))
                throw new InvalidDataException($"CZ 温控汇总站点代码重复：{code}");
            var body = $"来源：CZ 腹舱全球各站点温控保障能力汇总 Sheet1 第 {row.Number} 行；文件名标注 2022-03-24 更新。"
                + $"\n区域：{region}；站点：{city}" + (code.Length > 0 ? $"（{code}）" : "（原表未填三字码）") + "。"
                + $"\n2–8°C 冷库：{Display(row.Cell(5))}；15–25°C 冷库：{Display(row.Cell(6))}；"
                + $"2–25°C 冷库：{Display(row.Cell(7))}；冷冻库：{Display(row.Cell(8))}。"
                + $"\n温控药品专用库及温度范围：{Display(row.Cell(9))}；"
                + $"温控药品操作区：{Display(row.Cell(12))}。"
                + $"\nE 型插电箱充电桩/插座：{Display(row.Cell(13))}；"
                + $"T 型干冰箱补冰及干电池：{Display(row.Cell(14))}；"
                + $"机坪温控车：{Display(row.Cell(15))}。"
                + $"\n仓储代理 CEIV Pharma：{Display(row.Cell(16))}；"
                + $"机坪代理 CEIV Pharma：{Display(row.Cell(17))}。"
                + $"\n原表冷库预定提前量：{Display(row.Cell(11))}；"
                + $"预定方式中的非联系方式说明：{Display(RemoveContactLines(row.Cell(10)))}；"
                + $"备注：{Display(RemoveContactLines(row.Cell(21)))}。"
                + "\n联系人姓名、电话、邮箱未写入可检索知识正文；请从受控原件核对最新联系方式及站点能力。";
            if (Regex.IsMatch(body, @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase))
                throw new InvalidDataException($"CZ 温控汇总第 {row.Number} 行仍含邮箱，已停止导入。");
            var station = code.Length > 0 ? $"{code} {city}" : city;
            articles.Add(new Article($"CZ {station} 温控保障能力（2022 历史汇总）",
                $"Sheet1 第{row.Number}行", body,
                $"仅对应原表 CZ {station} 站点；数据标注 2022-03-24 更新，现行能力与预约要求须人工复核。", "reference"));
        }
        if (articles.Count != 74) throw new InvalidDataException($"CZ 温控站点行数变化：{articles.Count}，预期 74。");
        return new Candidate(path, "用户提供；原表为 CZ 站点汇总", "CZ 全球温控保障能力（2022 历史汇总）",
            $"文件名标注 2022-03-24 更新，共 {articles.Count} 行站点能力记录。"
            + "原表含联系人姓名、电话和邮箱；仅完整原件保留这些字段，可检索知识正文不收录个人联系方式。"
            + "能力、CEIV 资质与预定提前量需按现行站点资料复核。", articles);
    }

    private static List<Row> ReadSheet(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var rows = new List<Row>();
        var number = 0;
        while (reader.Read())
        {
            number++;
            var cells = Enumerable.Range(0, reader.FieldCount)
                .ToDictionary(i => i + 1, i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)?.Trim() ?? "");
            if (cells.Values.Any(x => x.Length > 0)) rows.Add(new Row(number, cells));
        }
        if (reader.NextResult()) throw new InvalidDataException("输入工作簿新增工作表，需重新检查后导入。");
        return rows;
    }

    private static string RemoveContactLines(string value) => string.Join("；", value.Split('\n')
        .Select(x => x.Trim()).Where(x => x.Length > 0 && !x.Contains('@')
            && !Regex.IsMatch(x, @"(?<!\d)\+?\d[\d\s-]{6,}\d(?!\d)")));

    private static string Display(string value) => value.Length == 0 ? "原表未填" : value;

    private static async Task ApplyAsync(IReadOnlyList<Candidate> candidates)
    {
        var webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AiBot.Web"));
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(webRoot, "appsettings.Local.json")));
        var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()
            ?? throw new InvalidOperationException("缺少 PostgreSQL 连接字符串。");
        var options = new DbContextOptionsBuilder<BotDbContext>()
            .UseNpgsql(connection, x => x.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options;
        await using var db = new BotDbContext(options);
        await db.Database.MigrateAsync();
        var storage = Path.Combine(webRoot, "App_Data", "freight-knowledge");
        Directory.CreateDirectory(storage);
        var copiedFiles = new List<string>();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            foreach (var candidate in candidates)
            {
                var source = await db.FreightKnowledgeRecords.FirstOrDefaultAsync(x =>
                    x.Kind == "source" && x.FileSha256 == candidate.Hash);
                if (source is null)
                {
                    source = new FreightKnowledgeRecord();
                    source.Update("source", Path.GetFileName(candidate.Path), "air", "air", "reference",
                        candidate.Jurisdiction, "历史资料，当前适用性待人工审核。", candidate.SourceBody,
                        null, candidate.Publisher, "", "完整原件；条目带页码或行号", null, null, Actor);
                    var storedName = Guid.NewGuid().ToString("N") + Path.GetExtension(candidate.Path).ToLowerInvariant();
                    var storedPath = Path.Combine(storage, storedName);
                    File.Copy(candidate.Path, storedPath);
                    copiedFiles.Add(storedPath);
                    await using var copied = File.OpenRead(storedPath);
                    if (Convert.ToHexString(await SHA256.HashDataAsync(copied)) != candidate.Hash)
                        throw new IOException("原件复制后 SHA-256 校验失败。");
                    source.AttachFile(Path.GetFileName(candidate.Path), storedName, candidate.Hash);
                    db.FreightKnowledgeRecords.Add(source);
                    db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(source, Actor));
                    await db.SaveChangesAsync();
                    Console.WriteLine($"已登记来源: {source.Title} ({source.Id})");
                }
                else Console.WriteLine($"来源已存在，按 SHA-256 复用: {source.Title} ({source.Id})");
                var existing = (await db.FreightKnowledgeRecords.AsNoTracking()
                        .Where(x => x.Kind == "article" && x.SourceId == source.Id)
                        .Select(x => x.SourceLocator).ToListAsync()).ToHashSet(StringComparer.Ordinal);
                var added = 0;
                foreach (var item in candidate.Articles)
                {
                    if (!existing.Add(item.Locator)) continue;
                    var article = new FreightKnowledgeRecord();
                    article.Update("article", item.Title, "air", "air", item.Type,
                        candidate.Jurisdiction, item.Applicability, item.Body, source.Id,
                        candidate.Publisher, "", item.Locator, null, null, Actor);
                    db.FreightKnowledgeRecords.Add(article);
                    db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(article, Actor));
                    added++;
                }
                await db.SaveChangesAsync();
                Console.WriteLine($"新增草稿 {added} 条；跳过重复 {candidate.Articles.Count - added} 条。");
            }
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            foreach (var file in copiedFiles) if (File.Exists(file)) File.Delete(file);
            throw;
        }
        foreach (var candidate in candidates)
        {
            var source = await db.FreightKnowledgeRecords.AsNoTracking().SingleAsync(x =>
                x.Kind == "source" && x.FileSha256 == candidate.Hash);
            var locators = (await db.FreightKnowledgeRecords.AsNoTracking()
                .Where(x => x.Kind == "article" && x.SourceId == source.Id && x.Status == "draft")
                .Select(x => x.SourceLocator).ToListAsync()).ToHashSet(StringComparer.Ordinal);
            if (candidate.Articles.Any(x => !locators.Contains(x.Locator)))
                throw new InvalidOperationException($"导入后核对失败：{source.Title} 有草稿缺失。");
            await using var file = File.OpenRead(Path.Combine(storage, source.StoredFileName));
            if (Convert.ToHexString(await SHA256.HashDataAsync(file)) != candidate.Hash)
                throw new InvalidOperationException($"导入后核对失败：{source.Title} 原件校验不一致。");
            Console.WriteLine($"核对通过: {source.Title}；{candidate.Articles.Count} 条草稿；原件 SHA-256 匹配。");
        }
    }

    private sealed record Row(int Number, Dictionary<int, string> Cells)
    {
        public string Cell(int number) => Cells.GetValueOrDefault(number, "");
    }
    private sealed record Article(string Title, string Locator, string Body, string Applicability, string Type);
    private sealed record Candidate(string Path, string Publisher, string Jurisdiction, string SourceBody, IReadOnlyList<Article> Articles)
    {
        public string Hash { get; } = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path)));
    }
}
