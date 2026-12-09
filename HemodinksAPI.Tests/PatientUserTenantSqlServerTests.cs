using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Data.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace HemodinksAPI.Tests;

[Collection(SqlServerTestCollection.Name)]
public sealed class PatientUserTenantSqlServerTests
{
    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_RejectsCrossClinicPatientAndUserRelationships()
    {
        SqlServerTestConnection.RequireConfigured();

        // The test owns only this newly generated database; never use application configuration.
        var databaseName = $"HemodinksTenantTest_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create(databaseName))
            .Options;
        await using var context = new PlatformDbContext(options);
        try
        {
            await context.Database.EnsureCreatedAsync();
            var otherClinic = new Clinica { Nome = "Outra", Slug = "outra" };
            context.Clinicas.Add(otherClinic);
            await context.SaveChangesAsync();
            var first = CreatePatient(1);
            var second = CreatePatient(otherClinic.Id);
            var otherUser = new User
            {
                ClinicaId = otherClinic.Id, Nome = "Outro usuario", Email = "other@example.com",
                Telefone = "+5511999999999", Senha = "test-hash", PerfilId = Perfil.MedicosId
            };
            context.Users.Add(otherUser);
            context.Pacientes.AddRange(first, second);
            await context.SaveChangesAsync();
            var userFile = new UserArquivo
            {
                UserId = first.UserId, ClinicaId = 1, NomeOriginal = "test.txt",
                ContentType = "text/plain", Url = "/test.txt"
            };
            var patientFile = new PacienteArquivo
            {
                PacienteId = first.Id, ClinicaId = 1, NomeOriginal = "test.txt",
                ContentType = "text/plain", Url = "/test.txt"
            };
            context.UserArquivos.Add(userFile);
            context.PacienteArquivos.Add(patientFile);
            await context.SaveChangesAsync();

            var migration = new Schema_EnforcePatientUserClinicRelationships();
            // EnsureCreated uses today's schema. Undo later dependants before the historical
            // migration removes the composite Users key, then restore them after its Up.
            var creatorMigration = new AddEventAuthenticatedCreator();
            var emailMigration = new AddEventEmailDeliveries();
            var mfaMigration = new Schema_Mfa();
            // #461: FK composta Events -> Pacientes(ClinicaId, Id) depende da chave alternativa de Pacientes.
            var eventPatientMigration = new AddEventPacienteId();
            // #460: FK composta InscricoesPush -> Users(ClinicaId, Id).
            var pushMigration = new AddInscricoesPush();
            await ExecuteOperations(context, pushMigration.DownOperations);
            await ExecuteOperations(context, eventPatientMigration.DownOperations);
            await ExecuteOperations(context, mfaMigration.DownOperations);
            await ExecuteOperations(context, creatorMigration.DownOperations);
            await ExecuteOperations(context, emailMigration.DownOperations);
            await ExecuteOperations(context, migration.DownOperations);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoUserId = {second.UserId} WHERE Id = {first.Id}");
            await AssertAuditFindsInvalidPatient(context, first.Id, second.UserId);
            await using (var transaction = await context.Database.BeginTransactionAsync())
            {
                var error = await Assert.ThrowsAsync<SqlException>(() => ExecuteOperations(context, migration.UpOperations));
                Assert.Equal(547, error.Number);
                await transaction.RollbackAsync();
            }
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoUserId = NULL WHERE Id = {first.Id}");
            await ExecuteOperations(context, migration.UpOperations);
            await ExecuteOperations(context, emailMigration.UpOperations);
            await ExecuteOperations(context, creatorMigration.UpOperations);
            await ExecuteOperations(context, mfaMigration.UpOperations);
            await ExecuteOperations(context, eventPatientMigration.UpOperations);
            await ExecuteOperations(context, pushMigration.UpOperations);

            // Raw SQL bypasses SaveChanges validation and exercises actual database constraints.
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET UserId = {otherUser.Id} WHERE Id = {first.Id}"));
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoUserId = {second.UserId} WHERE Id = {first.Id}"));
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoAuxiliar1UserId = {second.UserId} WHERE Id = {first.Id}"));
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoAuxiliar2UserId = {second.UserId} WHERE Id = {first.Id}"));
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE UserArquivos SET UserId = {second.UserId} WHERE Id = {userFile.Id}"));
            await AssertForeignKeyViolation(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE PacienteArquivos SET PacienteId = {second.Id} WHERE Id = {patientFile.Id}"));

            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Pacientes SET MedicoUserId = {first.UserId} WHERE Id = {first.Id}");
            context.ChangeTracker.Clear();
            Assert.Equal(new DateTime(2030, 12, 1), (await context.Pacientes.SingleAsync(item => item.Id == first.Id)).DataAtendimento);
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }

    private static async Task AssertForeignKeyViolation(Func<Task<int>> operation)
    {
        var error = await Assert.ThrowsAsync<SqlException>(operation);
        Assert.Equal(547, error.Number);
    }

    private static async Task AssertAuditFindsInvalidPatient(AppDbContext context, int patientId, int doctorId)
    {
        // Execute the actual operational script against the schema preceding the migration.
        // This also compiles every UNION branch, including tables with composite primary keys.
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "scripts", "audit-patient-user-clinic-relationships.sql"));
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            var found = false;
            while (await reader.ReadAsync())
            {
                if (reader.GetString(0) == "Pacientes" && reader.GetString(1) == "MedicoUserId"
                    && Convert.ToInt64(reader.GetValue(2)) == patientId
                    && Convert.ToInt64(reader.GetValue(4)) == doctorId)
                    found = true;
            }
            Assert.True(found, "The audit must report the cross-clinic patient/doctor relationship.");
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    private static async Task ExecuteOperations(AppDbContext context, IReadOnlyList<MigrationOperation> operations)
    {
        var generator = context.GetService<IMigrationsSqlGenerator>();
        foreach (var command in generator.Generate(operations, context.Model))
        {
            await context.Database.ExecuteSqlRawAsync(command.CommandText);
        }
    }

    private static Paciente CreatePatient(int clinicId) => new()
    {
        ClinicaId = clinicId, NomePaciente = $"Paciente {clinicId}", DataAtendimento = new DateTime(2030, 12, 1),
        User = new User
        {
            ClinicaId = clinicId, Nome = $"Paciente {clinicId}", Email = $"patient{clinicId}@example.com",
            Telefone = "+5511999999999", Senha = "test-hash", PerfilId = Perfil.PacientesId
        }
    };
}
