using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RackPulse.Data.Migrations
{
    /// <summary>
    /// P3 (ORC-222 a ORC-229): migración incremental sobre P1SchemaUpdate (InitialCreate y P1SchemaUpdate intactas).
    /// <list type="bullet">
    /// <item>ORC-229: tabla <c>Organizations</c> + semilla «Acme Industrial S.L.»; <c>Sites.OrganizationId</c> obligatoria
    /// (FK RESTRICT, por defecto la semilla); <c>Racks/Projects.OrganizationId</c> opcionales indexadas sin FK;
    /// <c>AppSettings.ActiveOrganizationId</c>.</item>
    /// <item>ORC-228: <c>ResponsiblePerson</c> TEXT(128) NULL en Sites, Floors, Rooms y Devices.</item>
    /// <item>ORC-225: tabla <c>UserInvitations</c> (token único, FK SET NULL a Organizations/Users).</item>
    /// <item>ORC-224: tabla <c>NamingSchemeRules</c> (única por organización + categoría).</item>
    /// <item>ORC-222: <c>Users.PreferredLanguage</c> TEXT(16) NULL.</item>
    /// </list>
    /// Los ajustes de datos idempotentes (organización por defecto, backfill y reglas de nombres por defecto) los hace
    /// <c>P3DataUpgrade</c> tras migrar.
    /// </summary>
    public partial class P3SchemaUpdate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1) Organizaciones y fila semilla «Acme Industrial S.L.» ANTES de añadir Sites.OrganizationId: el valor por
            //    defecto de la columna apunta a esa fila, así la FK es válida en todas las filas existentes.
            migrationBuilder.CreateTable(
                name: "Organizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Slug = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Organizations", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Organizations",
                columns: new[] { "Id", "CreatedAtUtc", "Description", "IsDefault", "Name", "Slug", "UpdatedAtUtc" },
                values: new object[] { new Guid("a7c3e100-0d1f-4a2b-8c3d-000000000001"), 1309319036928000000L, null, true, "Acme Industrial S.L.", "acme-industrial", 1309319036928000000L });

            // 2) Columnas nuevas: todas nullable o con valor por defecto seguro (ALTER TABLE ADD COLUMN). La FK de
            //    Sites.OrganizationId (al final) obliga a EF a reconstruir solo la tabla Sites (copia íntegra de filas).
            migrationBuilder.AddColumn<string>(
                name: "PreferredLanguage",
                table: "Users",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "Sites",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("a7c3e100-0d1f-4a2b-8c3d-000000000001"));

            migrationBuilder.AddColumn<string>(
                name: "ResponsiblePerson",
                table: "Sites",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponsiblePerson",
                table: "Rooms",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "Racks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "Projects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponsiblePerson",
                table: "Floors",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponsiblePerson",
                table: "Devices",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ActiveOrganizationId",
                table: "AppSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NamingSchemeRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Category = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Prefix = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Separator = table.Column<string>(type: "TEXT", maxLength: 4, nullable: false),
                    ZeroPadding = table.Column<int>(type: "INTEGER", nullable: false),
                    StartIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    Pattern = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NamingSchemeRules", x => x.Id);
                    table.CheckConstraint("CK_NamingSchemeRules_StartIndex", "\"StartIndex\" >= 0");
                    table.CheckConstraint("CK_NamingSchemeRules_ZeroPadding", "\"ZeroPadding\" >= 0 AND \"ZeroPadding\" <= 6");
                    table.ForeignKey(
                        name: "FK_NamingSchemeRules_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserInvitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Role = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Token = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    InvitedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    InvitedByEmail = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    CreatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    AcceptedAtUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedAtUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    ResentCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSentAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    AcceptedUserId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserInvitations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserInvitations_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_UserInvitations_Users_InvitedByUserId",
                        column: x => x.InvitedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Sites_OrganizationId",
                table: "Sites",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Racks_OrganizationId",
                table: "Racks",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_OrganizationId",
                table: "Projects",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_NamingSchemeRules_OrganizationId_Category",
                table: "NamingSchemeRules",
                columns: new[] { "OrganizationId", "Category" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_Default",
                table: "Organizations",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_Name",
                table: "Organizations",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_Slug",
                table: "Organizations",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserInvitations_Email",
                table: "UserInvitations",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_UserInvitations_InvitedByUserId",
                table: "UserInvitations",
                column: "InvitedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserInvitations_OrganizationId",
                table: "UserInvitations",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_UserInvitations_Token",
                table: "UserInvitations",
                column: "Token",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Sites_Organizations_OrganizationId",
                table: "Sites",
                column: "OrganizationId",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Sites_Organizations_OrganizationId",
                table: "Sites");

            migrationBuilder.DropTable(
                name: "NamingSchemeRules");

            migrationBuilder.DropTable(
                name: "UserInvitations");

            migrationBuilder.DropTable(
                name: "Organizations");

            migrationBuilder.DropIndex(
                name: "IX_Sites_OrganizationId",
                table: "Sites");

            migrationBuilder.DropIndex(
                name: "IX_Racks_OrganizationId",
                table: "Racks");

            migrationBuilder.DropIndex(
                name: "IX_Projects_OrganizationId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "PreferredLanguage",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "Sites");

            migrationBuilder.DropColumn(
                name: "ResponsiblePerson",
                table: "Sites");

            migrationBuilder.DropColumn(
                name: "ResponsiblePerson",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "ResponsiblePerson",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "ResponsiblePerson",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "ActiveOrganizationId",
                table: "AppSettings");
        }
    }
}
