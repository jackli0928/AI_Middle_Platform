-- 邮件分拣增量迁移，请先按顺序应用之前全部迁移。
START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ai_bot."__EFMigrationsHistory" WHERE "MigrationId" = '20261215000300_AddMailAnalysisJobs') THEN
CREATE TABLE ai_bot.mail_analysis_job (
            id uuid PRIMARY KEY, mail_id uuid NOT NULL REFERENCES ai_bot.sorted_mail(id), expected_revision integer NOT NULL,
            status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','running','completed','failed','superseded')),
            attempts integer NOT NULL DEFAULT 0, rules jsonb NOT NULL, lease_token uuid, lease_until timestamptz,
            next_at timestamptz NOT NULL DEFAULT now(), last_error text, created_at timestamptz NOT NULL DEFAULT now(), finished_at timestamptz,
            UNIQUE(mail_id, expected_revision)
        );
        CREATE INDEX ix_mail_analysis_job_pending ON ai_bot.mail_analysis_job(status,next_at);
        INSERT INTO ai_bot."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261215000300_AddMailAnalysisJobs', '10.0.5');
    END IF;
END $EF$;
COMMIT;
