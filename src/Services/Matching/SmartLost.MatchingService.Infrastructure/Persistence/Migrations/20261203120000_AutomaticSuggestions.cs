using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MatchingDbContext))]
[Migration("20261203120000_AutomaticSuggestions")]
public sealed class AutomaticSuggestions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE "AutomaticSuggestionWork" (
                "ListingId" uuid PRIMARY KEY,
                "Token" uuid NOT NULL,
                "AvailableAt" timestamptz NOT NULL
            );
            CREATE INDEX "IX_AutomaticSuggestionWork_Due" ON "AutomaticSuggestionWork" ("AvailableAt", "ListingId");

            CREATE TABLE "AutomaticSuggestionPairs" (
                "LostId" uuid NOT NULL,
                "FoundId" uuid NOT NULL,
                "LostPhotoId" uuid NOT NULL,
                "LostPhotoRevision" integer NOT NULL,
                "FoundPhotoId" uuid NOT NULL,
                "FoundPhotoRevision" integer NOT NULL,
                "Similarity" double precision NOT NULL,
                "Score" double precision NOT NULL,
                PRIMARY KEY ("LostId", "FoundId")
            );
            CREATE INDEX "IX_AutomaticSuggestionPairs_FoundId" ON "AutomaticSuggestionPairs" ("FoundId", "LostId");

            CREATE TABLE "AutomaticSuggestionVersions" (
                "ListingId" uuid PRIMARY KEY,
                "Version" bigint NOT NULL CHECK ("Version" >= 0)
            );

            CREATE FUNCTION smartlost_enqueue_automatic_suggestions(target_id uuid) RETURNS void
                LANGUAGE sql AS $enqueue$
                INSERT INTO "AutomaticSuggestionWork" ("ListingId", "Token", "AvailableAt")
                VALUES (target_id, gen_random_uuid(), clock_timestamp())
                ON CONFLICT ("ListingId") DO UPDATE SET
                    "Token" = EXCLUDED."Token", "AvailableAt" = EXCLUDED."AvailableAt";
            $enqueue$;

            CREATE FUNCTION smartlost_queue_suggestion_projection() RETURNS trigger LANGUAGE plpgsql AS $projection$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    IF OLD."Eligible" AND OLD."CurrentPhotoId" IS NOT NULL THEN
                        PERFORM smartlost_enqueue_automatic_suggestions(OLD."Id");
                    END IF;
                    RETURN NULL;
                END IF;

                IF TG_OP = 'UPDATE' THEN
                    IF (OLD."Eligible", OLD."CurrentPhotoId", OLD."CurrentPhotoRevision", OLD."OccurredOn",
                        OLD."Type", OLD."AuthorId", OLD."CategoryKeys", OLD."BroadClasses", OLD."Traits",
                        OLD."CanonicalCategoryKeys", OLD."LexicallyIndexed", OLD."ChangeSequence" > 0)
                        IS NOT DISTINCT FROM
                       (NEW."Eligible", NEW."CurrentPhotoId", NEW."CurrentPhotoRevision", NEW."OccurredOn",
                        NEW."Type", NEW."AuthorId", NEW."CategoryKeys", NEW."BroadClasses", NEW."Traits",
                        NEW."CanonicalCategoryKeys", NEW."LexicallyIndexed", NEW."ChangeSequence" > 0) THEN
                        RETURN NULL;
                    END IF;
                    IF OLD."Eligible" AND OLD."CurrentPhotoId" IS NOT NULL THEN
                        PERFORM smartlost_enqueue_automatic_suggestions(NEW."Id");
                        RETURN NULL;
                    END IF;
                END IF;

                -- A published projection may already have a vector cached by draft analysis.
                IF NEW."Eligible" AND NEW."CurrentPhotoId" IS NOT NULL THEN
                    PERFORM smartlost_enqueue_automatic_suggestions(NEW."Id");
                END IF;
                RETURN NULL;
            END
            $projection$;

            CREATE FUNCTION smartlost_queue_suggestion_embedding() RETURNS trigger LANGUAGE plpgsql AS $embedding$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    PERFORM smartlost_enqueue_automatic_suggestions(OLD."ListingId");
                ELSE
                    -- Queue independently of the projection. Draft inference and publication may commit concurrently.
                    PERFORM smartlost_enqueue_automatic_suggestions(NEW."ListingId");
                END IF;
                RETURN NULL;
            END
            $embedding$;

            CREATE FUNCTION smartlost_queue_suggestion_crop() RETURNS trigger LANGUAGE plpgsql AS $crop$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    IF OLD."ActiveCropId" IS NOT NULL THEN
                        PERFORM smartlost_enqueue_automatic_suggestions(OLD."ListingId");
                    END IF;
                ELSIF TG_OP = 'UPDATE' THEN
                    IF OLD."ActiveCropId" IS DISTINCT FROM NEW."ActiveCropId" THEN
                        PERFORM smartlost_enqueue_automatic_suggestions(NEW."ListingId");
                    END IF;
                ELSIF NEW."ActiveCropId" IS NOT NULL THEN
                    PERFORM smartlost_enqueue_automatic_suggestions(NEW."ListingId");
                END IF;
                RETURN NULL;
            END
            $crop$;

            CREATE TRIGGER search_listing_queue_automatic_suggestions AFTER INSERT OR UPDATE OF
                "Eligible", "CurrentPhotoId", "CurrentPhotoRevision", "OccurredOn", "Type", "AuthorId",
                "CategoryKeys", "BroadClasses", "Traits", "CanonicalCategoryKeys", "LexicallyIndexed", "ChangeSequence"
                OR DELETE ON "SearchListings" FOR EACH ROW EXECUTE FUNCTION smartlost_queue_suggestion_projection();
            CREATE TRIGGER image_embedding_queue_automatic_suggestions AFTER INSERT OR UPDATE OF "Vector" OR DELETE
                ON "ImageEmbeddings" FOR EACH ROW EXECUTE FUNCTION smartlost_queue_suggestion_embedding();
            CREATE TRIGGER active_crop_queue_automatic_suggestions AFTER INSERT OR UPDATE OF "ActiveCropId" OR DELETE
                ON "PhotoFocusSelections" FOR EACH ROW EXECUTE FUNCTION smartlost_queue_suggestion_crop();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER active_crop_queue_automatic_suggestions ON "PhotoFocusSelections";
            DROP TRIGGER image_embedding_queue_automatic_suggestions ON "ImageEmbeddings";
            DROP TRIGGER search_listing_queue_automatic_suggestions ON "SearchListings";
            DROP FUNCTION smartlost_queue_suggestion_crop();
            DROP FUNCTION smartlost_queue_suggestion_embedding();
            DROP FUNCTION smartlost_queue_suggestion_projection();
            DROP FUNCTION smartlost_enqueue_automatic_suggestions(uuid);
            DROP TABLE "AutomaticSuggestionVersions", "AutomaticSuggestionPairs", "AutomaticSuggestionWork";
            """);
    }
}
