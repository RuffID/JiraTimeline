using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class QueueJiraWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JiraWebhooks",
                columns: table => new
                {
                    Delivery = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IssueId = table.Column<string>(type: "character varying(19)", maxLength: 19, nullable: true),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JiraWebhooks", x => x.Delivery);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JiraWebhooks_Due_IssueId",
                table: "JiraWebhooks",
                columns: new[] { "Due", "IssueId" },
                filter: "\"IssueId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JiraWebhooks");
        }
    }
}
