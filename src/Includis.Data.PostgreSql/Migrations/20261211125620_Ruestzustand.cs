using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Includis.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Ruestzustand : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Shot_ProductionOrder_OrderId",
                table: "Shot");

            migrationBuilder.DropForeignKey(
                name: "FK_Shot_Tool_ToolId",
                table: "Shot");

            migrationBuilder.DropIndex(
                name: "IX_Shot_OrderId",
                table: "Shot");

            migrationBuilder.DropColumn(
                name: "OrderId",
                table: "Shot");

            migrationBuilder.DropColumn(
                name: "OrderStatus",
                table: "Shot");

            migrationBuilder.RenameColumn(
                name: "ToolId",
                table: "Shot",
                newName: "SetupId");

            // Bisher stand hier das Werkzeug; der Rüstzustand wird beim nächsten Neuzuordnen gesetzt.
            migrationBuilder.Sql("UPDATE \"Shot\" SET \"SetupId\" = NULL");

            migrationBuilder.RenameIndex(
                name: "IX_Shot_ToolId",
                table: "Shot",
                newName: "IX_Shot_SetupId");

            migrationBuilder.AddColumn<int>(
                name: "MaxMultiplier",
                table: "Tool",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxParallelUse",
                table: "Tool",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "ArticleMaterial",
                columns: table => new
                {
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    MaterialId = table.Column<Guid>(type: "uuid", nullable: false),
                    PerPart = table.Column<bool>(type: "boolean", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArticleMaterial", x => new { x.ArticleId, x.Position });
                    table.ForeignKey(
                        name: "FK_ArticleMaterial_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ArticleMaterial_Material_MaterialId",
                        column: x => x.MaterialId,
                        principalTable: "Material",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MachineSetup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineSetup", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OrderMaterial",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    MaterialId = table.Column<Guid>(type: "uuid", nullable: false),
                    PerPart = table.Column<bool>(type: "boolean", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderMaterial", x => new { x.OrderId, x.Position });
                    table.ForeignKey(
                        name: "FK_OrderMaterial_Material_MaterialId",
                        column: x => x.MaterialId,
                        principalTable: "Material",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderMaterial_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ToolCavity",
                columns: table => new
                {
                    ToolId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    ActiveCavities = table.Column<int>(type: "integer", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    MaxCavities = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ToolCavity", x => new { x.ToolId, x.Position });
                    table.ForeignKey(
                        name: "FK_ToolCavity_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ToolCavity_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductionSummary",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    SetupId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BucketStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Strokes = table.Column<long>(type: "bigint", nullable: false),
                    Parts = table.Column<long>(type: "bigint", nullable: false),
                    Cavities = table.Column<int>(type: "integer", nullable: false),
                    CycleTimeAvgSec = table.Column<double>(type: "double precision", nullable: true),
                    CycleTimeMinSec = table.Column<double>(type: "double precision", nullable: true),
                    CycleTimeMaxSec = table.Column<double>(type: "double precision", nullable: true),
                    CycleCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionSummary", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionSummary_MachineSetup_SetupId",
                        column: x => x.SetupId,
                        principalTable: "MachineSetup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionSummary_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionSummary_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SetupOutput",
                columns: table => new
                {
                    SetupId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Cavities = table.Column<int>(type: "integer", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToolId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SetupOutput", x => new { x.SetupId, x.Position });
                    table.ForeignKey(
                        name: "FK_SetupOutput_MachineSetup_SetupId",
                        column: x => x.SetupId,
                        principalTable: "MachineSetup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SetupOutput_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SetupOutput_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SetupTool",
                columns: table => new
                {
                    SetupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToolId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SetupTool", x => new { x.SetupId, x.ToolId });
                    table.ForeignKey(
                        name: "FK_SetupTool_MachineSetup_SetupId",
                        column: x => x.SetupId,
                        principalTable: "MachineSetup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SetupTool_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArticleMaterial_MaterialId",
                table: "ArticleMaterial",
                column: "MaterialId");

            migrationBuilder.CreateIndex(
                name: "IX_MachineSetup_MachineId_ValidFrom",
                table: "MachineSetup",
                columns: new[] { "MachineId", "ValidFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderMaterial_MaterialId",
                table: "OrderMaterial",
                column: "MaterialId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSummary_MachineId_BucketStart",
                table: "ProductionSummary",
                columns: new[] { "MachineId", "BucketStart" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSummary_OrderId_BucketStart",
                table: "ProductionSummary",
                columns: new[] { "OrderId", "BucketStart" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSummary_SetupId",
                table: "ProductionSummary",
                column: "SetupId");

            migrationBuilder.CreateIndex(
                name: "IX_SetupOutput_OrderId",
                table: "SetupOutput",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_SetupOutput_ToolId",
                table: "SetupOutput",
                column: "ToolId");

            migrationBuilder.CreateIndex(
                name: "IX_SetupTool_ToolId",
                table: "SetupTool",
                column: "ToolId");

            migrationBuilder.CreateIndex(
                name: "IX_ToolCavity_ArticleId",
                table: "ToolCavity",
                column: "ArticleId");

            migrationBuilder.AddForeignKey(
                name: "FK_Shot_MachineSetup_SetupId",
                table: "Shot",
                column: "SetupId",
                principalTable: "MachineSetup",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Shot_MachineSetup_SetupId",
                table: "Shot");

            migrationBuilder.DropTable(
                name: "ArticleMaterial");

            migrationBuilder.DropTable(
                name: "OrderMaterial");

            migrationBuilder.DropTable(
                name: "ProductionSummary");

            migrationBuilder.DropTable(
                name: "SetupOutput");

            migrationBuilder.DropTable(
                name: "SetupTool");

            migrationBuilder.DropTable(
                name: "ToolCavity");

            migrationBuilder.DropTable(
                name: "MachineSetup");

            migrationBuilder.DropColumn(
                name: "MaxMultiplier",
                table: "Tool");

            migrationBuilder.DropColumn(
                name: "MaxParallelUse",
                table: "Tool");

            migrationBuilder.RenameColumn(
                name: "SetupId",
                table: "Shot",
                newName: "ToolId");

            migrationBuilder.RenameIndex(
                name: "IX_Shot_SetupId",
                table: "Shot",
                newName: "IX_Shot_ToolId");

            migrationBuilder.AddColumn<Guid>(
                name: "OrderId",
                table: "Shot",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrderStatus",
                table: "Shot",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Shot_OrderId",
                table: "Shot",
                column: "OrderId");

            migrationBuilder.AddForeignKey(
                name: "FK_Shot_ProductionOrder_OrderId",
                table: "Shot",
                column: "OrderId",
                principalTable: "ProductionOrder",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Shot_Tool_ToolId",
                table: "Shot",
                column: "ToolId",
                principalTable: "Tool",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
