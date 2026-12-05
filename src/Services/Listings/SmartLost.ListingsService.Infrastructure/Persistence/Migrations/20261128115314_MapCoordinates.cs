using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class MapCoordinates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""ALTER TABLE "Listings" ADD COLUMN IF NOT EXISTS "Latitude" double precision;""");

        migrationBuilder.Sql("""ALTER TABLE "Listings" ADD COLUMN IF NOT EXISTS "Longitude" double precision;""");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Listings_Coordinates",
            table: "Listings",
            sql: "(\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Listings_Coordinates",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "Listings");
    }
}
