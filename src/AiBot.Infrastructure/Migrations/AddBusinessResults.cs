using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261202000100_AddBusinessResults")]
public sealed class AddBusinessResults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "ReferencedResultId", table: "auto_reply_logs", schema: "ai_bot", nullable: true);
        migrationBuilder.Sql("""
            CREATE TABLE ai_bot.business_results (
                "Id" uuid NOT NULL PRIMARY KEY,
                "SourceMessageId" uuid NOT NULL,
                "RobotId" uuid NOT NULL,
                "ChatType" varchar(10) NOT NULL,
                "ChatId" varchar(256) NOT NULL,
                "SenderUserId" varchar(256) NOT NULL,
                "Kind" varchar(20) NOT NULL,
                "Content" text NOT NULL,
                "DataJson" text NOT NULL,
                "CreatedAt" timestamptz NOT NULL
            );
            CREATE UNIQUE INDEX "IX_business_results_SourceMessageId" ON ai_bot.business_results ("SourceMessageId");
            CREATE INDEX "IX_business_results_RobotId_ChatType_ChatId_SenderUserId_CreatedAt"
                ON ai_bot.business_results ("RobotId", "ChatType", "ChatId", "SenderUserId", "CreatedAt");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("business_results", "ai_bot");
        migrationBuilder.DropColumn("ReferencedResultId", "auto_reply_logs", "ai_bot");
    }
}
