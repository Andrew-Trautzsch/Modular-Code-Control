using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mcc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ToolEditing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "base_version_id",
                table: "tool_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "promoted_at",
                table: "tool_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pull_request_url",
                table: "tool_versions",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_tool_versions_base_version_id",
                table: "tool_versions",
                column: "base_version_id");

            migrationBuilder.AddForeignKey(
                name: "fk_tool_versions_tool_versions_base_version_id",
                table: "tool_versions",
                column: "base_version_id",
                principalTable: "tool_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Versions already live (from `mcc tools publish`) went live when they were published.
            migrationBuilder.Sql("UPDATE tool_versions SET promoted_at = published_at WHERE status = 'live';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_tool_versions_tool_versions_base_version_id",
                table: "tool_versions");

            migrationBuilder.DropIndex(
                name: "ix_tool_versions_base_version_id",
                table: "tool_versions");

            migrationBuilder.DropColumn(
                name: "base_version_id",
                table: "tool_versions");

            migrationBuilder.DropColumn(
                name: "promoted_at",
                table: "tool_versions");

            migrationBuilder.DropColumn(
                name: "pull_request_url",
                table: "tool_versions");
        }
    }
}
