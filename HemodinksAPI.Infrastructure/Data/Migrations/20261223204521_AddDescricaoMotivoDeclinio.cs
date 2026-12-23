using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDescricaoMotivoDeclinio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DescricaoMotivoDeclinio",
                table: "Pacientes",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pacientes_DescricaoMotivoDeclinio",
                table: "Pacientes",
                sql: "[DescricaoMotivoDeclinio] IS NULL OR ([MotivoDeclinio] IS NOT NULL AND [MotivoDeclinio] = N'Outro')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Pacientes_DescricaoMotivoDeclinio",
                table: "Pacientes");

            migrationBuilder.DropColumn(
                name: "DescricaoMotivoDeclinio",
                table: "Pacientes");
        }
    }
}
