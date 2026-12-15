using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;
[DbContext(typeof(BotDbContext))]
[Migration("20261215000500_AddMailOcrResults")]
public sealed class AddMailOcrResults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.mail_ocr_result (
            id uuid PRIMARY KEY, mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), mail_revision integer NOT NULL,
            attachment_index integer NOT NULL, model_id uuid NOT NULL, regions jsonb NOT NULL,
            operator text NOT NULL, created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_mail_ocr_mail ON ai_bot.mail_ocr_result(mail_id,created_at DESC);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE ai_bot.mail_ocr_result;");
}
