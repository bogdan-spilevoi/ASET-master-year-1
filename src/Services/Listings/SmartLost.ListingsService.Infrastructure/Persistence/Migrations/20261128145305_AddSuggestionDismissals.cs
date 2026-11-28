using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddSuggestionDismissals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SuggestionDismissals",
            columns: table => new
            {
                OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceListingId = table.Column<Guid>(type: "uuid", nullable: false),
                CandidateListingId = table.Column<Guid>(type: "uuid", nullable: false),
                SourcePhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                CandidatePhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                SourcePhotoRevision = table.Column<int>(type: "integer", nullable: false),
                CandidatePhotoRevision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SuggestionDismissals", x => new { x.OwnerId, x.SourceListingId, x.CandidateListingId, x.SourcePhotoId, x.CandidatePhotoId });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SuggestionDismissals");
    }
}
