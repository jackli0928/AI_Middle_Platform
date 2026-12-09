using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261208000500_SeedCzBellyDoorReferences")]
public sealed class SeedCzBellyDoorReferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO ai_bot.airline_size_rules
            ("Id", "AirlineCode", "AircraftType", "AircraftCategory", "Compartment",
             "MaxWidthCm", "MaxHeightCm", "SourceUrl", "SourceNote",
             "Origin", "Destination", "FlightNumber", "LimitType", "RotationAllowed",
             "Verified", "Enabled", "UpdatedAt")
        SELECT v."Id"::uuid, 'CZ', v."AircraftType", v."AircraftCategory", '前下舱门',
            v."MaxWidthCm", v."MaxHeightCm", v."SourceUrl", v."SourceNote",
            '', '', '', 'door', false, true, true, now()
        FROM (VALUES
            ('13000000-0000-4000-8000-000000000001', 'B777-300ER', 'widebody_passenger', 269, 170,
             'https://www.boeing.com/content/dam/boeing/boeingdotcom/commercial/airports/acaps/777_2lr_3er_f.pdf',
             '波音 777-300ER 客机前下舱门净开口；计划代码 773。仅为舱门参考，须核对航班当日机型、ULD/舱内轮廓及始发中转目的站装卸条件；不是单件可收运上限。'),
            ('13000000-0000-4000-8000-000000000002', 'B787-9', 'widebody_passenger', 269, 170,
             'https://www.boeing.com/content/dam/boeing/v2/airports/acaps/787_Rev_P.pdf',
             '波音 787-9 客机前下舱门净开口；计划代码 78C/78Z/789。仅为舱门参考，须核对航班当日机型、ULD/舱内轮廓及始发中转目的站装卸条件；不是单件可收运上限。'),
            ('13000000-0000-4000-8000-000000000003', 'A350-900', 'widebody_passenger', 291, 176,
             'https://aircraft.airbus.com/sites/g/files/jlcbta126/files/2025-07/AC_A350_20250715.pdf',
             '空客 A350-900 前下舱门图示尺寸，受具体飞机配置影响；计划代码 359/350。仅为舱门参考，须核对航班当日机型、ULD/舱内轮廓及始发中转目的站装卸条件；不是单件可收运上限。'),
            ('13000000-0000-4000-8000-000000000004', 'A330-300', 'widebody_passenger', 270, 170,
             'https://www.aircraft.airbus.com/sites/default/files/2025-12/AC_A330_20251201.pdf',
             '空客 A330-300 前下舱门图示尺寸；计划代码 33C/33W。仅为舱门参考，须核对航班当日机型、ULD/舱内轮廓及始发中转目的站装卸条件；不是单件可收运上限。'),
            ('13000000-0000-4000-8000-000000000005', 'A320-200', 'narrowbody_passenger', 182, 124,
             'https://www.aircraft.airbus.com/sites/g/files/jlcbta126/files/2024-06/AC_A320_0624.pdf',
             '空客 A320-200 前下舱门图示尺寸；仅适用于确认是 A320-200 的航班。仅为舱门参考，不是单件可收运上限。'),
            ('13000000-0000-4000-8000-000000000006', 'A321NEO', 'narrowbody_passenger', 182, 124,
             'https://www.aircraft.airbus.com/sites/g/files/jlcbta126/files/2025-01/AC_A321_0624.pdf',
             '空客 A321neo 前下舱门图示尺寸；仅适用于确认是 A321neo 的航班。仅为舱门参考，不是单件可收运上限。')
        ) AS v("Id", "AircraftType", "AircraftCategory", "MaxWidthCm", "MaxHeightCm", "SourceUrl", "SourceNote")
        WHERE NOT EXISTS (
            SELECT 1 FROM ai_bot.airline_size_rules r
            WHERE r."AirlineCode" = 'CZ'
              AND r."AircraftType" = v."AircraftType"
              AND r."Compartment" = '前下舱门'
              AND r."LimitType" = 'door'
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM ai_bot.airline_size_rules
        WHERE "Id" IN (
            '13000000-0000-4000-8000-000000000001'::uuid,
            '13000000-0000-4000-8000-000000000002'::uuid,
            '13000000-0000-4000-8000-000000000003'::uuid,
            '13000000-0000-4000-8000-000000000004'::uuid,
            '13000000-0000-4000-8000-000000000005'::uuid,
            '13000000-0000-4000-8000-000000000006'::uuid
        );
        """);
}
