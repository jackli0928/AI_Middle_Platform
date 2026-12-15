using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace AiBot.Infrastructure.Migrations;
[DbContext(typeof(BotDbContext))]
[Migration("20261215000600_AddMailOrderMerges")]
public sealed class AddMailOrderMerges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.mail_order_merge (
            id uuid PRIMARY KEY, source_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id), target_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id),
            source_revision integer NOT NULL,target_revision integer NOT NULL,source_before jsonb NOT NULL,target_before jsonb NOT NULL,
            source_links jsonb NOT NULL,target_links jsonb NOT NULL,reason text NOT NULL,operator text NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
            reverted_at timestamptz,reverted_by text,revert_reason text, CHECK(source_id<>target_id), UNIQUE(source_id,source_revision,target_id,target_revision)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE ai_bot.mail_order_merge;");
}
