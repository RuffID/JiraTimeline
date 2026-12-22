using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class TrackReportPublication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAt",
                table: "SyncSchedule",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EnabledAt",
                table: "SyncSchedule",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LastSuccess",
                table: "SyncSchedule",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "SyncSchedule",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Active",
                table: "AuthorAvatars",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Retry",
                table: "AuthorAvatars",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "Publication",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Site = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Previous = table.Column<byte[]>(type: "bytea", nullable: true),
                    PreviousUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Warning = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Publication", x => x.Id);
                    table.CheckConstraint("OnePublication", "\"Id\" = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Publication");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "SyncSchedule");

            migrationBuilder.DropColumn(
                name: "EnabledAt",
                table: "SyncSchedule");

            migrationBuilder.DropColumn(
                name: "LastSuccess",
                table: "SyncSchedule");

            migrationBuilder.DropColumn(
                name: "StartedAt",
                table: "SyncSchedule");

            migrationBuilder.DropColumn(
                name: "Active",
                table: "AuthorAvatars");

            migrationBuilder.DropColumn(
                name: "Retry",
                table: "AuthorAvatars");
        }
    }
}
