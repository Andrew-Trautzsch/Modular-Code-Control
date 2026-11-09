using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mcc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ToolPackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "files_json",
                table: "tool_versions",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "published_at",
                table: "tool_versions",
                type: "timestamp with time zone",
                nullable: true);

            // Versions recorded from telemetry before this migration were all marked live. They were only ever
            // observed in runs, never published, so mark them as such before enforcing one live version per tool.
            migrationBuilder.Sql("UPDATE tool_versions SET status = 'observed' WHERE status = 'live' AND source = 'imported';");

            migrationBuilder.CreateIndex(
                name: "ix_tool_versions_one_live_per_tool",
                table: "tool_versions",
                column: "tool_id",
                unique: true,
                filter: "status = 'live'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tool_versions_one_live_per_tool",
                table: "tool_versions");

            migrationBuilder.Sql("UPDATE tool_versions SET status = 'live' WHERE status = 'observed';");

            migrationBuilder.DropColumn(
                name: "files_json",
                table: "tool_versions");

            migrationBuilder.DropColumn(
                name: "published_at",
                table: "tool_versions");
        }
    }
}
