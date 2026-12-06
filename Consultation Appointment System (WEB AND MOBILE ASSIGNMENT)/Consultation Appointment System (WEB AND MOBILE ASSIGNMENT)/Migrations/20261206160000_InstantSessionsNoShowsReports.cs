using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExpertLink.Migrations
{
    /// <summary>
    /// Photo verification, "Others" specialty, no-show strikes, instant sessions (Pay &amp; Consult Now),
    /// buffer time, back-to-back sessions, join tracking, calendar SEQUENCE, time-off ranges and session reports.
    ///
    /// Users is a Table-Per-Hierarchy table: the new consultant-only columns must be NULLable
    /// (Admin / Client rows have no value there), so every existing Consultant row is backfilled
    /// with the default value right after the column is added - otherwise EF would fail to read
    /// NULL into a non-nullable int / bool property.
    /// </summary>
    public partial class InstantSessionsNoShowsReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ------------------------------------------------------------------
            // Users (consultant-only columns, TPH -> nullable in the database)
            // ------------------------------------------------------------------
            migrationBuilder.AddColumn<bool>(
                name: "AcceptingInstant",
                table: "Users",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BufferMinutes",
                table: "Users",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomSpecialty",
                table: "Users",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FlaggedForReview",
                table: "Users",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NoShowStrikes",
                table: "Users",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoRejectReason",
                table: "Users",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PhotoStatus",
                table: "Users",
                type: "int",
                nullable: true);

            // ------------------------------------------------------------------
            // Services / TimeOffs / Appointments (normal tables -> NOT NULL with a default)
            // ------------------------------------------------------------------
            migrationBuilder.AddColumn<bool>(
                name: "AllowInstant",
                table: "Services",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "EndTime",
                table: "TimeOffs",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "StartTime",
                table: "TimeOffs",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CalendarSequence",
                table: "Appointments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClientJoinedAt",
                table: "Appointments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConsultantJoinedAt",
                table: "Appointments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsInstant",
                table: "Appointments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Sessions",
                table: "Appointments",
                type: "int",
                nullable: false,
                defaultValue: 1);

            // ------------------------------------------------------------------
            // New table: SessionReports (client "Report a problem")
            // ------------------------------------------------------------------
            migrationBuilder.CreateTable(
                name: "SessionReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AppointmentId = table.Column<int>(type: "int", nullable: false),
                    ReporterId = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AdminNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SessionReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SessionReports_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SessionReports_Users_ReporterId",
                        column: x => x.ReporterId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SessionReports_AppointmentId",
                table: "SessionReports",
                column: "AppointmentId");

            migrationBuilder.CreateIndex(
                name: "IX_SessionReports_ReporterId",
                table: "SessionReports",
                column: "ReporterId");

            // ------------------------------------------------------------------
            // Backfill existing data
            // ------------------------------------------------------------------

            // Consultant rows get the defaults (Admin / Client rows keep NULL, as TPH expects).
            // Consultants who were already approved with a photo count as photo-verified;
            // everyone else waits for the admin to check their photo.
            migrationBuilder.Sql(@"
UPDATE [Users]
SET [AcceptingInstant] = COALESCE([AcceptingInstant], CAST(0 AS bit)),
    [BufferMinutes]    = COALESCE([BufferMinutes], 0),
    [FlaggedForReview] = COALESCE([FlaggedForReview], CAST(0 AS bit)),
    [NoShowStrikes]    = COALESCE([NoShowStrikes], 0),
    [PhotoStatus]      = COALESCE([PhotoStatus], CASE WHEN [IsApproved] = 1 AND [PhotoURL] IS NOT NULL THEN 1 ELSE 0 END)
WHERE [Discriminator] = N'Consultant';");

            // Years of experience must now be at least 1
            migrationBuilder.Sql(@"
UPDATE [Users]
SET [YearsExperience] = 1
WHERE [Discriminator] = N'Consultant' AND ([YearsExperience] IS NULL OR [YearsExperience] < 1);");

            // Normal (non-instant) services must be at least 60 minutes.
            // Existing appointments keep their own StartTime / EndTime, so they are not affected.
            migrationBuilder.Sql(@"
UPDATE [Services]
SET [DurationMinutes] = 60
WHERE [DurationMinutes] < 60 AND [AllowInstant] = 0;");

            // Calendar SEQUENCE used to be the reschedule count: continue from there
            migrationBuilder.Sql(@"
UPDATE [Appointments]
SET [CalendarSequence] = [RescheduleCount];");

            // "Others" specialty (consultants type their own specialty when they choose it)
            migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT 1 FROM [Categories] WHERE [Name] = N'Others')
    INSERT INTO [Categories] ([Name], [Description], [Icon], [IsActive])
    VALUES (N'Others', N'Specialties not listed above (typed by the consultant)', N'bi-three-dots', 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SessionReports");

            migrationBuilder.DropColumn(name: "AcceptingInstant", table: "Users");
            migrationBuilder.DropColumn(name: "BufferMinutes", table: "Users");
            migrationBuilder.DropColumn(name: "CustomSpecialty", table: "Users");
            migrationBuilder.DropColumn(name: "FlaggedForReview", table: "Users");
            migrationBuilder.DropColumn(name: "NoShowStrikes", table: "Users");
            migrationBuilder.DropColumn(name: "PhotoRejectReason", table: "Users");
            migrationBuilder.DropColumn(name: "PhotoStatus", table: "Users");

            migrationBuilder.DropColumn(name: "AllowInstant", table: "Services");

            migrationBuilder.DropColumn(name: "EndTime", table: "TimeOffs");
            migrationBuilder.DropColumn(name: "StartTime", table: "TimeOffs");

            migrationBuilder.DropColumn(name: "CalendarSequence", table: "Appointments");
            migrationBuilder.DropColumn(name: "ClientJoinedAt", table: "Appointments");
            migrationBuilder.DropColumn(name: "ConsultantJoinedAt", table: "Appointments");
            migrationBuilder.DropColumn(name: "IsInstant", table: "Appointments");
            migrationBuilder.DropColumn(name: "Sessions", table: "Appointments");

            // Services lengthened to 60 minutes and the "Others" category are kept (data, not schema).
        }
    }
}
