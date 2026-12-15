-- 邮件分拣增量迁移，请先按顺序应用之前全部迁移。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000400_AddMailOrderCorrections') THEN
ALTER TABLE ai_bot.mail_order_link ADD COLUMN active boolean NOT NULL DEFAULT true,
            ADD COLUMN confirmed boolean NOT NULL DEFAULT false;
        UPDATE ai_bot.mail_order_link l SET confirmed=true WHERE EXISTS (
            SELECT 1 FROM ai_bot.mail_order_event e WHERE e.order_id=l.order_id AND e.mail_id=l.mail_id AND e.segment=l.segment AND e.status='applied');
        ALTER TABLE ai_bot.mail_order_event ADD COLUMN before_fields jsonb, ADD COLUMN previous_status text,
            ADD COLUMN applied_revision integer, ADD COLUMN reverts_event uuid UNIQUE REFERENCES ai_bot.mail_order_event(id);
        ALTER TABLE ai_bot.mail_order_event DROP CONSTRAINT mail_order_event_kind_check;
        ALTER TABLE ai_bot.mail_order_event ADD CONSTRAINT mail_order_event_kind_check CHECK(kind IN ('supplement','change','confirm','cancel','revert'));
        CREATE TABLE ai_bot.mail_order_link_audit (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, order_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id),
            mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), segment text NOT NULL, active boolean NOT NULL,
            reason text NOT NULL, operator text NOT NULL, at timestamptz NOT NULL DEFAULT now()
        );
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261215000400_AddMailOrderCorrections', '10.0.5');
    END IF;
END $EF$;
COMMIT;
