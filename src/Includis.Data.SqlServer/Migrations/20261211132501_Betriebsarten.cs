using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Includis.Data.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class Betriebsarten : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "Status",
                table: "ProductionSummary",
                newName: "Kind");

            migrationBuilder.RenameColumn(
                name: "BucketStart",
                table: "ProductionSummary",
                newName: "PeriodStart");

            migrationBuilder.RenameIndex(
                name: "IX_ProductionSummary_OrderId_BucketStart",
                table: "ProductionSummary",
                newName: "IX_ProductionSummary_OrderId_PeriodStart");

            migrationBuilder.RenameIndex(
                name: "IX_ProductionSummary_MachineId_BucketStart",
                table: "ProductionSummary",
                newName: "IX_ProductionSummary_MachineId_PeriodStart");

            migrationBuilder.AddColumn<bool>(
                name: "SamplingInOee",
                table: "SystemSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "OptimizationParts",
                table: "ShiftKpi",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<double>(
                name: "OptimizationTimeSec",
                table: "ShiftKpi",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<long>(
                name: "SamplingParts",
                table: "ShiftKpi",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<double>(
                name: "SamplingTimeSec",
                table: "ShiftKpi",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AlterColumn<Guid>(
                name: "OrderId",
                table: "ProductionSummary",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PeriodEnd",
                table: "ProductionSummary",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            // Bisherige Abschnitte waren Viertelstunden.
            migrationBuilder.Sql("UPDATE [ProductionSummary] SET [PeriodEnd] = DATEADD(minute, 15, [PeriodStart])");

            migrationBuilder.AddColumn<string>(
                name: "RunGroup",
                table: "ProductionOrder",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "DowntimeReason",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MachineMode",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MachineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    From = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    To = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Cavities = table.Column<int>(type: "int", nullable: true),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineMode", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MachineMode_DowntimeReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "DowntimeReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MachineMode_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MachineMode_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderTool",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToolId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderTool", x => new { x.OrderId, x.ToolId });
                    table.ForeignKey(
                        name: "FK_OrderTool_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OrderTool_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MachineMode_MachineId_From",
                table: "MachineMode",
                columns: new[] { "MachineId", "From" });

            migrationBuilder.CreateIndex(
                name: "IX_MachineMode_OrderId",
                table: "MachineMode",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_MachineMode_ReasonId",
                table: "MachineMode",
                column: "ReasonId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderTool_ToolId",
                table: "OrderTool",
                column: "ToolId");

            migrationBuilder.AddForeignKey(
                name: "FK_MachineSetup_Machine_MachineId",
                table: "MachineSetup",
                column: "MachineId",
                principalTable: "Machine",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MachineSetup_Machine_MachineId",
                table: "MachineSetup");

            migrationBuilder.DropTable(
                name: "MachineMode");

            migrationBuilder.DropTable(
                name: "OrderTool");

            migrationBuilder.DropColumn(
                name: "SamplingInOee",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "OptimizationParts",
                table: "ShiftKpi");

            migrationBuilder.DropColumn(
                name: "OptimizationTimeSec",
                table: "ShiftKpi");

            migrationBuilder.DropColumn(
                name: "SamplingParts",
                table: "ShiftKpi");

            migrationBuilder.DropColumn(
                name: "SamplingTimeSec",
                table: "ShiftKpi");

            migrationBuilder.DropColumn(
                name: "PeriodEnd",
                table: "ProductionSummary");

            migrationBuilder.DropColumn(
                name: "RunGroup",
                table: "ProductionOrder");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "DowntimeReason");

            migrationBuilder.RenameColumn(
                name: "PeriodStart",
                table: "ProductionSummary",
                newName: "BucketStart");

            migrationBuilder.RenameColumn(
                name: "Kind",
                table: "ProductionSummary",
                newName: "Status");

            migrationBuilder.RenameIndex(
                name: "IX_ProductionSummary_OrderId_PeriodStart",
                table: "ProductionSummary",
                newName: "IX_ProductionSummary_OrderId_BucketStart");

            migrationBuilder.RenameIndex(
                name: "IX_ProductionSummary_MachineId_PeriodStart",
                table: "ProductionSummary",
                newName: "IX_ProductionSummary_MachineId_BucketStart");

            migrationBuilder.AlterColumn<Guid>(
                name: "OrderId",
                table: "ProductionSummary",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
