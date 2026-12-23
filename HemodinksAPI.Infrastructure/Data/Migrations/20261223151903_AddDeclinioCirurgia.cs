using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDeclinioCirurgia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DataDeclinio",
                table: "Pacientes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MotivoDeclinio",
                table: "Pacientes",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Pacientes_ClinicaId_DataDeclinio",
                table: "Pacientes",
                columns: new[] { "ClinicaId", "DataDeclinio" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pacientes_Declinio",
                table: "Pacientes",
                sql: "([DataDeclinio] IS NULL AND [MotivoDeclinio] IS NULL) OR ([DataDeclinio] IS NOT NULL AND [MotivoDeclinio] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pacientes_MotivoDeclinio",
                table: "Pacientes",
                sql: "[MotivoDeclinio] IS NULL OR [MotivoDeclinio] IN (N'DesistenciaPaciente', N'SemAutorizacaoConvenio', N'Obito', N'Outro')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Pacientes_ClinicaId_DataDeclinio",
                table: "Pacientes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Pacientes_Declinio",
                table: "Pacientes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Pacientes_MotivoDeclinio",
                table: "Pacientes");

            migrationBuilder.DropColumn(
                name: "DataDeclinio",
                table: "Pacientes");

            migrationBuilder.DropColumn(
                name: "MotivoDeclinio",
                table: "Pacientes");
        }
    }
}
