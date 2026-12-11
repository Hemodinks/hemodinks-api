using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPendenciasCirurgia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PendenciasCirurgiaDias",
                table: "ConfiguracoesSistema",
                type: "int",
                nullable: false,
                // #519: clinicas existentes comecam com a janela padrao de 7 dias.
                defaultValue: 7);

            migrationBuilder.AddColumn<bool>(
                name: "PendenciasCirurgiaExigirDocumento",
                table: "ConfiguracoesSistema",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "PendenciasCirurgiaExigirOpme",
                table: "ConfiguracoesSistema",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.UpdateData(
                table: "ConfiguracoesSistema",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PendenciasCirurgiaDias", "PendenciasCirurgiaExigirDocumento", "PendenciasCirurgiaExigirOpme" },
                values: new object[] { 7, false, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PendenciasCirurgiaDias",
                table: "ConfiguracoesSistema");

            migrationBuilder.DropColumn(
                name: "PendenciasCirurgiaExigirDocumento",
                table: "ConfiguracoesSistema");

            migrationBuilder.DropColumn(
                name: "PendenciasCirurgiaExigirOpme",
                table: "ConfiguracoesSistema");
        }
    }
}
