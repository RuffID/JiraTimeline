using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class StoreImageVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImageVersion",
                table: "JiraIcons",
                type: "text",
                nullable: true,
                computedColumnSql: "encode(sha256(\"Image\"), 'hex')",
                stored: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageVersion",
                table: "AuthorAvatars",
                type: "text",
                nullable: true,
                computedColumnSql: "encode(sha256(\"Image\"), 'hex')",
                stored: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImageVersion",
                table: "JiraIcons");

            migrationBuilder.DropColumn(
                name: "ImageVersion",
                table: "AuthorAvatars");
        }
    }
}
