using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddValorCombinado : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "PercentualDemaisProcedimentos",
                table: "Convenios",
                type: "decimal(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ModeloValorCombinado",
                table: "ConfiguracoesSistema",
                type: "int",
                nullable: false,
                // #541: clinicas existentes comecam com o percentual por convenio.
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PercentualDemaisProcedimentos",
                table: "Convenios");

            migrationBuilder.DropColumn(
                name: "ModeloValorCombinado",
                table: "ConfiguracoesSistema");
        }
    }
}
