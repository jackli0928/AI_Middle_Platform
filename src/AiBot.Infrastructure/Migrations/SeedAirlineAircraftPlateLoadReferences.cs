using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261211000200_SeedAirlineAircraftPlateLoadReferences")]
public sealed class SeedAirlineAircraftPlateLoadReferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Each row corresponds to one airline/aircraft scope in the supplied operations workbook.
        // Board gross weights and position/total-payload conditions are kept as source text;
        // MaxPieceKg must remain empty because it describes a different constraint.
        var rows = new (string Airline, string Aircraft, string Category, string Limits)[]
        {
            ("NH", "B787-800", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T"),
            ("NH", "B787-900", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T"),
            ("KR", "A320", "narrowbody_passenger", "单卡限重1.5T"),
            ("MU", "A330-200", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T"),
            ("MU", "B777", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T；来源标注为B777客机"),
            ("MU", "B777", "freighter", "Q4限重4075KG、Q5限重6.8T、Q6限重3.5T；来源标注为B777货机"),
            ("RU", "B747-800", "freighter", "A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、T板限重2040KG"),
            ("W5", "A340-300", "widebody_passenger", "PAG限重4T、FLA限重不超3T、AKE限重不超1.5T；原文注明同机型可装PMC板"),
            ("W5", "A340-600", "widebody_passenger", "PAG限重4T、FLA限重不超3T、AKE限重不超1.5T；原文注明同机型可装PMC板"),
            ("F7", "A330-200", "widebody_passenger", "PMC限重4.5T、PAG限重4T、AKE限重1.5T"),
            ("CI", "A330-300", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T"),
            ("CI", "B747-400", "freighter", "A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、T板限重2040KG、PYB限重1.8T"),
            ("BR", "A330-200", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T；原表标题为“立荣航空/BR”，航司名称与代码需核对"),
            ("BR", "B777-200", "freighter", "Q4限重4075KG、Q5限重6.8T、Q6限重3.5T；原表标题为“立荣航空/BR”，航司名称与代码需核对"),
            ("CZ", "A330-300", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T"),
            ("CZ", "B777-200", "freighter", "Q4限重4075KG、Q5限重6.8T、Q6限重3.5T；Q4板型两个小边1m高后需要向里各收10cm"),
            ("PO", "B777-200", "freighter", "J1限重4075KG、J4限重6.8T、J3限重3.5T"),
            ("PO", "B747", "freighter", "A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T"),
            ("O3", "B747", "freighter", "A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、T板限重1790KG"),
            ("O3", "B757", "freighter", "C1限重2716KG、C板限重2948KG（其中有2块重量可以打到4264KG）、C15限重2948KG"),
            ("O3", "B767", "freighter", "双排：A1限重2068KG、A17限重1953KG；A2-A5区域限重4851KG，单板最大3701KG，同位置左右两板合计不超4851KG；A6-A7区域限重6802KG，单板最大5225KG；A8-A12区域限重4851KG，单板最大3701KG；DQF箱限重2449KG，LD限重4.5T"),
            ("5X", "B747", "freighter", "A1/A2限重3T、AMD限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、T板限重1790KG"),
            ("5X", "B757", "freighter", "主舱前7块AAZ/AAY限重3082KG、中2块3628KG、后6块2494KG（业载小于22679KG）；业载大于22679KG时分别限重3400KG、4180KG、2945KG"),
            ("5X", "B767", "freighter", "双排：上舱机头2块AAY分别限重2714KG；中间4块AAD区域限重6010KG；主舱其余AAD位置区域限重3855KG"),
            ("HU", "A330-300", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T；因航线原因，具体板箱限重需跟海航同事确认"),
            ("HU", "B787-800", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T；因航线原因，具体板箱限重需跟海航同事确认"),
            ("HU", "B787-900", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T；因航线原因，具体板箱限重需跟海航同事确认"),
            ("FX", "", "unspecified", "AMJ限重最重6.8T、AAY限重3T；原表未注明具体机型"),
            ("SQ", "A330-200", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T"),
            ("ZH", "A330", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T"),
            ("ZH", "A320", "narrowbody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T"),
            ("OZ", "A330", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T、DQF限重2.4T"),
            ("OZ", "B767", "widebody_passenger", "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T、DQF限重2.4T"),
            ("CA", "B777", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T；来源标注为B777客机"),
            ("KE", "A330-300", "widebody_passenger", "PMC限重5T、PAG限重4.5T、PLA限重2.5T、AKE限重1.5T"),
            ("TK", "A330-200", "freighter", "U板限重2.5T、S板限重3.7T、T板限重3T、H板限重不超4.2T、PRR/PRL限重2.5T、LD限重不超4T、PRA限重7.5T且主舱需有2块板小于2T"),
            ("HY", "B767", "unspecified", "双排：A1限重2068KG、A17限重1953KG；A2-A5区域两板合计不超3701KG；A6-A7区域限重5225KG；A8-A12区域限重3701KG；DQF箱/FQA板限重2449KG，LD限重4.5T"),
            ("CV", "B747", "freighter", "A1限重2.5T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、T板限重1.8T"),
            ("I9", "B737-300", "unspecified", "AKE箱限重1450KG、C板最低限重2150KG（其中C板最重可以打到4172KG）；“最低”口径需人工核对"),
            ("KD", "MD-11", "freighter", "AMJ最大限重6.8T、13C限重4536KG、14C限重3176KG"),
            ("GI", "B737-300", "unspecified", "AKE箱限重1450KG、C板最低限重2150KG（其中1块C板最重可以打到4172KG）；“最低”口径需人工核对"),
            ("GI", "B737-400", "unspecified", "C板最低限重2721KG（其中2块C板最重可以打到4173KG）、C11限重2268KG；“最低”口径需人工核对"),
            ("GI", "B737-800", "unspecified", "C1限重1500KG、C板最低限重2267KG（其中2块C板最重可以打到4499KG）、C11限重2267KG、AKE箱限重1586KG；“最低”口径需人工核对"),
            ("N4", "B777", "widebody_passenger", "PMC限重4.5T、PAG限重4T、AKE限重1.5T；来源标注为B777客机"),
            ("NO", "B787-900", "widebody_passenger", "PMC限重4.5T、PAG限重4T、AKE限重1.5T"),
            ("XJ", "A330-300", "widebody_passenger", "PMC限重4.5T、PAG限重4T、AKE限重1.5T"),
            ("2Y", "B737-300", "unspecified", "P1限重1814KG、P2-P8限重2948KG（其中P5、P6最重可操作3628KG）"),
            ("2Y", "B737-400", "unspecified", "P1、P10限重1814KG、P2-P9限重2948KG（其中P5、P6最重可操作3628KG）"),
            ("PR", "A330-300", "widebody_passenger", "PMC限重3.5T、PAG限重3.5T、AKE限重1.5T"),
            ("N7", "B737-300", "unspecified", "P1-P3限重2585KG、P4-P5限重4172.3KG、P6-P8限重2267.6KG")
        };
        var rawLimits = new Dictionary<string, string>
        {
            ["NH"] = "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T",
            ["KR"] = "单卡限重1.5T",
            ["MU"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T / Q4限重4075KG、Q5限重6.8T、Q6限重3.5T",
            ["RU"] = "A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、限重T板2040KG",
            ["W5"] = "PAG限重4T、FLA限重不超3T、AKE限重不超1.5T",
            ["F7"] = "PMC限重4.5T、PAG限重4T、AKE限重1.5T",
            ["CI"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T / A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、限重T板2040KG、PYB限重1.8T",
            ["BR"] = "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T / Q4限重4075KG、Q5限重6.8T、Q6限重3.5T",
            ["CZ"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T / Q4限重4075KG、Q5限重6.8T、Q6限重3.5T",
            ["PO"] = "B777:J1限重4075KG、J4限重6.8T、J3限重3.5T\nB747:A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T",
            ["O3"] = "B747:A1/A2限重3T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、限重T板1790KG\nB757:C1限重2716KG、C板限重2948KG（其中有2块重量可以打到4264KG）、C15限重2948KG\nB767（双排）:A1限重2068KG、A17限重1953KG、A2-A5区域限重4851KG，单板最大限重3701KG（以A2为例，A2分A2L/A2R，A2L/A2R单板最大限重3701KG，但是A2L+A2R两板合计重量不能超过4851KG）、A6-A7区域限重6802KG，单板最大限重5225KG、A8-A12区域限重4851KG，单板最大限重3701KG、DQF箱限重2449KG，LD限重4.5T\n",
            ["5X"] = "B747:A1/A2限重3T、AMD限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、限重T板1790KG\nB757:1、主舱前舱7块AAZ/AAY限重3082KG、中间位置2块AAZ/AAY限重3628KG、后舱6块AAZ/AAY限重2494KG（业载小于22679KG）\n     2、主舱前舱7块AAZ/AAY限重3400KG、中间位置2块AAZ/AAY限重4180KG、后舱6块AAZ/AAY限重2945KG（业载大于22679KG）\nB767（双排）:上舱2块机头AAY分别限重2714KG、中间位置4块AAD区域限重6010KG、主舱其余AAD位置区域限重3855KG\n",
            ["HU"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T(因航线原因，具体板箱限重需跟海航同事确认） /  /  / ",
            ["FX"] = "AMJ限重最重6.8T、AAY限重3T",
            ["SQ"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T",
            ["ZH"] = "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T",
            ["OZ"] = "PMC限重4.5T、PAG限重4T、PLA限重3T、AKE限重1.5T、DQF限重2.4T",
            ["CA"] = "PMC限重5T、PAG限重4.5T、PLA限重3T、AKE限重1.5T",
            ["KE"] = "PMC限重5T、PAG限重4.5T、PLA限重2.5T、AKE限重1.5T",
            ["TK"] = "U板限重2.5T、S板限重3.7T、T板限重3T、H板限重不能超过4.2T、PRR/PRL限重2.5T、LD限重不能超4T、PRA限重7.5T且主舱需有2块板小于2T",
            ["HY"] = "B767（双排）:A1限重2068KG、A17限重1953KG、A2-A5区域限重3701KG（以A2为例，A2分A2L/A2R，A2L+A2R两块板板重不能超过3701KG）、A6-A7区域限重5225KG、A8-A12区域限重3701KG、DQF箱/FQA板限重2449KG，LD限重4.5T\n",
            ["CV"] = "A1限重2.5T、Q7限重6.8T、Q6限重4T、LD限重4.5T、PYB限重1.8T、限重T板1.8T",
            ["I9"] = "AKE箱限重1450KG、C板最低限重2150KG（其中C板最重可以打到4172KG）",
            ["KD"] = "AMJ最大限重6.8T、13C限重4536KG、14C限重3176KG",
            ["GI"] = "B737-300:AKE箱限重1450KG、C板最低限重2150KG（其中1块C板最重可以打到4172KG）\nB737-400:C板最低限重2721KG（其中2块C板最重可以打到4173KG），C11限重2268KG\nB737-800:C1限重1500KG、C板最低限重2267KG（其中2块C板最重可以打到4499KG），C11限重2267KG，AKE箱限重1586KG\n",
            ["N4"] = "PMC限重4.5T、PAG限重4T、AKE限重1.5T",
            ["NO"] = "PMC限重4.5T、PAG限重4T、AKE限重1.5T",
            ["XJ"] = "PMC限重4.5T、PAG限重4T、AKE限重1.5T",
            ["2Y"] = "B737-300:P1限重1814KG、P2-P8限重2948KG(其中P5、P6最重可操作3628KG）\nB737-400:P1、P10限重1814KG、P2-P9限重2948KG(其中P5、P6最重可操作3628KG）",
            ["PR"] = "PMC限重3.5T、PAG限重3.5T、AKE限重1.5T",
            ["N7"] = "B737-300:P1-P3限重2585KG、P4-P5限重4172.3KG、P6-P8限重2267.6KG\n"
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var id = $"15000000-0000-4000-8000-{i + 1:000000000000}";
            var note = $"出港库区航班操作指引.xlsx「{row.Airline}」工作表，机型「{(row.Aircraft.Length > 0 ? row.Aircraft : "未注明")}」；提取摘要：{row.Limits}；原表限重栏：{rawLimits[row.Airline]}";
            static string Sql(string value) => value.Replace("'", "''", StringComparison.Ordinal);
            migrationBuilder.Sql($"""
                INSERT INTO ai_bot.airline_size_rules
                    ("Id", "AirlineCode", "AircraftType", "AircraftCategory", "Origin", "Destination",
                     "FlightNumber", "Compartment", "LimitType", "MaxLengthCm", "MaxWidthCm",
                     "MaxHeightCm", "MaxPieceKg", "RotationAllowed", "SourceUrl", "SourceNote",
                     "Verified", "Enabled", "UpdatedAt")
                VALUES ('{id}'::uuid, '{Sql(row.Airline)}', '{Sql(row.Aircraft)}', '{Sql(row.Category)}',
                    '', '', '', '板型限重', 'plate_load', NULL, NULL, NULL, NULL, false, '',
                    '{Sql(note)}', false, true, now())
                ON CONFLICT ("Id") DO NOTHING;
                """);
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM ai_bot.airline_size_rules
        WHERE "Id"::text LIKE '15000000-0000-4000-8000-%';
        """);
}
