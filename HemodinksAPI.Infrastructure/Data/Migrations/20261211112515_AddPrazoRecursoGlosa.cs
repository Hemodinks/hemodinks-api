using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPrazoRecursoGlosa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "DataEnvioRecursoGlosa",
                table: "FaturamentosMedicos",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DataGlosa",
                table: "FaturamentosMedicos",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PrazoRecursoGlosa",
                table: "FaturamentosMedicos",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PrazoRecursoGlosaDias",
                table: "Convenios",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FaturamentosMedicos_ClinicaId_PrazoRecursoGlosa",
                table: "FaturamentosMedicos",
                columns: new[] { "ClinicaId", "PrazoRecursoGlosa" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FaturamentosMedicos_ClinicaId_PrazoRecursoGlosa",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "DataEnvioRecursoGlosa",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "DataGlosa",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "PrazoRecursoGlosa",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "PrazoRecursoGlosaDias",
                table: "Convenios");
        }
    }
}
