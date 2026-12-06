using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SmartLost.ListingsService.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddMatchChatMessages : Migration
{
    private static readonly string[] _historyColumns = ["DecisionId", "Id"];
    private static readonly string[] _retryColumns = ["DecisionId", "SenderId", "ClientMessageId"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MatchChatMessages",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                DecisionId = table.Column<Guid>(type: "uuid", nullable: false),
                SenderId = table.Column<Guid>(type: "uuid", nullable: false),
                ClientMessageId = table.Column<Guid>(type: "uuid", nullable: false),
                Text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MatchChatMessages", x => x.Id);
                table.ForeignKey(
                    name: "FK_MatchChatMessages_MatchDecisions_DecisionId",
                    column: x => x.DecisionId,
                    principalTable: "MatchDecisions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MatchChatMessages_DecisionId_Id",
            table: "MatchChatMessages",
            columns: _historyColumns);

        migrationBuilder.CreateIndex(
            name: "IX_MatchChatMessages_DecisionId_SenderId_ClientMessageId",
            table: "MatchChatMessages",
            columns: _retryColumns,
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MatchChatMessages");
    }
}
