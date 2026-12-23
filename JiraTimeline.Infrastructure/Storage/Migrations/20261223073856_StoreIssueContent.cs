using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class StoreIssueContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "Worklogs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Content",
                table: "Issues",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ContentRevision",
                table: "Issues",
                type: "uuid",
                nullable: true);

            // Сохраняем старый отчёт до первого успешного прохода со всеми задачами.
            migrationBuilder.Sql("""UPDATE "Imports" SET "SyncStarted" = NULL""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Note",
                table: "Worklogs");

            migrationBuilder.DropColumn(
                name: "Content",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "ContentRevision",
                table: "Issues");
        }
    }
}
