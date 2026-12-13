using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mcc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PipelinesV2Runs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "step",
                table: "tool_skips",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "abilities",
                table: "tool_runs",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "changed_files_json",
                table: "tool_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "changes_shared",
                table: "tool_runs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "denied_tools",
                table: "tool_runs",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "output",
                table: "tool_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "output_format",
                table: "tool_runs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "relation",
                table: "tool_runs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "session_id",
                table: "tool_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "step",
                table: "tool_runs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "changed_files_json",
                table: "runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "diff",
                table: "runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "diff_truncated",
                table: "runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "task",
                table: "runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "workspace",
                table: "runs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "step",
                table: "tool_skips");

            migrationBuilder.DropColumn(
                name: "abilities",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "changed_files_json",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "changes_shared",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "denied_tools",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "output",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "output_format",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "relation",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "session_id",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "step",
                table: "tool_runs");

            migrationBuilder.DropColumn(
                name: "changed_files_json",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "diff",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "diff_truncated",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "task",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "workspace",
                table: "runs");
        }
    }
}
