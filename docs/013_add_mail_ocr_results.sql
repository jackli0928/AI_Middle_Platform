-- 邮件分拣增量迁移，请先按顺序应用之前全部迁移。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000500_AddMailOcrResults') THEN
CREATE TABLE ai_bot.mail_ocr_result (
            id uuid PRIMARY KEY, mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), mail_revision integer NOT NULL,
            attachment_index integer NOT NULL, model_id uuid NOT NULL, regions jsonb NOT NULL,
            operator text NOT NULL, created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_mail_ocr_mail ON ai_bot.mail_ocr_result(mail_id,created_at DESC);
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261215000500_AddMailOcrResults', '10.0.5');
    END IF;
END $EF$;
COMMIT;
