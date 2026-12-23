using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class TrackAllIssueStatuses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "Resolved",
                table: "Issues",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<string>(
                name: "StatusId",
                table: "Issues",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Issues_Created",
                table: "Issues",
                column: "Created");

            // Прежний снимок не содержит давно открытых задач. Следующая синхронизация должна быть полной.
            migrationBuilder.Sql("""UPDATE "Imports" SET "SyncStarted" = NULL""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Issues_Created",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "StatusId",
                table: "Issues");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "Resolved",
                table: "Issues",
                type: "timestamp with time zone",
                nullable: false,
                // NOT NULL остановит откат при наличии открытых задач, не подменяя дату решения.
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }
    }
}
