using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace HemodinksAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMotivosGlosa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MotivoGlosa",
                table: "FaturamentosMedicos",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MotivoGlosaId",
                table: "FaturamentosMedicos",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MotivosGlosa",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ClinicaId = table.Column<int>(type: "int", nullable: false),
                    Descricao = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MotivosGlosa", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MotivosGlosa_Clinicas_ClinicaId",
                        column: x => x.ClinicaId,
                        principalTable: "Clinicas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "MotivosGlosa",
                columns: new[] { "Id", "ClinicaId", "Descricao" },
                values: new object[,]
                {
                    { 1, 1, "Ausência de autorização ou guia" },
                    { 2, 1, "Código TUSS/CBHPM divergente" },
                    { 3, 1, "Documentação incompleta" },
                    { 4, 1, "Prazo de envio expirado" },
                    { 5, 1, "Procedimento não coberto" },
                    { 6, 1, "Valor acima do contratado" },
                    { 7, 1, "Cobrança em duplicidade" },
                    { 8, 1, "Dados do beneficiário incorretos" },
                    { 9, 1, "Outro" }
                });

            // #517: clínicas já existentes recebem a mesma lista inicial da clínica padrão (as novas copiam na criação).
            migrationBuilder.Sql(@"
INSERT INTO MotivosGlosa (ClinicaId, Descricao)
SELECT c.Id, m.Descricao
FROM Clinicas c
CROSS JOIN MotivosGlosa m
WHERE m.ClinicaId = 1 AND c.Id <> 1
  AND NOT EXISTS (SELECT 1 FROM MotivosGlosa x WHERE x.ClinicaId = c.Id AND x.Descricao = m.Descricao);");

            migrationBuilder.CreateIndex(
                name: "IX_FaturamentosMedicos_MotivoGlosaId",
                table: "FaturamentosMedicos",
                column: "MotivoGlosaId");

            migrationBuilder.CreateIndex(
                name: "IX_MotivosGlosa_ClinicaId_Descricao",
                table: "MotivosGlosa",
                columns: new[] { "ClinicaId", "Descricao" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_FaturamentosMedicos_MotivosGlosa_MotivoGlosaId",
                table: "FaturamentosMedicos",
                column: "MotivoGlosaId",
                principalTable: "MotivosGlosa",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FaturamentosMedicos_MotivosGlosa_MotivoGlosaId",
                table: "FaturamentosMedicos");

            migrationBuilder.DropTable(
                name: "MotivosGlosa");

            migrationBuilder.DropIndex(
                name: "IX_FaturamentosMedicos_MotivoGlosaId",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "MotivoGlosa",
                table: "FaturamentosMedicos");

            migrationBuilder.DropColumn(
                name: "MotivoGlosaId",
                table: "FaturamentosMedicos");
        }
    }
}
