using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

public partial class CanonicalPhotoCategories : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>("CanonicalCategoryKeys", "SearchListings", type: "text[]", nullable: false,
            defaultValueSql: "ARRAY[]::text[]");
        migrationBuilder.CreateIndex("IX_PhotoAnalyses_Target", "PhotoAnalyses", ["ListingId", "PhotoId", "PhotoRevision", "Kind"]);

        migrationBuilder.Sql("""
            CREATE FUNCTION smartlost_object_key(value text) RETURNS text
                LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
                SELECT CASE btrim(regexp_replace(lower(value), '[[:space:]]+', ' ', 'g'))
                    WHEN 'mug' THEN 'mug' WHEN 'coffee mug' THEN 'mug' WHEN 'tea mug' THEN 'mug'
                    WHEN 'backpack' THEN 'backpack' WHEN 'rucksack' THEN 'backpack' WHEN 'school backpack' THEN 'backpack'
                    WHEN 'wallet' THEN 'wallet' WHEN 'billfold' THEN 'wallet'
                    WHEN 'keys' THEN 'keys' WHEN 'key' THEN 'keys' WHEN 'keyring' THEN 'keys'
                    WHEN 'water bottle' THEN 'water bottle' WHEN 'drinking bottle' THEN 'water bottle'
                    WHEN 'toy car' THEN 'toy car' WHEN 'model car' THEN 'toy car'
                    WHEN 'toy boat' THEN 'toy boat' WHEN 'model boat' THEN 'toy boat'
                    WHEN 'soda can' THEN 'soda can' WHEN 'drink can' THEN 'soda can'
                    WHEN 'telephone' THEN 'telephone' WHEN 'desk phone' THEN 'telephone' WHEN 'landline phone' THEN 'telephone'
                    WHEN 'mobile phone' THEN 'smartphone' WHEN 'cell phone' THEN 'smartphone' WHEN 'smartphone' THEN 'smartphone'
                    WHEN 'headphones' THEN 'headphones' WHEN 'headset' THEN 'headphones'
                    WHEN 'stapler' THEN 'stapler' WHEN 'ring' THEN 'ring' WHEN 'umbrella' THEN 'umbrella'
                END
            $$;

            CREATE FUNCTION smartlost_refresh_photo_categories() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                confirmed text[];
                specific text[];
                detected text;
            BEGIN
                SELECT ARRAY(SELECT DISTINCT coalesce(smartlost_object_key(key), key)
                    FROM unnest(NEW."CategoryKeys") k(key) ORDER BY 1) INTO confirmed;
                SELECT ARRAY(SELECT key FROM unnest(confirmed) k(key)
                    WHERE key <> ALL(ARRAY['other','miscellaneous','personal items','household','toy','toys',
                        'electronics','accessories','clothing','drinkware','office supplies','bag'])
                    ORDER BY key) INTO specific;
                IF cardinality(specific) > 0 THEN
                    NEW."CanonicalCategoryKeys" := specific;
                ELSIF cardinality(confirmed) > 0 THEN
                    SELECT CASE WHEN count(*) = 1 THEN min(
                        CASE WHEN jsonb_typeof(a."SuggestionsJson"->'objects') = 'array'
                            AND a."SuggestionsJson"->'uncertainties' = '[]'::jsonb THEN
                            CASE WHEN jsonb_array_length(a."SuggestionsJson"->'objects') = 1 THEN
                                smartlost_object_key(a."SuggestionsJson"->'objects'->0->>'objectType') END
                        END) END INTO detected
                    FROM "PhotoAnalyses" a WHERE a."ListingId" = NEW."Id"
                        AND a."PhotoId" = NEW."CurrentPhotoId" AND a."PhotoRevision" = NEW."CurrentPhotoRevision"
                        AND a."Kind" = 0 AND a."State" = 'Ready' AND a."ErrorCode" IS NULL
                        AND a."ModelVersion" = 'qwen3-vl-4b-instruct:image-labels-v1';
                    NEW."CanonicalCategoryKeys" := CASE WHEN detected IS NOT NULL THEN ARRAY[detected] ELSE confirmed END;
                ELSE
                    NEW."CanonicalCategoryKeys" := confirmed;
                END IF;
                RETURN NEW;
            END
            $$;

            CREATE TRIGGER search_listing_category_keys BEFORE INSERT OR UPDATE OF
                "CategoryKeys", "CurrentPhotoId", "CurrentPhotoRevision", "CanonicalCategoryKeys" ON "SearchListings"
                FOR EACH ROW EXECUTE FUNCTION smartlost_refresh_photo_categories();

            CREATE FUNCTION smartlost_refresh_categories_after_traits() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                target record;
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    target := OLD;
                ELSIF NEW."Kind" = 0 AND NEW."State" = 'Ready' THEN
                    target := NEW;
                ELSIF TG_OP = 'UPDATE' THEN
                    target := OLD;
                ELSE
                    RETURN NULL;
                END IF;
                IF target."Kind" = 0 AND target."State" = 'Ready' THEN
                    PERFORM pg_advisory_xact_lock(641807, (hashtextextended(target."ListingId"::text, 0) & 1023)::integer);
                    UPDATE "SearchListings" SET "CanonicalCategoryKeys" = "CanonicalCategoryKeys"
                    WHERE "Id" = target."ListingId" AND "CurrentPhotoId" = target."PhotoId"
                        AND "CurrentPhotoRevision" = target."PhotoRevision";
                END IF;
                RETURN NULL;
            END
            $$;

            CREATE TRIGGER photo_traits_category_keys AFTER INSERT OR UPDATE OF "State", "SuggestionsJson", "ModelVersion", "ErrorCode"
                OR DELETE ON "PhotoAnalyses" FOR EACH ROW EXECUTE FUNCTION smartlost_refresh_categories_after_traits();

            DO $$
            DECLARE
                after_id uuid;
                batch uuid[];
            BEGIN
                LOOP
                    SELECT array_agg("Id" ORDER BY "Id") INTO batch FROM (
                        SELECT "Id" FROM "SearchListings" WHERE after_id IS NULL OR "Id" > after_id
                        ORDER BY "Id" LIMIT 500
                    ) page;
                    EXIT WHEN batch IS NULL;
                    UPDATE "SearchListings" SET "CanonicalCategoryKeys" = "CanonicalCategoryKeys" WHERE "Id" = ANY(batch);
                    after_id := batch[cardinality(batch)];
                END LOOP;
            END
            $$;
            """);
        migrationBuilder.CreateIndex("IX_SearchListings_CanonicalCategoryKeys", "SearchListings", "CanonicalCategoryKeys",
            filter: "\"Eligible\"").Annotation("Npgsql:IndexMethod", "gin");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER photo_traits_category_keys ON "PhotoAnalyses";
            DROP TRIGGER search_listing_category_keys ON "SearchListings";
            DROP FUNCTION smartlost_refresh_categories_after_traits();
            DROP FUNCTION smartlost_refresh_photo_categories();
            DROP FUNCTION smartlost_object_key(text);
            """);
        migrationBuilder.DropIndex("IX_PhotoAnalyses_Target", "PhotoAnalyses");
        migrationBuilder.DropIndex("IX_SearchListings_CanonicalCategoryKeys", "SearchListings");
        migrationBuilder.DropColumn("CanonicalCategoryKeys", "SearchListings");
    }
}
