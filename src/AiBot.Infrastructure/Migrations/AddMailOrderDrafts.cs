using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261215000200_AddMailOrderDrafts")]
public sealed class AddMailOrderDrafts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.mail_order_draft (
            id uuid PRIMARY KEY, creation_key uuid NOT NULL UNIQUE, created_by text NOT NULL, scope text NOT NULL, title text NOT NULL,
            revision integer NOT NULL DEFAULT 0, status text NOT NULL DEFAULT 'draft',
            fields jsonb NOT NULL DEFAULT '{}', updated_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_mail_order_scope ON ai_bot.mail_order_draft(scope, updated_at DESC);
        CREATE TABLE ai_bot.mail_order_link (
            order_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id),
            mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), segment text NOT NULL,
            reason text NOT NULL, operator text NOT NULL, PRIMARY KEY(order_id, mail_id, segment)
        );
        CREATE TABLE ai_bot.mail_order_event (
            id uuid PRIMARY KEY, order_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id),
            mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), mail_revision integer NOT NULL,
            segment text NOT NULL, kind text NOT NULL CHECK (kind IN ('supplement','change','confirm','cancel')),
            status text NOT NULL DEFAULT 'proposed' CHECK (status IN ('proposed','applied','rejected')),
            expected_revision integer NOT NULL, changes jsonb NOT NULL, fingerprint text NOT NULL,
            operator text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), applied_by text, decided_at timestamptz,
            UNIQUE(order_id, mail_id, mail_revision, segment, fingerprint)
        );
        CREATE INDEX ix_mail_order_events ON ai_bot.mail_order_event(order_id, created_at DESC);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE ai_bot.mail_order_event;
        DROP TABLE ai_bot.mail_order_link;
        DROP TABLE ai_bot.mail_order_draft;
        """);
}
