using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class ListingTextRetrieval : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>(
            name: "BroadClasses",
            table: "SearchListings",
            type: "text[]",
            nullable: false,
            defaultValueSql: "ARRAY[]::text[]");

        migrationBuilder.Sql("""
            ALTER TABLE "SearchListings" ADD COLUMN "TextFingerprint" text;
            CREATE TABLE "ListingTextEmbeddings" (
                "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                "Fingerprint" text NOT NULL,
                "Document" text NOT NULL,
                "Model" text NOT NULL,
                "ModelVersion" text NOT NULL,
                "Vector" vector(1024),
                "State" text NOT NULL DEFAULT 'Pending' CHECK ("State" IN ('Pending', 'Processing', 'Ready', 'Failed')),
                "DueAt" timestamptz NOT NULL DEFAULT now(),
                "Lease" uuid,
                "Attempts" integer NOT NULL DEFAULT 0,
                "BusyResponses" integer NOT NULL DEFAULT 0,
                CONSTRAINT "UX_ListingTextEmbeddings_Input" UNIQUE ("Fingerprint", "Model", "ModelVersion"),
                CHECK (("State" = 'Ready') = ("Vector" IS NOT NULL))
            );
            CREATE INDEX "IX_ListingTextEmbeddings_Due" ON "ListingTextEmbeddings" ("DueAt", "Id")
                WHERE "State" IN ('Pending', 'Processing');
            CREATE INDEX "IX_SearchListings_TextEligibility" ON "SearchListings" ("Type", "OccurredOn", "Id")
                INCLUDE ("AuthorId", "CurrentPhotoId", "CurrentPhotoRevision", "SourceRevision", "TextFingerprint")
                WHERE "Eligible" AND "CurrentPhotoId" IS NOT NULL;
            CREATE INDEX "IX_SearchListings_CurrentText" ON "SearchListings" ("TextFingerprint")
                WHERE "Eligible" AND "CurrentPhotoId" IS NOT NULL;
            CREATE INDEX "IX_SearchListings_TextBackfill" ON "SearchListings" ("Id")
                WHERE "Eligible" AND "ChangeSequence" > 0 AND "CurrentPhotoId" IS NOT NULL AND "TextFingerprint" IS NULL;

            CREATE FUNCTION smartlost_text_document(categories text[], classes text[], traits text[]) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $doc$
                SELECT coalesce(string_agg(value, E'\n' ORDER BY first_section, value COLLATE "C"), '')
                FROM (
                    SELECT value, min(section) AS first_section
                    FROM (
                        SELECT lower(normalize(btrim(regexp_replace(token, '[[:space:]]+', ' ', 'g')), NFC)) AS value, section
                        FROM (VALUES (1, categories), (2, classes), (3, traits)) fields(section, tokens)
                        CROSS JOIN LATERAL unnest(tokens) AS input(token)
                    ) normalized WHERE value <> ''
                    GROUP BY value
                ) deduplicated
            $doc$;

            CREATE FUNCTION smartlost_fingerprint_text() RETURNS trigger LANGUAGE plpgsql AS $fingerprint$
            BEGIN
                NEW."TextFingerprint" := encode(sha256(convert_to(
                    smartlost_text_document(NEW."CategoryKeys", NEW."BroadClasses", NEW."Traits"), 'UTF8')), 'hex');
                RETURN NEW;
            END
            $fingerprint$;

            CREATE FUNCTION smartlost_stage_text_embedding() RETURNS trigger LANGUAGE plpgsql AS $stage$
            DECLARE
                document text;
            BEGIN
                IF NEW."Eligible" AND NEW."ChangeSequence" > 0 AND NEW."CurrentPhotoId" IS NOT NULL THEN
                    document := smartlost_text_document(NEW."CategoryKeys", NEW."BroadClasses", NEW."Traits");
                    IF document <> '' THEN
                        INSERT INTO "ListingTextEmbeddings" ("Fingerprint", "Document", "Model", "ModelVersion")
                        VALUES (NEW."TextFingerprint", document, 'bge-m3:567m', 'daec91ffb5dd:text-document-v1')
                        ON CONFLICT ("Fingerprint", "Model", "ModelVersion") DO NOTHING;
                    END IF;
                END IF;
                RETURN NULL;
            END
            $stage$;

            CREATE TRIGGER search_listing_text_fingerprint BEFORE INSERT OR UPDATE OF
                "CategoryKeys", "BroadClasses", "Traits", "TextFingerprint" ON "SearchListings"
                FOR EACH ROW EXECUTE FUNCTION smartlost_fingerprint_text();
            CREATE TRIGGER search_listing_text_work AFTER INSERT OR UPDATE OF
                "CategoryKeys", "BroadClasses", "Traits", "TextFingerprint", "Eligible", "CurrentPhotoId", "ChangeSequence" ON "SearchListings"
                FOR EACH ROW EXECUTE FUNCTION smartlost_stage_text_embedding();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER search_listing_text_work ON "SearchListings";
            DROP TRIGGER search_listing_text_fingerprint ON "SearchListings";
            DROP FUNCTION smartlost_stage_text_embedding();
            DROP FUNCTION smartlost_fingerprint_text();
            DROP FUNCTION smartlost_text_document(text[], text[], text[]);
            DROP INDEX "IX_SearchListings_TextEligibility";
            DROP INDEX "IX_SearchListings_CurrentText";
            DROP INDEX "IX_SearchListings_TextBackfill";
            ALTER TABLE "SearchListings" DROP COLUMN "TextFingerprint";
            DROP TABLE "ListingTextEmbeddings";
            """);

        migrationBuilder.DropColumn(
            name: "BroadClasses",
            table: "SearchListings");
    }
}
