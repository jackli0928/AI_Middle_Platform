-- 邮件版本快照。请先应用原有邮件迁移；不替代其他模块尚未应用的迁移。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000100_AddMailSortingRevisions') THEN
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
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES ('20261215000100_AddMailSortingRevisions', '10.0.5');
    END IF;
END $EF$;
COMMIT;
