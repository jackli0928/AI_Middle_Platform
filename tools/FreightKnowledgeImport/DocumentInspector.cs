using System.Text;
using ExcelDataReader;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

internal static class DocumentInspector
{
    public static int Run(IEnumerable<string> paths)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        foreach (var path in paths)
        {
            Console.WriteLine("FILE " + Path.GetFileName(path));
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                using var document = PdfDocument.Open(path);
                Console.WriteLine($"PAGES {document.NumberOfPages}");
                foreach (var page in document.GetPages())
                    Console.WriteLine($"PAGE {page.Number}\n{ContentOrderTextExtractor.GetText(page)}\nENDPAGE");
                continue;
            }
            using var stream = File.OpenRead(path);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            do
            {
                Console.WriteLine("SHEET " + reader.Name);
                var rowNo = 0;
                var populated = 0;
                while (reader.Read())
                {
                    rowNo++;
                    var cells = Enumerable.Range(0, reader.FieldCount)
                        .Select(i => $"{i + 1}:{Convert.ToString(reader.GetValue(i))?.Trim()}")
                        .Where(x => !x.EndsWith(':')).ToArray();
                    if (cells.Length == 0) continue;
                    populated++;
                    Console.WriteLine($"ROW {rowNo} " + string.Join(" | ", cells));
                }
                Console.WriteLine($"END SHEET {reader.Name} ROWS {rowNo} POPULATED {populated}");
            } while (reader.NextResult());
        }
        return 0;
    }
}
