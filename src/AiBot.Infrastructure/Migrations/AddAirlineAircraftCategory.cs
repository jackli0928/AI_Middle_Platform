using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261208000200_AddAirlineAircraftCategory")]
public sealed class AddAirlineAircraftCategory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ai_bot.airline_size_rules
            ADD COLUMN "AircraftCategory" varchar(24) NOT NULL DEFAULT 'unspecified';
        UPDATE ai_bot.airline_size_rules
            SET "AircraftCategory" = 'freighter'
            WHERE "AircraftType" IN ('B777F', 'B777-200F', 'B747-8F', 'A330F');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE ai_bot.airline_size_rules DROP COLUMN \"AircraftCategory\";");
}
