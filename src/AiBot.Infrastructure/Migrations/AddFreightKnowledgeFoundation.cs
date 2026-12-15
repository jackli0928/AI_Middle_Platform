using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AiBot.Infrastructure.Migrations;

[DbContext(typeof(BotDbContext))]
[Migration("20261214000100_AddFreightKnowledgeFoundation")]
public sealed class AddFreightKnowledgeFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ai_bot.freight_knowledge_records (
            "Id" uuid PRIMARY KEY, "Kind" varchar(12) NOT NULL, "Title" varchar(240) NOT NULL,
            "Domain" varchar(24) NOT NULL, "TransportMode" varchar(20) NOT NULL,
            "KnowledgeType" varchar(20) NOT NULL, "Jurisdiction" varchar(100) NOT NULL,
            "Applicability" varchar(500) NOT NULL, "Body" varchar(30000) NOT NULL,
            "SourceId" uuid NULL, "SourcePublisher" varchar(200) NOT NULL,
            "SourceUrl" varchar(1024) NOT NULL, "SourceLocator" varchar(300) NOT NULL,
            "OriginalFileName" varchar(240) NOT NULL, "StoredFileName" varchar(80) NOT NULL,
            "FileSha256" varchar(64) NOT NULL, "EffectiveFrom" date NULL, "EffectiveTo" date NULL,
            "Status" varchar(16) NOT NULL, "Revision" integer NOT NULL,
            "PublishedRevision" integer NULL,
            "UpdatedBy" varchar(80) NOT NULL, "ReviewedBy" varchar(80) NOT NULL,
            "UpdatedAt" timestamptz NOT NULL, "PublishedAt" timestamptz NULL,
            CONSTRAINT "FK_freight_knowledge_source" FOREIGN KEY ("SourceId")
                REFERENCES ai_bot.freight_knowledge_records ("Id") ON DELETE RESTRICT
        );
        CREATE INDEX "IX_freight_knowledge_records_Domain_Status_UpdatedAt"
            ON ai_bot.freight_knowledge_records ("Domain", "Status", "UpdatedAt");
        CREATE INDEX "IX_freight_knowledge_records_SourceId"
            ON ai_bot.freight_knowledge_records ("SourceId");
        CREATE TABLE ai_bot.freight_knowledge_revisions (
            "Id" uuid PRIMARY KEY, "RecordId" uuid NOT NULL, "Number" integer NOT NULL,
            "SnapshotJson" text NOT NULL, "ChangedBy" varchar(80) NOT NULL,
            "CreatedAt" timestamptz NOT NULL,
            CONSTRAINT "FK_freight_knowledge_revision_record" FOREIGN KEY ("RecordId")
                REFERENCES ai_bot.freight_knowledge_records ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX "IX_freight_knowledge_revisions_RecordId_Number"
            ON ai_bot.freight_knowledge_revisions ("RecordId", "Number");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE ai_bot.freight_knowledge_revisions;
        DROP TABLE ai_bot.freight_knowledge_records;
        """);
}
