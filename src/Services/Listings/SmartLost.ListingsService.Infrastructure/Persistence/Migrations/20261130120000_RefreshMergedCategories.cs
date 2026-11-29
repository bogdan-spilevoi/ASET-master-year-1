using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ListingsDbContext))]
[Migration("20261130120000_RefreshMergedCategories")]
public sealed class RefreshMergedCategories : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION smartlost_refresh_merged_category() RETURNS trigger LANGUAGE plpgsql AS $refresh$
            BEGIN
                INSERT INTO "CatalogSearchRefresh" ("CategoryId") VALUES (NEW."MergedIntoId")
                ON CONFLICT ("CategoryId") DO UPDATE SET "AfterListingId" = NULL;
                RETURN NULL;
            END
            $refresh$;
            CREATE TRIGGER category_merged AFTER UPDATE OF "MergedIntoId" ON "Categories"
                FOR EACH ROW WHEN (NEW."MergedIntoId" IS NOT NULL AND OLD."MergedIntoId" IS DISTINCT FROM NEW."MergedIntoId")
                EXECUTE FUNCTION smartlost_refresh_merged_category();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER category_merged ON "Categories";
            DROP FUNCTION smartlost_refresh_merged_category();
            """);
    }
}
