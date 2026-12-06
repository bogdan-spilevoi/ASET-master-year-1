using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MatchingDbContext))]
[Migration("20261206121000_PublicationSearchableTiming")]
public sealed class PublicationSearchableTiming : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>("PublicationStartedAtUtc", "EmbeddingPreparationTasks",
            type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("PublicationStartedAtUtc", "EmbeddingPreparationTasks");
    }
}
