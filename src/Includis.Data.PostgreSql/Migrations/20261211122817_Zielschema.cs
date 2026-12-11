using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Includis.Data.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class Zielschema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DowntimeReason",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    IsOrderShortage = table.Column<bool>(type: "boolean", nullable: false),
                    IsUnbookedDefault = table.Column<bool>(type: "boolean", nullable: false),
                    IsSetup = table.Column<bool>(type: "boolean", nullable: false),
                    Category = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeReason", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LabelPrinter",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Host = table.Column<string>(type: "text", nullable: false),
                    Port = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelPrinter", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LabelTemplate",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabelTemplate", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Material",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Category = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Material", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationChannel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Url = table.Column<string>(type: "text", nullable: true),
                    Token = table.Column<string>(type: "text", nullable: true),
                    Sender = table.Column<string>(type: "text", nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationChannel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationLogEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Address = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    Success = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationLogEntry", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationRule",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Events = table.Column<string>(type: "text", nullable: false),
                    MachineIds = table.Column<string>(type: "text", nullable: false),
                    GroupIds = table.Column<string>(type: "text", nullable: false),
                    Targets = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationRule", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Plant",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Plant", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportSubscription",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kinds = table.Column<string>(type: "text", nullable: false),
                    Period = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Schedule = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SendAt = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    WeekDay = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    MachineIds = table.Column<string>(type: "text", nullable: false),
                    GroupIds = table.Column<string>(type: "text", nullable: false),
                    Recipients = table.Column<string>(type: "text", nullable: false),
                    AttachCsv = table.Column<bool>(type: "boolean", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    LastSentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportSubscription", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Role",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Role", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScrapReason",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScrapReason", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SystemSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScrapMode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    UnbookedDowntimeMode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    UnbookedDowntimeAlertMinutes = table.Column<int>(type: "integer", nullable: false),
                    DefaultLanguage = table.Column<string>(type: "text", nullable: false),
                    TerminalLogin = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PlanningPerformance = table.Column<double>(type: "double precision", nullable: false),
                    CycleToleranceTaskCount = table.Column<int>(type: "integer", nullable: false),
                    ErpFeedbackMode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ErpFeedbackTarget = table.Column<string>(type: "text", nullable: true),
                    AiWriteEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "User",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Login = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    RfidCode = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PersonnelNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Language = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Phone = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_User", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Article",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TargetCycleSec = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Article", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Article_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CalendarDefinition",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProductionDayStart = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Shifts = table.Column<string>(type: "text", nullable: false),
                    WorkingDays = table.Column<string>(type: "text", nullable: false),
                    Exceptions = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarDefinition", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalendarDefinition_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MachineGroup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineGroup", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MachineGroup_MachineGroup_ParentId",
                        column: x => x.ParentId,
                        principalTable: "MachineGroup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MachineGroup_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MaterialDelivery",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Supplier = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeliveryNote = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaterialDelivery", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaterialDelivery_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Tool",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Multiplier = table.Column<int>(type: "integer", nullable: false),
                    ToolLifeStrokes = table.Column<long>(type: "bigint", nullable: true),
                    ToolLifeWarningShare = table.Column<double>(type: "double precision", nullable: false),
                    StrokesSinceReset = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tool", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Tool_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RoleActivity",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Activity = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleActivity", x => new { x.RoleId, x.Activity });
                    table.ForeignKey(
                        name: "FK_RoleActivity_Role_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Role",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RoleAssignment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleAssignment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RoleAssignment_Role_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Role",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RoleAssignment_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkDocument",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkDocument", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkDocument_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Machine",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CalendarId = table.Column<Guid>(type: "uuid", nullable: true),
                    SignalSource = table.Column<string>(type: "text", nullable: true),
                    ShortStopThresholdSec = table.Column<double>(type: "double precision", nullable: false),
                    CycleToleranceMinusPercent = table.Column<double>(type: "double precision", nullable: false),
                    CycleTolerancePlusPercent = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Machine", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Machine_CalendarDefinition_CalendarId",
                        column: x => x.CalendarId,
                        principalTable: "CalendarDefinition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Machine_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeReasonGroup",
                columns: table => new
                {
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeReasonGroup", x => new { x.ReasonId, x.GroupId });
                    table.ForeignKey(
                        name: "FK_DowntimeReasonGroup_DowntimeReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "DowntimeReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DowntimeReasonGroup_MachineGroup_GroupId",
                        column: x => x.GroupId,
                        principalTable: "MachineGroup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScrapReasonGroup",
                columns: table => new
                {
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScrapReasonGroup", x => new { x.ReasonId, x.GroupId });
                    table.ForeignKey(
                        name: "FK_ScrapReasonGroup_MachineGroup_GroupId",
                        column: x => x.GroupId,
                        principalTable: "MachineGroup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScrapReasonGroup_ScrapReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "ScrapReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MaterialLot",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    MaterialId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: true),
                    SupplierLot = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BestBefore = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaterialLot", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaterialLot_MaterialDelivery_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "MaterialDelivery",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MaterialLot_Material_MaterialId",
                        column: x => x.MaterialId,
                        principalTable: "Material",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MaterialLot_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RoleAssignmentPlant",
                columns: table => new
                {
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleAssignmentPlant", x => new { x.AssignmentId, x.PlantId });
                    table.ForeignKey(
                        name: "FK_RoleAssignmentPlant_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RoleAssignmentPlant_RoleAssignment_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "RoleAssignment",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeAssignment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    End = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeAssignment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DowntimeAssignment_DowntimeReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "DowntimeReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DowntimeAssignment_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DowntimeAssignment_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeReasonMachine",
                columns: table => new
                {
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeReasonMachine", x => new { x.ReasonId, x.MachineId });
                    table.ForeignKey(
                        name: "FK_DowntimeReasonMachine_DowntimeReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "DowntimeReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DowntimeReasonMachine_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EnergyReading",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EnergyReading", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EnergyReading_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FeedPoint",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FeedsId = table.Column<Guid>(type: "uuid", nullable: true),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: true),
                    Component = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    MinTransitSec = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedPoint", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedPoint_FeedPoint_FeedsId",
                        column: x => x.FeedsId,
                        principalTable: "FeedPoint",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FeedPoint_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FeedPoint_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MachineGroupMember",
                columns: table => new
                {
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineGroupMember", x => new { x.GroupId, x.MachineId });
                    table.ForeignKey(
                        name: "FK_MachineGroupMember_MachineGroup_GroupId",
                        column: x => x.GroupId,
                        principalTable: "MachineGroup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MachineGroupMember_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MachineState",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Running = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineState", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MachineState_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MaintenancePlan",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Basis = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Interval = table.Column<double>(type: "double precision", nullable: false),
                    LastDoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WarningShare = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenancePlan", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenancePlan_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MaterialState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaterialState", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaterialState_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProcessChannel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Min = table.Column<double>(type: "double precision", nullable: true),
                    Max = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessChannel", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessChannel_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductionOrder",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetQuantity = table.Column<long>(type: "bigint", nullable: false),
                    TargetCycleSec = table.Column<double>(type: "double precision", nullable: false),
                    Multiplier = table.Column<int>(type: "integer", nullable: false),
                    ToolId = table.Column<Guid>(type: "uuid", nullable: true),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Operation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DueDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReportedGood = table.Column<long>(type: "bigint", nullable: true),
                    TransferredSetupParts = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: true),
                    PlannedSetupMinutes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionOrder", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionOrder_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionOrder_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionOrder_Plant_PlantId",
                        column: x => x.PlantId,
                        principalTable: "Plant",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionOrder_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductionSpec",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToolId = table.Column<Guid>(type: "uuid", nullable: true),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: true),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetCycleSec = table.Column<double>(type: "double precision", nullable: true),
                    Multiplier = table.Column<int>(type: "integer", nullable: true),
                    SetupMinutes = table.Column<int>(type: "integer", nullable: true),
                    Note = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionSpec", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionSpec_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionSpec_MachineGroup_GroupId",
                        column: x => x.GroupId,
                        principalTable: "MachineGroup",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionSpec_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionSpec_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScrapReasonMachine",
                columns: table => new
                {
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScrapReasonMachine", x => new { x.ReasonId, x.MachineId });
                    table.ForeignKey(
                        name: "FK_ScrapReasonMachine_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScrapReasonMachine_ScrapReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "ScrapReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ShopfloorTask",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Details = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DoneBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DoneNote = table.Column<string>(type: "text", nullable: true),
                    SourceKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShopfloorTask", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShopfloorTask_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LotFilling",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LotId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeedPointId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LotFilling", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LotFilling_FeedPoint_FeedPointId",
                        column: x => x.FeedPointId,
                        principalTable: "FeedPoint",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LotFilling_MaterialLot_LotId",
                        column: x => x.LotId,
                        principalTable: "MaterialLot",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MaterialStateLot",
                columns: table => new
                {
                    StateId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Certain = table.Column<bool>(type: "boolean", nullable: false),
                    Component = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    LotId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaterialStateLot", x => new { x.StateId, x.Position });
                    table.ForeignKey(
                        name: "FK_MaterialStateLot_MaterialLot_LotId",
                        column: x => x.LotId,
                        principalTable: "MaterialLot",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MaterialStateLot_MaterialState_StateId",
                        column: x => x.StateId,
                        principalTable: "MaterialState",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Container",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Container", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Container_Article_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "Article",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Container_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ErpFeedback",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ErpFeedback", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ErpFeedback_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OrderEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrderEvent_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderEvent_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderEvent_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductionBooking",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionBooking", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionBooking_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionBooking_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionBooking_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScrapBooking",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    ReasonId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScrapBooking", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScrapBooking_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScrapBooking_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScrapBooking_ScrapReason_ReasonId",
                        column: x => x.ReasonId,
                        principalTable: "ScrapReason",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScrapBooking_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ShiftKpi",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    End = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActualRunTimeSec = table.Column<double>(type: "double precision", nullable: false),
                    EffectiveAvailability = table.Column<double>(type: "double precision", nullable: true),
                    Good = table.Column<long>(type: "bigint", nullable: false),
                    MachineAvailability = table.Column<double>(type: "double precision", nullable: true),
                    Oee = table.Column<double>(type: "double precision", nullable: true),
                    OrderShortageSec = table.Column<double>(type: "double precision", nullable: false),
                    Performance = table.Column<double>(type: "double precision", nullable: true),
                    PlannedCapacitySec = table.Column<double>(type: "double precision", nullable: false),
                    PlannedDowntimeSec = table.Column<double>(type: "double precision", nullable: false),
                    Produced = table.Column<long>(type: "bigint", nullable: false),
                    Quality = table.Column<double>(type: "double precision", nullable: true),
                    RunTimeOutsideCalendarSec = table.Column<double>(type: "double precision", nullable: false),
                    Scrap = table.Column<long>(type: "bigint", nullable: false),
                    ScrapRate = table.Column<double>(type: "double precision", nullable: true),
                    TargetRunTimeSec = table.Column<double>(type: "double precision", nullable: false),
                    TheoreticalRunTimeSec = table.Column<double>(type: "double precision", nullable: false),
                    TotalTimeSec = table.Column<double>(type: "double precision", nullable: false),
                    UnbookedDowntimeSec = table.Column<double>(type: "double precision", nullable: false),
                    Utilization = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftKpi", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftKpi_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ShiftKpi_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Shot",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToolId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    MaterialStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShotNumber = table.Column<long>(type: "bigint", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CycleTimeSec = table.Column<double>(type: "double precision", nullable: true),
                    Strokes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shot", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Shot_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Shot_MaterialState_MaterialStateId",
                        column: x => x.MaterialStateId,
                        principalTable: "MaterialState",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Shot_ProductionOrder_OrderId",
                        column: x => x.OrderId,
                        principalTable: "ProductionOrder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Shot_Tool_ToolId",
                        column: x => x.ToolId,
                        principalTable: "Tool",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SpecProcessLimit",
                columns: table => new
                {
                    SpecId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Max = table.Column<double>(type: "double precision", nullable: true),
                    Min = table.Column<double>(type: "double precision", nullable: true),
                    Target = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpecProcessLimit", x => new { x.SpecId, x.Position });
                    table.ForeignKey(
                        name: "FK_SpecProcessLimit_ProductionSpec_SpecId",
                        column: x => x.SpecId,
                        principalTable: "ProductionSpec",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ContainerShot",
                columns: table => new
                {
                    ContainerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    FirstShot = table.Column<long>(type: "bigint", nullable: false),
                    LastShot = table.Column<long>(type: "bigint", nullable: false),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContainerShot", x => new { x.ContainerId, x.Position });
                    table.ForeignKey(
                        name: "FK_ContainerShot_Container_ContainerId",
                        column: x => x.ContainerId,
                        principalTable: "Container",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ContainerShot_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProcessValue",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ShotId = table.Column<long>(type: "bigint", nullable: true),
                    MachineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessValue", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessValue_Machine_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machine",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProcessValue_Shot_ShotId",
                        column: x => x.ShotId,
                        principalTable: "Shot",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Article_PlantId_Number",
                table: "Article",
                columns: new[] { "PlantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CalendarDefinition_PlantId",
                table: "CalendarDefinition",
                column: "PlantId");

            migrationBuilder.CreateIndex(
                name: "IX_Container_ArticleId",
                table: "Container",
                column: "ArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_Container_Number",
                table: "Container",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Container_OrderId",
                table: "Container",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ContainerShot_MachineId",
                table: "ContainerShot",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeAssignment_MachineId_Start",
                table: "DowntimeAssignment",
                columns: new[] { "MachineId", "Start" });

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeAssignment_ReasonId",
                table: "DowntimeAssignment",
                column: "ReasonId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeAssignment_UserId",
                table: "DowntimeAssignment",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeReasonGroup_GroupId",
                table: "DowntimeReasonGroup",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeReasonMachine_MachineId",
                table: "DowntimeReasonMachine",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_EnergyReading_MachineId_Timestamp",
                table: "EnergyReading",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_ErpFeedback_OrderId",
                table: "ErpFeedback",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedPoint_FeedsId",
                table: "FeedPoint",
                column: "FeedsId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedPoint_MachineId",
                table: "FeedPoint",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedPoint_PlantId",
                table: "FeedPoint",
                column: "PlantId");

            migrationBuilder.CreateIndex(
                name: "IX_LotFilling_FeedPointId_Timestamp",
                table: "LotFilling",
                columns: new[] { "FeedPointId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_LotFilling_LotId",
                table: "LotFilling",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_Machine_CalendarId",
                table: "Machine",
                column: "CalendarId");

            migrationBuilder.CreateIndex(
                name: "IX_Machine_PlantId_Number",
                table: "Machine",
                columns: new[] { "PlantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MachineGroup_ParentId",
                table: "MachineGroup",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_MachineGroup_PlantId",
                table: "MachineGroup",
                column: "PlantId");

            migrationBuilder.CreateIndex(
                name: "IX_MachineGroupMember_MachineId",
                table: "MachineGroupMember",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_MachineState_MachineId_Timestamp",
                table: "MachineState",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenancePlan_MachineId",
                table: "MaintenancePlan",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_Material_Number",
                table: "Material",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaterialDelivery_PlantId_ExternalId",
                table: "MaterialDelivery",
                columns: new[] { "PlantId", "ExternalId" });

            migrationBuilder.CreateIndex(
                name: "IX_MaterialLot_DeliveryId",
                table: "MaterialLot",
                column: "DeliveryId");

            migrationBuilder.CreateIndex(
                name: "IX_MaterialLot_MaterialId",
                table: "MaterialLot",
                column: "MaterialId");

            migrationBuilder.CreateIndex(
                name: "IX_MaterialLot_PlantId_Number",
                table: "MaterialLot",
                columns: new[] { "PlantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaterialState_MachineId_ValidFrom",
                table: "MaterialState",
                columns: new[] { "MachineId", "ValidFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_MaterialStateLot_LotId",
                table: "MaterialStateLot",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationLogEntry_Timestamp",
                table: "NotificationLogEntry",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvent_MachineId_Timestamp",
                table: "OrderEvent",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvent_OrderId",
                table: "OrderEvent",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvent_UserId",
                table: "OrderEvent",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Plant_Code",
                table: "Plant",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessChannel_MachineId",
                table: "ProcessChannel",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessValue_MachineId_Timestamp",
                table: "ProcessValue",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessValue_ShotId",
                table: "ProcessValue",
                column: "ShotId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBooking_MachineId_Timestamp",
                table: "ProductionBooking",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBooking_OrderId",
                table: "ProductionBooking",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBooking_UserId",
                table: "ProductionBooking",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrder_ArticleId",
                table: "ProductionOrder",
                column: "ArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrder_MachineId",
                table: "ProductionOrder",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrder_PlantId_Number",
                table: "ProductionOrder",
                columns: new[] { "PlantId", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrder_ToolId",
                table: "ProductionOrder",
                column: "ToolId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSpec_ArticleId",
                table: "ProductionSpec",
                column: "ArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSpec_GroupId",
                table: "ProductionSpec",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSpec_MachineId",
                table: "ProductionSpec",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionSpec_ToolId",
                table: "ProductionSpec",
                column: "ToolId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignment_RoleId",
                table: "RoleAssignment",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignment_UserId",
                table: "RoleAssignment",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignmentPlant_PlantId",
                table: "RoleAssignmentPlant",
                column: "PlantId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapBooking_MachineId_Timestamp",
                table: "ScrapBooking",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_ScrapBooking_OrderId",
                table: "ScrapBooking",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapBooking_ReasonId",
                table: "ScrapBooking",
                column: "ReasonId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapBooking_UserId",
                table: "ScrapBooking",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapReasonGroup_GroupId",
                table: "ScrapReasonGroup",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ScrapReasonMachine_MachineId",
                table: "ScrapReasonMachine",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftKpi_MachineId_OrderId_Start",
                table: "ShiftKpi",
                columns: new[] { "MachineId", "OrderId", "Start" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftKpi_OrderId",
                table: "ShiftKpi",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ShopfloorTask_MachineId",
                table: "ShopfloorTask",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_Shot_MachineId_Timestamp",
                table: "Shot",
                columns: new[] { "MachineId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_Shot_MaterialStateId",
                table: "Shot",
                column: "MaterialStateId");

            migrationBuilder.CreateIndex(
                name: "IX_Shot_OrderId",
                table: "Shot",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_Shot_ToolId",
                table: "Shot",
                column: "ToolId");

            migrationBuilder.CreateIndex(
                name: "IX_Tool_PlantId_Number",
                table: "Tool",
                columns: new[] { "PlantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_User_Login",
                table: "User",
                column: "Login",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_User_PersonnelNumber",
                table: "User",
                column: "PersonnelNumber");

            migrationBuilder.CreateIndex(
                name: "IX_User_RfidCode",
                table: "User",
                column: "RfidCode");

            migrationBuilder.CreateIndex(
                name: "IX_WorkDocument_ArticleId",
                table: "WorkDocument",
                column: "ArticleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContainerShot");

            migrationBuilder.DropTable(
                name: "DowntimeAssignment");

            migrationBuilder.DropTable(
                name: "DowntimeReasonGroup");

            migrationBuilder.DropTable(
                name: "DowntimeReasonMachine");

            migrationBuilder.DropTable(
                name: "EnergyReading");

            migrationBuilder.DropTable(
                name: "ErpFeedback");

            migrationBuilder.DropTable(
                name: "LabelPrinter");

            migrationBuilder.DropTable(
                name: "LabelTemplate");

            migrationBuilder.DropTable(
                name: "LotFilling");

            migrationBuilder.DropTable(
                name: "MachineGroupMember");

            migrationBuilder.DropTable(
                name: "MachineState");

            migrationBuilder.DropTable(
                name: "MaintenancePlan");

            migrationBuilder.DropTable(
                name: "MaterialStateLot");

            migrationBuilder.DropTable(
                name: "NotificationChannel");

            migrationBuilder.DropTable(
                name: "NotificationLogEntry");

            migrationBuilder.DropTable(
                name: "NotificationRule");

            migrationBuilder.DropTable(
                name: "OrderEvent");

            migrationBuilder.DropTable(
                name: "ProcessChannel");

            migrationBuilder.DropTable(
                name: "ProcessValue");

            migrationBuilder.DropTable(
                name: "ProductionBooking");

            migrationBuilder.DropTable(
                name: "ReportSubscription");

            migrationBuilder.DropTable(
                name: "RoleActivity");

            migrationBuilder.DropTable(
                name: "RoleAssignmentPlant");

            migrationBuilder.DropTable(
                name: "ScrapBooking");

            migrationBuilder.DropTable(
                name: "ScrapReasonGroup");

            migrationBuilder.DropTable(
                name: "ScrapReasonMachine");

            migrationBuilder.DropTable(
                name: "ShiftKpi");

            migrationBuilder.DropTable(
                name: "ShopfloorTask");

            migrationBuilder.DropTable(
                name: "SpecProcessLimit");

            migrationBuilder.DropTable(
                name: "SystemSettings");

            migrationBuilder.DropTable(
                name: "WorkDocument");

            migrationBuilder.DropTable(
                name: "Container");

            migrationBuilder.DropTable(
                name: "DowntimeReason");

            migrationBuilder.DropTable(
                name: "FeedPoint");

            migrationBuilder.DropTable(
                name: "MaterialLot");

            migrationBuilder.DropTable(
                name: "Shot");

            migrationBuilder.DropTable(
                name: "RoleAssignment");

            migrationBuilder.DropTable(
                name: "ScrapReason");

            migrationBuilder.DropTable(
                name: "ProductionSpec");

            migrationBuilder.DropTable(
                name: "MaterialDelivery");

            migrationBuilder.DropTable(
                name: "Material");

            migrationBuilder.DropTable(
                name: "MaterialState");

            migrationBuilder.DropTable(
                name: "ProductionOrder");

            migrationBuilder.DropTable(
                name: "Role");

            migrationBuilder.DropTable(
                name: "User");

            migrationBuilder.DropTable(
                name: "MachineGroup");

            migrationBuilder.DropTable(
                name: "Article");

            migrationBuilder.DropTable(
                name: "Machine");

            migrationBuilder.DropTable(
                name: "Tool");

            migrationBuilder.DropTable(
                name: "CalendarDefinition");

            migrationBuilder.DropTable(
                name: "Plant");
        }
    }
}
