using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class PublishedCategoryMetadata : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The two earlier branch migrations also create these columns.
        migrationBuilder.Sql("""
            ALTER TABLE "Categories" ADD COLUMN IF NOT EXISTS "BroadClass" text;
            ALTER TABLE "Listings" ADD COLUMN IF NOT EXISTS "DraftCategoryName" text,
                ADD COLUMN IF NOT EXISTS "DraftBroadClass" text,
                ADD COLUMN IF NOT EXISTS "Latitude" double precision,
                ADD COLUMN IF NOT EXISTS "Longitude" double precision;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // ReusableCategoryCatalog and MapCoordinates now own these columns. Keep the deployed migration ID.
    }
}
