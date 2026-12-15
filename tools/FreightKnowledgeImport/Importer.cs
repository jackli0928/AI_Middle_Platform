using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiBot.Domain;
using AiBot.Infrastructure;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;

internal static class Importer
{
    private const string Actor = "workbook-import";

    public static async Task<int> RunAsync(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length != 3 || args[0] is not ("--plan" or "--apply"))
        {
            Console.Error.WriteLine("用法: FreightKnowledgeImport --plan|--apply <操作指引.xlsx> <板尺寸.xls>");
            return 2;
        }
        var guidePath = Path.GetFullPath(args[1]);
        var platePath = Path.GetFullPath(args[2]);
        if (!File.Exists(guidePath) || !File.Exists(platePath))
            throw new FileNotFoundException("指定的两份原始文件必须存在。");
        var guide = ReadWorkbook(guidePath);
        var plate = ReadWorkbook(platePath);
        var candidates = new[] {
            new WorkbookImport(guidePath, guide, GuideArticles(guide).ToArray()),
            new WorkbookImport(platePath, plate, PlateArticles(plate).ToArray())
        };
        foreach (var candidate in candidates)
            Console.WriteLine($"{Path.GetFileName(candidate.Path)}: {candidate.Sheets.Count} 工作表，"
                + $"{candidate.Articles.Length} 待审核知识条目，"
                + $"{candidate.Sheets.Count(x => x.Rows.Count == 0)} 个无可提取单元格的工作表，"
                + $"SHA-256 {candidate.Hash}");
        if (args[0] == "--plan") return 0;
        await ApplyAsync(candidates);
        return 0;
    }

    private static async Task ApplyAsync(IReadOnlyList<WorkbookImport> candidates)
    {
        var webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AiBot.Web"));
        var configPath = Path.Combine(webRoot, "appsettings.Local.json");
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()
            ?? throw new InvalidOperationException("缺少 PostgreSQL 连接字符串。");
        var options = new DbContextOptionsBuilder<BotDbContext>()
            .UseNpgsql(connection, x => x.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options;
        await using var db = new BotDbContext(options);
        await db.Database.MigrateAsync();
        var storage = Path.Combine(webRoot, "App_Data", "freight-knowledge");
        Directory.CreateDirectory(storage);
        var createdFiles = new List<string>();
        await using var transaction = await db.Database.BeginTransactionAsync();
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
                        "中国·深圳（原文件所述库区；待核）", "用户提供的历史操作资料；现行适用性待人工复核。",
                        SourceBody(candidate.Sheets), null, "用户提供，原文件未标注统一发布机构", "",
                        "完整工作簿；工作表索引见正文", null, null, Actor);
                    var stored = Guid.NewGuid().ToString("N") + Path.GetExtension(candidate.Path).ToLowerInvariant();
                    var target = Path.Combine(storage, stored);
                    File.Copy(candidate.Path, target);
                    createdFiles.Add(target);
                    await using var copied = File.OpenRead(target);
                    if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(copied)), candidate.Hash,
                            StringComparison.OrdinalIgnoreCase))
                        throw new IOException("复制后的原始文件校验失败。");
                    source.AttachFile(Path.GetFileName(candidate.Path), stored, candidate.Hash);
                    db.FreightKnowledgeRecords.Add(source);
                    db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(source, Actor));
                    await db.SaveChangesAsync();
                    Console.WriteLine($"已登记原件: {source.Title} ({source.Id})");
                }
                else Console.WriteLine($"原件已存在，按 SHA-256 复用: {source.Title} ({source.Id})");

                var existingLocators = (await db.FreightKnowledgeRecords.AsNoTracking()
                        .Where(x => x.Kind == "article" && x.SourceId == source.Id)
                        .Select(x => x.SourceLocator).ToListAsync()).ToHashSet(StringComparer.Ordinal);
                var inserted = 0;
                foreach (var item in candidate.Articles)
                {
                    if (!existingLocators.Add(item.Locator)) continue;
                    var article = new FreightKnowledgeRecord();
                    article.Update("article", item.Title, "air", "air", item.Type,
                        "中国·深圳（原文件所述库区；待核）", item.Applicability, item.Body,
                        source.Id, "用户提供的原始工作簿", "", item.Locator,
                        null, null, Actor);
                    db.FreightKnowledgeRecords.Add(article);
                    db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(article, Actor));
                    inserted++;
                }
                await db.SaveChangesAsync();
                Console.WriteLine($"新增待审核条目: {inserted}；跳过重复: {candidate.Articles.Length - inserted}");
            }
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            foreach (var file in createdFiles) if (File.Exists(file)) File.Delete(file);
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
                throw new InvalidOperationException($"导入核对失败：{source.Title} 缺少待审核条目。");
            var storedPath = Path.Combine(storage, source.StoredFileName);
            await using var storedFile = File.OpenRead(storedPath);
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(storedFile)), candidate.Hash,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"导入核对失败：{source.Title} 原件校验值不一致。");
            Console.WriteLine($"核对通过: {source.Title}；{candidate.Articles.Length} 条草稿；原件 SHA-256 匹配。");
        }
    }

    private static List<Sheet> ReadWorkbook(string path)
    {
        var sheets = new List<Sheet>();
        using var stream = File.OpenRead(path);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        do
        {
            var rows = new List<Row>();
            var rowNumber = 0;
            while (reader.Read())
            {
                rowNumber++;
                var cells = Enumerable.Range(0, reader.FieldCount)
                    .Select(i => new Cell(i + 1, Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)?.Trim() ?? ""))
                    .Where(x => x.Value.Length > 0).ToArray();
                if (cells.Length > 0) rows.Add(new Row(rowNumber, cells));
            }
            sheets.Add(new Sheet(reader.Name, rows));
        } while (reader.NextResult());
        return sheets;
    }

    private static IEnumerable<Article> GuideArticles(IReadOnlyList<Sheet> sheets)
    {
        foreach (var sheet in sheets)
        {
            if (sheet.Rows.Count == 0) continue;
            if (Regex.IsMatch(sheet.Name, "^[A-Z0-9]{2,3}(?:\\(DHL\\))?$", RegexOptions.CultureInvariant))
                yield return new Article($"{sheet.Name} 出港库区航班操作指引（历史资料）", "sop",
                    $"仅供 {sheet.Name} 相关出港库区操作复核；具体航班、机型、时效及收运规则需向航司确认。",
                    $"{sheet.Name} 工作表", SheetBody(sheet));
            else if (sheet.Name == "各航空公司承运危险品统计")
            {
                foreach (var row in sheet.Rows.Where(x => x.Number >= 3 && x.Cell(2).Length > 0))
                {
                    var carrier = row.Cell(2);
                    yield return new Article($"{carrier} 危险品承运统计（历史资料）", "rule",
                        $"仅为原表中 {carrier} 的历史记录；危险品与锂电收运须依现行航司规定逐票核实。",
                        $"{sheet.Name} 第{row.Number}行", RowBody(sheet.Name, row));
                }
            }
            else if (sheet.Name == "出港库区温控药品操作")
                yield return new Article("出港库区温控药品操作要点（历史资料）", "sop",
                    "仅供原文件所述库区温控药品操作复核；原表注明 2021-10-30 更新，现行性待核。",
                    $"{sheet.Name} 工作表", SheetBody(sheet));
            else if (sheet.Name == "宽体窄体机")
                yield return new Article("宽体与窄体机型分类（原表参考）", "reference",
                    "原表的机型说明；具体航班机型与装载能力不得据此直接判定。",
                    $"{sheet.Name} 工作表", SheetBody(sheet));
            else if (sheet.Name == "三字代码查询")
                yield return new Article("国际机场三字代码（原表历史对照）", "reference",
                    "原工作簿的机场代码对照；机场名称与代码需在实际业务中核验。",
                    $"{sheet.Name} 工作表", SheetBody(sheet));
        }
    }

    private static IEnumerable<Article> PlateArticles(IReadOnlyList<Sheet> sheets)
    {
        var sheet = sheets.Single(x => x.Name == "Sheet2");
        foreach (var group in sheet.Rows.Where(x => x.Number >= 2 && x.Cell(1).Length > 0 && x.Cell(2).Length > 0)
                     .GroupBy(x => x.Cell(1), StringComparer.OrdinalIgnoreCase))
        {
            var lines = group.Select(row => $"Sheet2 第{row.Number}行｜机型 {row.Cell(1)}｜板型 {row.Cell(2)}"
                + $"｜板底面长度 {row.Cell(3)} cm｜宽度 {row.Cell(4)} cm｜高度 {row.Cell(5)} cm"
                + $"｜收口高度 {row.Cell(6)} cm");
            yield return new Article($"{group.Key} 板型尺寸（原表参考）", "reference",
                $"仅对应原表列出的 {group.Key} 与板型；尺寸不是单件限重或可装载性结论，实际收运须核对机型、板位及航司要求。",
                $"Sheet2 机型 {group.Key}", string.Join(Environment.NewLine, lines));
        }
    }

    private static string SourceBody(IReadOnlyList<Sheet> sheets) => "原件由用户提供，未确认统一发布日期及现行有效性。"
        + Environment.NewLine + "以下是工作表索引；无可提取文字的工作表保留在原件中，须人工查看图片后再整理规则。"
        + Environment.NewLine + string.Join(Environment.NewLine,
            sheets.Select(x => $"{x.Name}｜可提取内容行 {x.Rows.Count}"
                + (x.Rows.Count == 0 ? "｜未提取到单元格文字，可能为图片/图表/空表" : "")));

    private static string SheetBody(Sheet sheet) => $"原件工作表：{sheet.Name}。以下按原单元格位置保留文字，未将“同左”等写法推断为新规则。"
        + Environment.NewLine + string.Join(Environment.NewLine, sheet.Rows.Select(x => RowBody(sheet.Name, x)));

    private static string RowBody(string sheet, Row row) => $"{sheet} 第{row.Number}行｜"
        + string.Join("｜", row.Cells.Select(x => $"{ColumnName(x.Column)}列: {x.Value}"));

    private static string ColumnName(int index)
    {
        var name = "";
        while (index > 0) { index--; name = (char)('A' + index % 26) + name; index /= 26; }
        return name;
    }

    private sealed record Cell(int Column, string Value);
    private sealed record Row(int Number, Cell[] Cells)
    {
        public string Cell(int column) => Cells.FirstOrDefault(x => x.Column == column)?.Value ?? "";
    }
    private sealed record Sheet(string Name, List<Row> Rows);
    private sealed record Article(string Title, string Type, string Applicability, string Locator, string Body);
    private sealed record WorkbookImport(string Path, IReadOnlyList<Sheet> Sheets, Article[] Articles)
    {
        public string Hash { get; } = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path)));
    }
}
