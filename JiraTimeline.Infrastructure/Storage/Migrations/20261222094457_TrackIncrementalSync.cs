using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class TrackIncrementalSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "JiraId",
                table: "Issues",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DirectoryStarted",
                table: "Imports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FullStarted",
                table: "Imports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SyncStarted",
                table: "Imports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Issues_JiraId",
                table: "Issues",
                column: "JiraId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Issues_JiraId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "JiraId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "DirectoryStarted",
                table: "Imports");

            migrationBuilder.DropColumn(
                name: "FullStarted",
                table: "Imports");

            migrationBuilder.DropColumn(
                name: "SyncStarted",
                table: "Imports");
        }
    }
}
