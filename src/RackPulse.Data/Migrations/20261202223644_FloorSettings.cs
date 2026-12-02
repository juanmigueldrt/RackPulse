using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RackPulse.Data.Migrations
{
    /// <inheritdoc />
    public partial class FloorSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "Floors",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Floors",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PlanContrast",
                table: "Floors",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PlanOpacity",
                table: "Floors",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Code",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "PlanContrast",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "PlanOpacity",
                table: "Floors");
        }
    }
}
