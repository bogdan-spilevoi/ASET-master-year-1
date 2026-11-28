using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <summary>
/// Adds <c>Listings.MatchingAvailability</c> and derives it from existing decisions, so the first snapshot of an
/// already reserved or recovered listing is not eligible.
/// </summary>
public partial class AddListingMatchingAvailability : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "MatchingAvailability",
            table: "Listings",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        // EF cannot derive data. MatchDecisionState Accepted = 1 and Confirmed = 3;
        // MatchingAvailability Reserved = 1 and Consumed = 2. A recovery consumes both listings.
        migrationBuilder.Sql("""
            UPDATE "Listings" SET "MatchingAvailability" = 2
            WHERE "Id" IN (SELECT "LostListingId" FROM "MatchDecisions" WHERE "State" = 3
                           UNION SELECT "FoundListingId" FROM "MatchDecisions" WHERE "State" = 3);
            UPDATE "Listings" SET "MatchingAvailability" = 1
            WHERE "MatchingAvailability" = 0
              AND "Id" IN (SELECT "LostListingId" FROM "MatchDecisions" WHERE "State" = 1
                           UNION SELECT "FoundListingId" FROM "MatchDecisions" WHERE "State" = 1);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "MatchingAvailability",
            table: "Listings");
    }
}
