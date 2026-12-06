using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExpertLink.Migrations
{
    /// <inheritdoc />
    public partial class AddRemindersAndAuditLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Reminder1Sent",
                table: "Appointments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Reminder24Sent",
                table: "Appointments",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Reminder1Sent",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "Reminder24Sent",
                table: "Appointments");
        }
    }
}
