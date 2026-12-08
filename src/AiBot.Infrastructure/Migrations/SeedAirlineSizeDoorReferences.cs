using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261208000300_SeedAirlineSizeDoorReferences")]
public sealed class SeedAirlineSizeDoorReferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO ai_bot.airline_size_rules
            ("Id", "AirlineCode", "AircraftType", "AircraftCategory", "Compartment",
             "MaxWidthCm", "MaxHeightCm", "SourceUrl", "SourceNote",
             "Origin", "Destination", "FlightNumber", "LimitType", "RotationAllowed",
             "Verified", "Enabled", "UpdatedAt")
        SELECT v."Id"::uuid, v."AirlineCode", v."AircraftType", v."AircraftCategory", v."Compartment",
            v."MaxWidthCm", v."MaxHeightCm", v."SourceUrl", v."SourceNote",
            '', '', '', 'door', false, true, true, now()
        FROM (VALUES
            ('12000000-0000-4000-8000-000000000001', 'EY', 'A320', 'narrowbody_passenger', '前下舱门', 182, 124, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000002', 'EY', 'A320', 'narrowbody_passenger', '后下舱门', 182, 123, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000003', 'EY', 'A320', 'narrowbody_passenger', '散舱门', 95, 77, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000004', 'EY', 'A321', 'narrowbody_passenger', '前下舱门', 182, 124, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000005', 'EY', 'A321', 'narrowbody_passenger', '后下舱门', 182, 123, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000006', 'EY', 'A321', 'narrowbody_passenger', '散舱门', 95, 77, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '官方客机舱门资料用于辅助器具评估；商业货物装载需复核。'),
            ('12000000-0000-4000-8000-000000000007', 'EY', 'A350-1000', 'widebody_passenger', '散舱门', 95, 76, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '仅为散舱门；前后下舱尺寸未由该资料给出。'),
            ('12000000-0000-4000-8000-000000000008', 'EY', 'A380', 'widebody_passenger', '散舱门', 113, 175, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '仅为散舱门；舱内形状及净高仍须核实。'),
            ('12000000-0000-4000-8000-000000000009', 'EY', 'B787-9', 'widebody_passenger', '散舱门', 102, 151, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '仅为散舱门；前后下舱尺寸未由该资料给出。'),
            ('12000000-0000-4000-8000-000000000010', 'EY', 'B787-10', 'widebody_passenger', '散舱门', 102, 151, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '仅为散舱门；前后下舱尺寸未由该资料给出。'),
            ('12000000-0000-4000-8000-000000000011', 'EY', 'B777-300ER', 'widebody_passenger', '散舱门', 91, 115, 'https://www.etihad.com/content/dam/eag/etihadairways/etihadcom/Global/pdf/etihad-airways-cargo-hold-information.pdf', '仅为散舱门；前后下舱尺寸未由该资料给出。'),
            ('12000000-0000-4000-8000-000000000012', 'EY', 'B777F', 'freighter', '前下舱门', 269, 170, 'https://www.etihadcargo.com/content/dam/eag/egcmc/shared/visuals/homepage/ourfleet/Freighter%20Configuration%20-%20B777-200F.pdf', '官方货机布局图舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000013', 'TK', 'A350-900', 'widebody_passenger', '前下舱门', 253, 167, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000014', 'TK', 'A330-300', 'widebody_passenger', '前下舱门', 270, 169, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000015', 'TK', 'A330-200', 'widebody_passenger', '前下舱门', 270, 169, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000016', 'TK', 'B777-300ER', 'widebody_passenger', '前下舱门', 258, 170, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000017', 'TK', 'B787-9', 'widebody_passenger', '前下舱门', 121, 88, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000018', 'TK', 'A321NEO', 'narrowbody_passenger', '前下舱门', 172, 119, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页 Airbus 321 Neo 舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000019', 'TK', 'A321', 'narrowbody_passenger', '前下舱门', 172, 119, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000020', 'TK', 'A320', 'narrowbody_passenger', '前下舱门', 172, 119, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000021', 'TK', 'A319', 'narrowbody_passenger', '前下舱门', 172, 119, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000022', 'TK', 'B737-800', 'narrowbody_passenger', '前下舱门', 121, 88, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000023', 'TK', 'A330F', 'freighter', '主舱门', 350, 250, 'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000024', 'LH', 'A321F', 'freighter', '主舱侧门', 364, 213, 'https://www.lufthansa-cargo.com/documents/d/guest/brochure_pallets_containers_and_fleet', '官方机队手册舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000025', 'LH', 'B777F', 'freighter', '前下舱门', 269, 170, 'https://www.lufthansa-cargo.com/documents/d/guest/brochure_pallets_containers_and_fleet', '官方机队手册舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000026', 'LH', 'B747-8', 'widebody_passenger', '前下舱门', 279, 167, 'https://www.lufthansa-cargo.com/documents/d/guest/brochure_pallets_containers_and_fleet', '官方机队手册舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000027', 'LH', 'A350-900', 'widebody_passenger', '前下舱门', 291, 176, 'https://www.lufthansa-cargo.com/documents/d/guest/brochure_pallets_containers_and_fleet', '官方机队手册舱门尺寸；不是单件可装载上限。'),
            ('12000000-0000-4000-8000-000000000028', 'KE', 'B787-9', 'widebody_passenger', '前下舱门', 269.24, 170.18, 'https://cargo.koreanair.com/en/services/Loadability-Check', '官方 106×67 英寸换算为厘米；客机 64 英寸含 ULD 限高另需考虑。'),
            ('12000000-0000-4000-8000-000000000029', 'KE', 'A321-NEO', 'narrowbody_passenger', '前下舱门', 181.71, 119.79, 'https://cargo.koreanair.com/en/services/Loadability-Check', '官方 71.54×47.16 英寸换算为厘米；不是单件装载上限。'),
            ('12000000-0000-4000-8000-000000000030', 'KE', 'B737-800', 'narrowbody_passenger', '前下舱门', 121.92, 88.9, 'https://cargo.koreanair.com/en/services/Loadability-Check', '官方 48×35 英寸换算为厘米；不是单件装载上限。')
        ) AS v("Id", "AirlineCode", "AircraftType", "AircraftCategory", "Compartment",
               "MaxWidthCm", "MaxHeightCm", "SourceUrl", "SourceNote")
        WHERE NOT EXISTS (
            SELECT 1 FROM ai_bot.airline_size_rules r
            WHERE r."AirlineCode" = v."AirlineCode"
              AND r."AircraftType" = v."AircraftType"
              AND r."Compartment" = v."Compartment"
              AND r."LimitType" = 'door'
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM ai_bot.airline_size_rules
        WHERE "Id"::text LIKE '12000000-0000-4000-8000-%';
        """);
}
