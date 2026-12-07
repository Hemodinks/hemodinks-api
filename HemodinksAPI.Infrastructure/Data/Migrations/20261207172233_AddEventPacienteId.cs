using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEventPacienteId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PacienteId",
                table: "Events",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_ClinicaId_PacienteId",
                table: "Events",
                columns: new[] { "ClinicaId", "PacienteId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Events_Pacientes_ClinicaId_PacienteId",
                table: "Events",
                columns: new[] { "ClinicaId", "PacienteId" },
                principalTable: "Pacientes",
                principalColumns: new[] { "ClinicaId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Events_Pacientes_ClinicaId_PacienteId",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_ClinicaId_PacienteId",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PacienteId",
                table: "Events");
        }
    }
}
