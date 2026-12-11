using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailContatoPaciente : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EmailContato",
                table: "Pacientes",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            // Pacientes que já tinham e-mail real no usuário passam a tê-lo como contato; o técnico fica de fora.
            // EXEC adia a compilação: no script idempotente a coluna nova ainda não existe quando o lote é compilado.
            migrationBuilder.Sql(
                "EXEC(N'UPDATE p SET p.EmailContato = u.Email FROM Pacientes AS p " +
                "INNER JOIN Users AS u ON u.Id = p.UserId " +
                "WHERE u.Email IS NOT NULL AND u.Email NOT LIKE N''%@hemodinks.local'' AND LEN(u.Email) <= 255;');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EmailContato",
                table: "Pacientes");
        }
    }
}
