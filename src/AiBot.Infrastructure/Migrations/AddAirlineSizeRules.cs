using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261208000100_AddAirlineSizeRules")]
public sealed class AddAirlineSizeRules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.airline_size_rules (
            "Id" uuid NOT NULL PRIMARY KEY,
            "AirlineCode" varchar(2) NOT NULL,
            "AircraftType" varchar(40) NOT NULL,
            "Origin" varchar(3) NOT NULL,
            "Destination" varchar(3) NOT NULL,
            "FlightNumber" varchar(20) NOT NULL,
            "Compartment" varchar(80) NOT NULL,
            "LimitType" varchar(12) NOT NULL,
            "MaxLengthCm" double precision,
            "MaxWidthCm" double precision,
            "MaxHeightCm" double precision,
            "MaxPieceKg" double precision,
            "RotationAllowed" boolean NOT NULL,
            "SourceUrl" varchar(1024) NOT NULL,
            "SourceNote" varchar(2000) NOT NULL,
            "ValidFrom" date,
            "ValidTo" date,
            "Verified" boolean NOT NULL,
            "Enabled" boolean NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL
        );
        CREATE INDEX "IX_airline_size_rules_AirlineCode_FlightNumber_AircraftType_Origin_Destination"
            ON ai_bot.airline_size_rules ("AirlineCode", "FlightNumber", "AircraftType", "Origin", "Destination");
        INSERT INTO ai_bot.airline_size_rules
            ("Id", "AirlineCode", "AircraftType", "Origin", "Destination", "FlightNumber", "Compartment",
             "LimitType", "MaxLengthCm", "MaxWidthCm", "MaxHeightCm", "MaxPieceKg", "RotationAllowed",
             "SourceUrl", "SourceNote", "ValidFrom", "ValidTo", "Verified", "Enabled", "UpdatedAt") VALUES
            ('11000000-0000-4000-8000-000000000001', 'QR', 'B777F', '', '', '', '主舱门', 'door', NULL, 372, 315, NULL, false,
             'https://www.qrcargo.com/s/network-and-fleet/fleet-cargo', '官方机型页舱门尺寸；不是单件可装载上限。', NULL, NULL, false, true, now()),
            ('11000000-0000-4000-8000-000000000002', 'LH', 'B777F', '', '', '', '主舱侧门', 'door', NULL, 372, 305, NULL, false,
             'https://www.lufthansa-cargo.com/documents/d/guest/brochure_pallets_containers_and_fleet', '官方机队手册舱门尺寸；不是单件可装载上限。', NULL, NULL, false, true, now()),
            ('11000000-0000-4000-8000-000000000003', 'TK', 'B777F', '', '', '', '主舱门', 'door', NULL, 372, 315, NULL, false,
             'https://www.turkishcargo.com/en/our-fleet', '官方机队页舱门尺寸；不是单件可装载上限。', NULL, NULL, false, true, now()),
            ('11000000-0000-4000-8000-000000000004', 'CX', 'B747-8F', '', '', '', '主舱侧门', 'door', NULL, 340, 305, NULL, false,
             'https://www.cathaycargo.com/en-us/help-and-support/aircraft-types.html', '官方机型页舱门尺寸；不是单件可装载上限。', NULL, NULL, false, true, now()),
            ('11000000-0000-4000-8000-000000000005', 'EY', 'B777F', '', '', '', '主舱门', 'door', NULL, 372, 315, NULL, false,
             'https://www.etihadcargo.com/content/dam/eag/egcmc/shared/visuals/homepage/ourfleet/Freighter%20Configuration%20-%20B777-200F.pdf', '官方布局图舱门尺寸；不是单件可装载上限。', NULL, NULL, false, true, now());
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("airline_size_rules", "ai_bot");
}
