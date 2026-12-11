using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMensagensWhatsapp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MensagemWhatsappLembreteConsulta",
                table: "ConfiguracoesSistema",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MensagemWhatsappPosOperatorio",
                table: "ConfiguracoesSistema",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MensagemWhatsappPreOperatorio",
                table: "ConfiguracoesSistema",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "ConfiguracoesSistema",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "MensagemWhatsappLembreteConsulta", "MensagemWhatsappPosOperatorio", "MensagemWhatsappPreOperatorio" },
                values: new object[] { null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MensagemWhatsappLembreteConsulta",
                table: "ConfiguracoesSistema");

            migrationBuilder.DropColumn(
                name: "MensagemWhatsappPosOperatorio",
                table: "ConfiguracoesSistema");

            migrationBuilder.DropColumn(
                name: "MensagemWhatsappPreOperatorio",
                table: "ConfiguracoesSistema");
        }
    }
}
