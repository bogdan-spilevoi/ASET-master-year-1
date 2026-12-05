using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class MapCoordinates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "SearchListings",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "SearchListings",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_SearchListings_Coordinates",
            table: "SearchListings",
            sql: "(\"Latitude\" IS NULL AND \"Longitude\" IS NULL) OR (\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"Latitude\" BETWEEN -90 AND 90 AND \"Longitude\" BETWEEN -180 AND 180)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_SearchListings_Coordinates",
            table: "SearchListings");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "SearchListings");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "SearchListings");
    }
}
