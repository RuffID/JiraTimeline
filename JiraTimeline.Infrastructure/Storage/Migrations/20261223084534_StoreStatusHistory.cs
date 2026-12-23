using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class StoreStatusHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "History",
                table: "Issues",
                type: "jsonb",
                nullable: true);

            // Старая граница updated не охватывает давно завершённые задачи.
            migrationBuilder.Sql("""UPDATE "Imports" SET "SyncStarted" = NULL""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "History",
                table: "Issues");
        }
    }
}
