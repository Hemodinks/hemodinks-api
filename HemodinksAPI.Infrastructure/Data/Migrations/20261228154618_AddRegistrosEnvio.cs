using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRegistrosEnvio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RegistrosEnvio",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ClinicaId = table.Column<int>(type: "int", nullable: false),
                    Canal = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Tipo = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RemetenteUsuarioId = table.Column<int>(type: "int", nullable: true),
                    RemetenteNome = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DestinatarioUsuarioId = table.Column<int>(type: "int", nullable: true),
                    DestinatarioNome = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DestinatarioEmail = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    CriadoEmUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EnviadoEmUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegistrosEnvio", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegistrosEnvio_Clinicas_ClinicaId",
                        column: x => x.ClinicaId,
                        principalTable: "Clinicas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RegistrosEnvio_ClinicaId_Canal_Status_CriadoEmUtc",
                table: "RegistrosEnvio",
                columns: new[] { "ClinicaId", "Canal", "Status", "CriadoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RegistrosEnvio_ClinicaId_CriadoEmUtc",
                table: "RegistrosEnvio",
                columns: new[] { "ClinicaId", "CriadoEmUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RegistrosEnvio");
        }
    }
}
