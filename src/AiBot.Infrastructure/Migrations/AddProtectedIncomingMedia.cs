using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261203000100_AddProtectedIncomingMedia")]
public sealed class AddProtectedIncomingMedia : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ai_bot.received_messages ADD COLUMN "ProtectedMedia" text NOT NULL DEFAULT '';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE ai_bot.received_messages DROP COLUMN "ProtectedMedia";
        """);
}
