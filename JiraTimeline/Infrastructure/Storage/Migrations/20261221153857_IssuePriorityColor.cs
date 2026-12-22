using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JiraTimeline.Infrastructure.Storage.Migrations
{
    /// <inheritdoc />
    public partial class IssuePriorityColor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PriorityColor",
                table: "Issues",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PriorityColor",
                table: "Issues");
        }
    }
}
