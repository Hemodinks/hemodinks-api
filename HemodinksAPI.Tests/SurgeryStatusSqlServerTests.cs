using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Data.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace HemodinksAPI.Tests;

[Collection(SqlServerTestCollection.Name)]
public sealed class SurgeryStatusSqlServerTests
{
    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SurgeryStatus_MigrationBackfillsFromConsolidationDateAndAllowsOldWriters()
    {
        SqlServerTestConnection.RequireConfigured();
        var name = $"HemodinksSurgeryStatusTest_{Guid.NewGuid():N}";
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create(name)).Options);
        try
        {
            await db.Database.EnsureCreatedAsync();
            var consolidated = NewPatient("consolidated", new DateTime(2026, 10, 1));
            var pending = NewPatient("pending", null);
            db.Pacientes.AddRange(consolidated, pending);
            await db.SaveChangesAsync();
            var baselineData = await ExistingData(db);
            var baselineSchema = await Schema(db);
            var migration = new Schema_AddSurgeryConsolidationStatus();

            // Rollback removes only the derived column; the consolidation date is preserved.
            await ExecuteOperations(db, migration.DownOperations);
            Assert.Equal(baselineData, await ExistingData(db));
            Assert.DoesNotContain(await Schema(db), item => item.Contains("StatusCirurgia", StringComparison.Ordinal));

            await ExecuteOperations(db, migration.UpOperations);
            Assert.Equal(baselineData, await ExistingData(db));
            Assert.Equal(baselineSchema, await Schema(db));
            var statuses = await db.Pacientes.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.StatusCirurgia);
            Assert.Equal(StatusCirurgia.Consolidada, statuses[consolidated.Id]);
            Assert.Equal(StatusCirurgia.NaoConsolidada, statuses[pending.Id]);

            // An old application does not know the new column and must still be able to insert.
            var oldWriter = NewPatient("old-writer", null).User;
            db.Users.Add(oldWriter);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Pacientes (ClinicaId, UserId, NomePaciente) VALUES ({Clinica.DefaultId}, {oldWriter.Id}, {"Synthetic old writer"});
                """);
            Assert.Equal(StatusCirurgia.NaoConsolidada,
                (await db.Pacientes.AsNoTracking().SingleAsync(p => p.UserId == oldWriter.Id)).StatusCirurgia);

            var invalid = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET StatusCirurgia = {"Invalido"} WHERE Id = {pending.Id}"));
            Assert.Equal(547, invalid.Number);
            Assert.Contains("CK_Pacientes_StatusCirurgia", invalid.Message);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task Declinio_ColunaSegueNaoConsolidada_ProjecaoEFiltroNoSql_RestricoesRecusamInvalido()
    {
        SqlServerTestConnection.RequireConfigured();
        var name = $"HemodinksDeclinioTest_{Guid.NewGuid():N}";
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create(name)).Options);
        try
        {
            await db.Database.EnsureCreatedAsync();
            var consolidated = NewPatient("decl-consolidated", new DateTime(2026, 10, 1));
            var pending = NewPatient("decl-pending", null);
            var declined = NewPatient("decl-declined", null);
            declined.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.SemAutorizacaoConvenio);
            db.Pacientes.AddRange(consolidated, pending, declined);
            await db.SaveChangesAsync();

            // A API anterior lê só a coluna: a declinada continua "NaoConsolidada" (valor que ela conhece).
            Assert.Equal("NaoConsolidada", Assert.Single(await db.Database.SqlQuery<string>(
                $"SELECT StatusCirurgia AS Value FROM Pacientes WHERE Id = {declined.Id}").ToListAsync()));

            // A projeção (mesma expressão do DTO) e o filtro traduzem para SQL.
            var shown = await db.Pacientes.AsNoTracking()
                .Select(p => new
                {
                    p.Id,
                    Status = p.StatusCirurgia == StatusCirurgia.NaoConsolidada && p.DataDeclinio != null
                        ? StatusCirurgia.Declinada
                        : p.StatusCirurgia
                })
                .ToDictionaryAsync(p => p.Id, p => p.Status);
            Assert.Equal(StatusCirurgia.Consolidada, shown[consolidated.Id]);
            Assert.Equal(StatusCirurgia.NaoConsolidada, shown[pending.Id]);
            Assert.Equal(StatusCirurgia.Declinada, shown[declined.Id]);
            Assert.Equal([declined.Id], await HemodinksAPI.Application.Features.Pacientes.Queries.PacienteFilters
                .ApplyStatusCirurgia(db.Pacientes.AsNoTracking(), StatusCirurgia.Declinada).Select(p => p.Id).ToListAsync());
            Assert.Equal([pending.Id], await HemodinksAPI.Application.Features.Pacientes.Queries.PacienteFilters
                .ApplyStatusCirurgia(db.Pacientes.AsNoTracking(), StatusCirurgia.NaoConsolidada).Select(p => p.Id).ToListAsync());

            var invalidReason = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MotivoDeclinio = {"Arrependimento"} WHERE Id = {declined.Id}"));
            Assert.Equal(547, invalidReason.Number);
            Assert.Contains("CK_Pacientes_MotivoDeclinio", invalidReason.Message);
            var dateWithoutReason = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET DataDeclinio = {new DateTime(2026, 12, 2)} WHERE Id = {pending.Id}"));
            Assert.Equal(547, dateWithoutReason.Number);
            Assert.Contains("CK_Pacientes_Declinio", dateWithoutReason.Message);
            // Descrição só com o motivo "Outro".
            var descriptionWithoutOther = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET DescricaoMotivoDeclinio = {"Synthetic"} WHERE Id = {declined.Id}"));
            Assert.Equal(547, descriptionWithoutOther.Number);
            Assert.Contains("CK_Pacientes_DescricaoMotivoDeclinio", descriptionWithoutOther.Message);
            // Sem motivo nenhum, a descrição também é recusada (a comparação com NULL não deixa passar).
            var descriptionWithoutReason = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET DescricaoMotivoDeclinio = {"Synthetic"} WHERE Id = {pending.Id}"));
            Assert.Equal(547, descriptionWithoutReason.Number);
            Assert.Contains("CK_Pacientes_DescricaoMotivoDeclinio", descriptionWithoutReason.Message);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MotivoDeclinio = {"Outro"}, DescricaoMotivoDeclinio = {new string('x', 500)} WHERE Id = {declined.Id}");
            var tooLong = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET DescricaoMotivoDeclinio = {new string('x', 501)} WHERE Id = {declined.Id}"));
            Assert.Equal(2628, tooLong.Number);
            var declinedStatus = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET StatusCirurgia = {"Declinada"} WHERE Id = {declined.Id}"));
            Assert.Contains("CK_Pacientes_StatusCirurgia", declinedStatus.Message);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static Paciente NewPatient(string name, DateTime? consolidatedAt) => new()
    {
        NomePaciente = $"Synthetic {name}", DataAtendimento = consolidatedAt,
        User = new User
        {
            Nome = $"Synthetic {name}", Email = $"surgery-status-{name}@example.com", Telefone = "+5511999999999",
            Senha = "test-hash", PerfilId = Perfil.PacientesId
        }
    };

    private static async Task<string> ExistingData(AppDbContext db) => Assert.Single(
        await db.Database.SqlQueryRaw<string>("""
            SELECT (SELECT Id, ClinicaId, UserId, NomePaciente, Data, DataAtendimento, TipoCirurgia, StatusPago
                    FROM Pacientes ORDER BY Id FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]
            """).ToListAsync());

    private static Task<List<string>> Schema(AppDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT CONCAT('COLUMN:', name, ':', TYPE_NAME(user_type_id), ':', max_length, ':', is_nullable) AS [Value]
        FROM sys.columns WHERE object_id = OBJECT_ID('Pacientes')
        UNION ALL SELECT CONCAT('CHECK:', name, ':', definition, ':', is_disabled, ':', is_not_trusted)
        FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('Pacientes')
        UNION ALL SELECT CONCAT('DEFAULT:', COL_NAME(parent_object_id, parent_column_id), ':', definition)
        FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('Pacientes')
        UNION ALL SELECT CONCAT('INDEX:', name, ':', is_disabled)
        FROM sys.indexes WHERE object_id = OBJECT_ID('Pacientes')
        ORDER BY [Value]
        """).ToListAsync();

    private static async Task ExecuteOperations(AppDbContext db, IReadOnlyList<MigrationOperation> operations)
    {
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(operations, db.GetService<IDesignTimeModel>().Model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);
    }
}
