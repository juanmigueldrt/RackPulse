using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RackPulse.Data.Migrations
{
    /// <inheritdoc />
    public partial class Orc258SnmpTopology : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ManagementIp",
                table: "Devices",
                type: "TEXT",
                maxLength: 45,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SnmpProfileId",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SnmpProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeoutMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Retries = table.Column<int>(type: "INTEGER", nullable: false),
                    CommunityProtected = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SnmpProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SnmpProfiles_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Devices_SnmpProfileId",
                table: "Devices",
                column: "SnmpProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_SnmpProfiles_OrganizationId_Name",
                table: "SnmpProfiles",
                columns: new[] { "OrganizationId", "Name" });

            migrationBuilder.AddForeignKey(
                name: "FK_Devices_SnmpProfiles_SnmpProfileId",
                table: "Devices",
                column: "SnmpProfileId",
                principalTable: "SnmpProfiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Devices_SnmpProfiles_SnmpProfileId",
                table: "Devices");

            migrationBuilder.DropTable(
                name: "SnmpProfiles");

            migrationBuilder.DropIndex(
                name: "IX_Devices_SnmpProfileId",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "ManagementIp",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "SnmpProfileId",
                table: "Devices");
        }
    }
}
