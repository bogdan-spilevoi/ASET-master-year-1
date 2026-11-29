using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddPhotoFocus : Migration
{
    private static readonly string[] _dueColumns = ["State", "DueAt"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PhotoFocusJobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ListingId = table.Column<Guid>(type: "uuid", nullable: false),
                PhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                PhotoRevision = table.Column<int>(type: "integer", nullable: false),
                RequestJson = table.Column<string>(type: "text", nullable: false),
                State = table.Column<string>(type: "text", nullable: false),
                DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Attempt = table.Column<int>(type: "integer", nullable: false),
                Lease = table.Column<Guid>(type: "uuid", nullable: false),
                RepresentationId = table.Column<Guid>(type: "uuid", nullable: true),
                ErrorCode = table.Column<string>(type: "text", nullable: true),
                ProposalsJson = table.Column<string>(type: "text", nullable: true),
                Vector = table.Column<float[]>(type: "real[]", nullable: true),
                ModelVersion = table.Column<string>(type: "text", nullable: true),
                PreprocessingVersion = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PhotoFocusJobs", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PhotoFocusSelections",
            columns: table => new
            {
                ListingId = table.Column<Guid>(type: "uuid", nullable: false),
                PhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                PhotoRevision = table.Column<int>(type: "integer", nullable: false),
                SelectedCropId = table.Column<Guid>(type: "uuid", nullable: true),
                ActiveCropId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PhotoFocusSelections", x => new { x.ListingId, x.PhotoId, x.PhotoRevision });
            });

        migrationBuilder.CreateIndex(
            name: "IX_PhotoFocusJobs_State_DueAt",
            table: "PhotoFocusJobs",
            columns: _dueColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PhotoFocusJobs");

        migrationBuilder.DropTable(
            name: "PhotoFocusSelections");
    }
}
