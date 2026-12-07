using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261207000100_AddApiRequestLogs")]
public sealed class AddApiRequestLogs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.api_request_logs (
            "Id" uuid NOT NULL PRIMARY KEY,
            "ReceivedMessageId" uuid NOT NULL,
            "Service" varchar(24) NOT NULL,
            "Operation" varchar(80) NOT NULL,
            "ParametersJson" text NOT NULL,
            "Outcome" varchar(20) NOT NULL,
            "CreatedAt" timestamptz NOT NULL
        );
        CREATE INDEX "IX_api_request_logs_ReceivedMessageId_CreatedAt"
            ON ai_bot.api_request_logs ("ReceivedMessageId", "CreatedAt");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("api_request_logs", "ai_bot");
}
