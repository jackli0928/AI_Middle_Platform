using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261201000100_AddChatFallback")]
public sealed class AddChatFallback : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "ChatFallbackEnabled", table: "robots", schema: "ai_bot", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<Guid>(name: "ChatFallbackModelId", table: "robots", schema: "ai_bot", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ChatFallbackPrompt", table: "robots", schema: "ai_bot", type: "character varying(2000)", maxLength: 2000, nullable: false, defaultValue: "");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("ChatFallbackEnabled", "robots", "ai_bot");
        migrationBuilder.DropColumn("ChatFallbackModelId", "robots", "ai_bot");
        migrationBuilder.DropColumn("ChatFallbackPrompt", "robots", "ai_bot");
    }
}
