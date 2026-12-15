-- 邮件订单草稿迁移。请先应用此前全部迁移，尤其是009邮件版本快照。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000200_AddMailOrderDrafts') THEN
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
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES ('20261215000200_AddMailOrderDrafts', '10.0.5');
    END IF;
END $EF$;
COMMIT;
