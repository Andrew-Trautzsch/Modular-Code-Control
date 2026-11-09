using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mcc.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InstanceVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "instance_hash",
                table: "runs",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "instance_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    yaml = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    message = table.Column<string>(type: "text", nullable: true),
                    pull_request_url = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instance_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_instance_versions_instances_instance_id",
                        column: x => x.instance_id,
                        principalTable: "instances",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_instance_versions_instance_id_content_hash",
                table: "instance_versions",
                columns: new[] { "instance_id", "content_hash" });

            migrationBuilder.CreateIndex(
                name: "ix_instance_versions_instance_id_number",
                table: "instance_versions",
                columns: new[] { "instance_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "instance_versions");

            migrationBuilder.DropColumn(
                name: "instance_hash",
                table: "runs");
        }
    }
}
