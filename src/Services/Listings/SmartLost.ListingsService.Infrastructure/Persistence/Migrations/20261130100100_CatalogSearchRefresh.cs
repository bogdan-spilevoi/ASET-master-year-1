using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ListingsDbContext))]
[Migration("20261130100100_CatalogSearchRefresh")]
public sealed class CatalogSearchRefresh : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE "CatalogSearchRefresh" ("CategoryId" uuid PRIMARY KEY, "AfterListingId" uuid);
            CREATE INDEX "IX_ListingCategories_CategoryId_ListingId" ON "ListingCategories" ("CategoryId", "ListingId");

            CREATE FUNCTION smartlost_stage_catalog_search_refresh() RETURNS trigger LANGUAGE plpgsql AS $stage$
            BEGIN
                INSERT INTO "CatalogSearchRefresh" ("CategoryId") VALUES (NEW."Id")
                ON CONFLICT ("CategoryId") DO UPDATE SET "AfterListingId" = NULL;
                RETURN NULL;
            END
            $stage$;

            CREATE TRIGGER category_search_refresh AFTER UPDATE OF "NormalizedName", "BroadClass" ON "Categories"
                FOR EACH ROW WHEN ((OLD."NormalizedName", OLD."BroadClass") IS DISTINCT FROM (NEW."NormalizedName", NEW."BroadClass"))
                EXECUTE FUNCTION smartlost_stage_catalog_search_refresh();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER category_search_refresh ON "Categories";
            DROP FUNCTION smartlost_stage_catalog_search_refresh();
            DROP INDEX "IX_ListingCategories_CategoryId_ListingId";
            DROP TABLE "CatalogSearchRefresh";
            """);
    }
}
