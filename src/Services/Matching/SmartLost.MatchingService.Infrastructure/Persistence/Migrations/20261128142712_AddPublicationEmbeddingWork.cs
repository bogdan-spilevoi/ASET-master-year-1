using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddPublicationEmbeddingWork : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsPublicationWork",
            table: "EmbeddingPreparationTasks",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsPublicationWork",
            table: "EmbeddingPreparationTasks");
    }
}
