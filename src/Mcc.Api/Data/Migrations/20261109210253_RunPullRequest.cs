using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mcc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunPullRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "pull_request",
                table: "runs",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pull_request",
                table: "runs");
        }
    }
}
