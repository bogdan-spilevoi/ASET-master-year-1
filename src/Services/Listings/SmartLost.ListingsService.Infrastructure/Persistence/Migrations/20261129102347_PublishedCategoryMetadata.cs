using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class PublishedCategoryMetadata : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DraftBroadClass",
            table: "Listings",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DraftCategoryName",
            table: "Listings",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "Listings",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "Listings",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BroadClass",
            table: "Categories",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DraftBroadClass",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "DraftCategoryName",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "BroadClass",
            table: "Categories");
    }
}
