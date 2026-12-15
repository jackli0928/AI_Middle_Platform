using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261215000100_AddMailSortingRevisions")]
public sealed class AddMailSortingRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.mail_sorting_revision (
            mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id),
            revision integer NOT NULL,
            analysis jsonb NOT NULL,
            review jsonb,
            action text NOT NULL,
            operator text NOT NULL,
            at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (mail_id, revision)
        );
        INSERT INTO ai_bot.mail_sorting_revision (mail_id, revision, analysis, review, action, operator)
        SELECT id, revision, analysis, review, '迁移时快照', 'system' FROM ai_bot.sorted_mail;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE ai_bot.mail_sorting_revision;");
}
