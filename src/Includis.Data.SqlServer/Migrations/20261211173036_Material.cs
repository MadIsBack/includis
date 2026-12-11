using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Includis.Data.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class Material : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "MixDurationSec",
                table: "FeedPoint",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<Guid>(
                name: "MachineId",
                table: "Container",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OpenedAt",
                table: "Container",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ContainerQuantity",
                table: "Article",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "UsesContainers",
                table: "Article",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ArticleOperation",
                columns: table => new
                {
                    ArticleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    MachineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Operation = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    StartAfterPercent = table.Column<int>(type: "int", nullable: false),
                    TakeGoodFromPrevious = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArticleOperation", x => new { x.ArticleId, x.Position });
                    table.ForeignKey(
                        name: "FK_ArticleOperation_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ArticleOperation_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArticleOperation_MachineId",
                table: "ArticleOperation",
                column: "MachineId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArticleOperation");

            migrationBuilder.DropColumn(
                name: "MixDurationSec",
                table: "FeedPoint");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "Container");

            migrationBuilder.DropColumn(
                name: "OpenedAt",
                table: "Container");

            migrationBuilder.DropColumn(
                name: "ContainerQuantity",
                table: "Article");

            migrationBuilder.DropColumn(
                name: "UsesContainers",
                table: "Article");
        }
    }
}
