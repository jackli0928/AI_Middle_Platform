-- 邮件分拣增量迁移，请先按顺序应用之前全部迁移。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000600_AddMailOrderMerges') THEN
CREATE TABLE ai_bot.mail_order_merge (
            id uuid PRIMARY KEY, source_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id), target_id uuid NOT NULL REFERENCES ai_bot.mail_order_draft(id),
            source_revision integer NOT NULL,target_revision integer NOT NULL,source_before jsonb NOT NULL,target_before jsonb NOT NULL,
            source_links jsonb NOT NULL,target_links jsonb NOT NULL,reason text NOT NULL,operator text NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
            reverted_at timestamptz,reverted_by text,revert_reason text, CHECK(source_id<>target_id), UNIQUE(source_id,source_revision,target_id,target_revision)
        );
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261215000600_AddMailOrderMerges', '10.0.5');
    END IF;
END $EF$;
COMMIT;
