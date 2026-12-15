using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261215000300_AddMailAnalysisJobs")]
public sealed class AddMailAnalysisJobs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.mail_analysis_job (
            id uuid PRIMARY KEY, mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), expected_revision integer NOT NULL,
            status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','running','completed','failed','superseded')),
            attempts integer NOT NULL DEFAULT 0, rules jsonb NOT NULL, lease_token uuid, lease_until timestamptz,
            next_at timestamptz NOT NULL DEFAULT now(), last_error text, created_at timestamptz NOT NULL DEFAULT now(), finished_at timestamptz,
            UNIQUE(mail_id, expected_revision)
        );
        CREATE INDEX ix_mail_analysis_job_pending ON ai_bot.mail_analysis_job(status,next_at);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE ai_bot.mail_analysis_job;");
}
