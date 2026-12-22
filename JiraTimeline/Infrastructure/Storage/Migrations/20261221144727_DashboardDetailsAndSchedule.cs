using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class DashboardDetailsAndSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Comment",
                table: "Worklogs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatusColor",
                table: "Issues",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuthorAvatars",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    Site = table.Column<string>(type: "text", nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false),
                    Image = table.Column<byte[]>(type: "bytea", nullable: true),
                    MediaType = table.Column<string>(type: "text", nullable: true),
                    Checked = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthorAvatars", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncSchedule",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    LastRun = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncSchedule", x => x.Id);
                    table.CheckConstraint("OneSchedule", "\"Id\" = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthorAvatars");

            migrationBuilder.DropTable(
                name: "SyncSchedule");

            migrationBuilder.DropColumn(
                name: "Comment",
                table: "Worklogs");

            migrationBuilder.DropColumn(
                name: "StatusColor",
                table: "Issues");
        }
    }
}
