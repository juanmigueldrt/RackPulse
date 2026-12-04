using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RackPulse.Data.Migrations
{
    /// <inheritdoc />
    public partial class Orc257NetworkDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Vendor",
                table: "Endpoints",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DiscoveryScanRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    NetworkId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Target = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    HostsPlanned = table.Column<int>(type: "INTEGER", nullable: false),
                    HostsResponded = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    StartedBy = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscoveryScanRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiscoveryScanRuns_Networks_NetworkId",
                        column: x => x.NetworkId,
                        principalTable: "Networks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DiscoveryScanRuns_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DiscoveryProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ScanRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    NetworkId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Ip = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    Mac = table.Column<string>(type: "TEXT", maxLength: 17, nullable: true),
                    Vendor = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    TargetEndpointId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: true),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ResolvedBy = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscoveryProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiscoveryProposals_DiscoveryScanRuns_ScanRunId",
                        column: x => x.ScanRunId,
                        principalTable: "DiscoveryScanRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DiscoveryProposals_Endpoints_TargetEndpointId",
                        column: x => x.TargetEndpointId,
                        principalTable: "Endpoints",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DiscoveryProposals_Networks_NetworkId",
                        column: x => x.NetworkId,
                        principalTable: "Networks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryProposals_NetworkId",
                table: "DiscoveryProposals",
                column: "NetworkId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryProposals_OrganizationId_Fingerprint",
                table: "DiscoveryProposals",
                columns: new[] { "OrganizationId", "Fingerprint" },
                unique: true,
                filter: "\"Status\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryProposals_OrganizationId_Status",
                table: "DiscoveryProposals",
                columns: new[] { "OrganizationId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryProposals_ScanRunId",
                table: "DiscoveryProposals",
                column: "ScanRunId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryProposals_TargetEndpointId",
                table: "DiscoveryProposals",
                column: "TargetEndpointId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryScanRuns_NetworkId",
                table: "DiscoveryScanRuns",
                column: "NetworkId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoveryScanRuns_OrganizationId_StartedAt",
                table: "DiscoveryScanRuns",
                columns: new[] { "OrganizationId", "StartedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiscoveryProposals");

            migrationBuilder.DropTable(
                name: "DiscoveryScanRuns");

            migrationBuilder.DropColumn(
                name: "Vendor",
                table: "Endpoints");
        }
    }
}
