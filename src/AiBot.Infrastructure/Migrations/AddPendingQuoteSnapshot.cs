using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261208000400_AddPendingQuoteSnapshot")]
public sealed class AddPendingQuoteSnapshot : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ai_bot.quote_drafts ADD COLUMN "PendingQuoteJson" text NOT NULL DEFAULT '';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ai_bot.quote_drafts DROP COLUMN "PendingQuoteJson";
        """);
}
