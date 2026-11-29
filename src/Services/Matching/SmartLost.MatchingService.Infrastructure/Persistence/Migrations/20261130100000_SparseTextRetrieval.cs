using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MatchingDbContext))]
[Migration("20261130100000_SparseTextRetrieval")]
public sealed class SparseTextRetrieval : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "SearchListings" DISABLE TRIGGER search_listing_text_fingerprint;
            ALTER TABLE "SearchListings" DISABLE TRIGGER search_listing_text_work;
            ALTER TABLE "SearchListings" ADD COLUMN "LexicallyIndexed" boolean NOT NULL DEFAULT false;

            CREATE TABLE "LexicalCorpus" (
                "Id" boolean PRIMARY KEY CHECK ("Id"),
                "DocumentCount" bigint NOT NULL DEFAULT 0,
                "Version" bigint NOT NULL DEFAULT 0
            );
            INSERT INTO "LexicalCorpus" ("Id") VALUES (true);
            CREATE TABLE "LexicalDocuments" ("ListingId" uuid PRIMARY KEY, "Fingerprint" text NOT NULL);
            CREATE TABLE "LexicalDocumentFrequency" (
                "Term" text COLLATE "C" PRIMARY KEY,
                "DocumentCount" bigint NOT NULL CHECK ("DocumentCount" >= 0)
            );
            CREATE TABLE "LexicalPostings" (
                "Term" text COLLATE "C" NOT NULL,
                "ListingId" uuid NOT NULL REFERENCES "LexicalDocuments" ("ListingId"),
                "Frequency" integer NOT NULL CHECK ("Frequency" > 0),
                PRIMARY KEY ("Term", "ListingId")
            );
            CREATE INDEX "IX_LexicalPostings_ListingId" ON "LexicalPostings" ("ListingId") INCLUDE ("Term", "Frequency");
            CREATE INDEX "IX_SearchListings_LexicalBackfill" ON "SearchListings" ("Id")
                WHERE NOT "LexicallyIndexed" AND "Eligible" AND "ChangeSequence" > 0 AND "CurrentPhotoId" IS NOT NULL;

            CREATE FUNCTION smartlost_lexical_terms(document text) RETURNS TABLE (term text, frequency integer)
                LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $terms$
                SELECT canonical, count(*)::integer
                FROM (
                    SELECT CASE token
                        WHEN 'rucsac' THEN 'backpack'
                        WHEN 'rucksack' THEN 'backpack'
                        WHEN 'fermoar' THEN 'zipper'
                        WHEN 'zip' THEN 'zipper'
                        WHEN 'bagaje' THEN 'luggage'
                        WHEN 'cana' THEN 'mug'
                        WHEN 'cani' THEN 'mug'
                        WHEN 'portofel' THEN 'wallet'
                        WHEN 'cheie' THEN 'keys'
                        WHEN 'chei' THEN 'keys'
                        WHEN 'key' THEN 'keys'
                        WHEN 'sticla' THEN 'bottle'
                        WHEN 'umbrela' THEN 'umbrella'
                        WHEN 'capsator' THEN 'stapler'
                        WHEN 'jucarie' THEN 'toy'
                        WHEN 'jucarii' THEN 'toy'
                        WHEN 'masina' THEN 'car'
                        WHEN 'rosu' THEN 'red'
                        WHEN 'rosie' THEN 'red'
                        WHEN 'negru' THEN 'black'
                        WHEN 'neagra' THEN 'black'
                        WHEN 'albastru' THEN 'blue'
                        WHEN 'albastra' THEN 'blue'
                        WHEN 'verde' THEN 'green'
                        WHEN 'galben' THEN 'yellow'
                        WHEN 'galbena' THEN 'yellow'
                        ELSE token END COLLATE "C" AS canonical
                    FROM regexp_split_to_table(
                        regexp_replace(normalize(lower(document), NFD), U&'[\0300-\036f]', '', 'g'),
                        '[^[:alnum:]]+') AS tokens(token)
                    WHERE token <> ''
                ) words
                GROUP BY canonical
            $terms$;

            CREATE FUNCTION smartlost_mark_lexical_projection() RETURNS trigger LANGUAGE plpgsql AS $mark$
            BEGIN
                NEW."LexicallyIndexed" := true;
                RETURN NEW;
            END
            $mark$;

            CREATE FUNCTION smartlost_refresh_lexical_projection() RETURNS trigger LANGUAGE plpgsql AS $refresh$
            DECLARE
                target_id uuid;
                document text;
                old_fingerprint text;
                new_fingerprint text;
                old_terms text[];
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    target_id := OLD."Id";
                ELSE
                    target_id := NEW."Id";
                    IF TG_OP = 'UPDATE' AND OLD."LexicallyIndexed" AND
                        (OLD."Eligible", OLD."CurrentPhotoId" IS NOT NULL, OLD."ChangeSequence" > 0,
                            OLD."CategoryKeys", OLD."BroadClasses", OLD."Traits") IS NOT DISTINCT FROM
                        (NEW."Eligible", NEW."CurrentPhotoId" IS NOT NULL, NEW."ChangeSequence" > 0,
                            NEW."CategoryKeys", NEW."BroadClasses", NEW."Traits") THEN
                        RETURN NULL;
                    END IF;
                    IF NEW."Eligible" AND NEW."CurrentPhotoId" IS NOT NULL AND NEW."ChangeSequence" > 0 THEN
                        document := smartlost_text_document(NEW."CategoryKeys", NEW."BroadClasses", NEW."Traits");
                        SELECT encode(sha256(convert_to(coalesce(string_agg(term || ':' || frequency, E'\n' ORDER BY term COLLATE "C"), ''), 'UTF8')), 'hex')
                        INTO new_fingerprint FROM smartlost_lexical_terms(document);
                    END IF;
                END IF;

                -- Serialize deltas, including DF reads, so overlapping writers update one consistent corpus.
                PERFORM pg_advisory_xact_lock(641808, 0);
                SELECT "Fingerprint" INTO old_fingerprint FROM "LexicalDocuments" WHERE "ListingId" = target_id;
                IF old_fingerprint IS NOT DISTINCT FROM new_fingerprint THEN
                    RETURN NULL;
                END IF;

                WITH removed AS (
                    DELETE FROM "LexicalPostings" WHERE "ListingId" = target_id RETURNING "Term"
                )
                SELECT array_agg("Term") INTO old_terms FROM removed;
                UPDATE "LexicalDocumentFrequency" SET "DocumentCount" = "DocumentCount" - 1 WHERE "Term" = ANY(old_terms);
                DELETE FROM "LexicalDocumentFrequency" WHERE "DocumentCount" = 0 AND "Term" = ANY(old_terms);

                IF new_fingerprint IS NULL THEN
                    DELETE FROM "LexicalDocuments" WHERE "ListingId" = target_id;
                ELSE
                    INSERT INTO "LexicalDocuments" ("ListingId", "Fingerprint") VALUES (target_id, new_fingerprint)
                    ON CONFLICT ("ListingId") DO UPDATE SET "Fingerprint" = EXCLUDED."Fingerprint";
                    WITH added AS (
                        INSERT INTO "LexicalPostings" ("Term", "ListingId", "Frequency")
                        SELECT term, target_id, frequency FROM smartlost_lexical_terms(document) RETURNING "Term"
                    )
                    INSERT INTO "LexicalDocumentFrequency" ("Term", "DocumentCount") SELECT "Term", 1 FROM added
                    ON CONFLICT ("Term") DO UPDATE SET "DocumentCount" = "LexicalDocumentFrequency"."DocumentCount" + 1;
                END IF;

                UPDATE "LexicalCorpus" SET "Version" = "Version" + 1,
                    "DocumentCount" = "DocumentCount" + (new_fingerprint IS NOT NULL)::int - (old_fingerprint IS NOT NULL)::int
                WHERE "Id";
                RETURN NULL;
            END
            $refresh$;

            CREATE TRIGGER search_listing_mark_lexical BEFORE INSERT OR UPDATE OF
                "CategoryKeys", "BroadClasses", "Traits", "LexicallyIndexed", "Eligible", "CurrentPhotoId", "ChangeSequence" ON "SearchListings"
                FOR EACH ROW EXECUTE FUNCTION smartlost_mark_lexical_projection();
            CREATE TRIGGER search_listing_refresh_lexical AFTER INSERT OR UPDATE OF
                "CategoryKeys", "BroadClasses", "Traits", "LexicallyIndexed", "Eligible", "CurrentPhotoId", "ChangeSequence" OR DELETE ON "SearchListings"
                FOR EACH ROW EXECUTE FUNCTION smartlost_refresh_lexical_projection();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER search_listing_refresh_lexical ON "SearchListings";
            DROP TRIGGER search_listing_mark_lexical ON "SearchListings";
            DROP FUNCTION smartlost_refresh_lexical_projection();
            DROP FUNCTION smartlost_mark_lexical_projection();
            DROP FUNCTION smartlost_lexical_terms(text);
            DROP INDEX "IX_SearchListings_LexicalBackfill";
            ALTER TABLE "SearchListings" DROP COLUMN "LexicallyIndexed";
            DROP TABLE "LexicalPostings", "LexicalDocuments", "LexicalDocumentFrequency", "LexicalCorpus";
            ALTER TABLE "SearchListings" ENABLE TRIGGER search_listing_text_fingerprint;
            ALTER TABLE "SearchListings" ENABLE TRIGGER search_listing_text_work;
            UPDATE "SearchListings" SET "TextFingerprint" = NULL WHERE "Eligible";
            """);
    }
}
