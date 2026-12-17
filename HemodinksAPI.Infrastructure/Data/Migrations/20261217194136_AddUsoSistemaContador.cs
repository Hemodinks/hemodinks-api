using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUsoSistemaContador : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UsoSistemaContadores",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ClinicaId = table.Column<int>(type: "int", nullable: false),
                    Dia = table.Column<DateOnly>(type: "date", nullable: false),
                    Chave = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Total = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsoSistemaContadores", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UsoSistemaContadores_Clinicas_ClinicaId",
                        column: x => x.ClinicaId,
                        principalTable: "Clinicas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UsoSistemaContadores_ClinicaId_Dia_Chave",
                table: "UsoSistemaContadores",
                columns: new[] { "ClinicaId", "Dia", "Chave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UsoSistemaContadores_Dia",
                table: "UsoSistemaContadores",
                column: "Dia");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UsoSistemaContadores");
        }
    }
}
