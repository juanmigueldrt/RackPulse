using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RackPulse.Data.Migrations
{
    /// <summary>
    /// P1 (ORC-207 a ORC-212): migración incremental sobre InitialCreate. Solo añade columnas nullable o con valor por
    /// defecto seguro e índices (ALTER TABLE ADD COLUMN, sin reconstruir tablas), así que se aplica sin pérdida sobre
    /// cualquier base SQLite existente. Los ajustes de datos (sala DEFAULT por planta, contraseñas demo y forma de las
    /// salas) los hace <c>P1DataUpgrade</c> tras migrar.
    /// </summary>
    public partial class P1SchemaUpdate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PasswordHash",
                table: "Users",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScopeLevel",
                table: "Users",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Global");

            migrationBuilder.AddColumn<Guid>(
                name: "ScopeResourceId",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "Rooms",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ShapeKind",
                table: "Rooms",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Rectangle");

            migrationBuilder.AddColumn<Guid>(
                name: "RoomId",
                table: "Racks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FloorPlanHeightPx",
                table: "Floors",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FloorPlanImagePath",
                table: "Floors",
                type: "TEXT",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FloorPlanMediaType",
                table: "Floors",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FloorPlanSourceFileName",
                table: "Floors",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FloorPlanWidthPx",
                table: "Floors",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "CommissionDate",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Manufacturer",
                table: "Devices",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PurchaseDate",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SerialNumber",
                table: "Devices",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Rooms_FloorId_Default",
                table: "Rooms",
                column: "FloorId",
                unique: true,
                filter: "\"IsDefault\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Racks_RoomId",
                table: "Racks",
                column: "RoomId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Rooms_FloorId_Default",
                table: "Rooms");

            migrationBuilder.DropIndex(
                name: "IX_Racks_RoomId",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "PasswordHash",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ScopeLevel",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ScopeResourceId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "ShapeKind",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "RoomId",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "FloorPlanHeightPx",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "FloorPlanImagePath",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "FloorPlanMediaType",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "FloorPlanSourceFileName",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "FloorPlanWidthPx",
                table: "Floors");

            migrationBuilder.DropColumn(
                name: "CommissionDate",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "Manufacturer",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "PurchaseDate",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "SerialNumber",
                table: "Devices");
        }
    }
}
