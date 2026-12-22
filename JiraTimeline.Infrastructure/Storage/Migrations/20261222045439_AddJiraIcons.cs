using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class AddJiraIcons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JiraIcons",
                columns: table => new
                {
                    Site = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Id = table.Column<string>(type: "text", nullable: false),
                    Image = table.Column<byte[]>(type: "bytea", nullable: true),
                    MediaType = table.Column<string>(type: "text", nullable: true),
                    LoadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JiraIcons", x => new { x.Site, x.Kind, x.Id });
                });

            migrationBuilder.Sql("""
                INSERT INTO "JiraIcons" ("Site", "Kind", "Id")
                SELECT c."Site", 'Project', p."Id"
                FROM "ProjectCatalog" c JOIN "Projects" p ON p."CatalogId" = c."Id"
                WHERE p."Id" <> '';

                INSERT INTO "JiraIcons" ("Site", "Kind", "Id")
                SELECT DISTINCT r."Site", 'IssueType', i."TypeId"
                FROM "Imports" r JOIN "Issues" i ON i."ImportId" = r."Id"
                WHERE i."TypeId" <> '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JiraIcons");
        }
    }
}
