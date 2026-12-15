using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #543: as duas projecoes com a lista de procedimentos precisam traduzir no SQL Server.
[Collection(SqlServerTestCollection.Name)]
public sealed class ExtratoMedicoSqlServerTests
{
    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task ExtratoMedico_TranslatesOnSqlServer_AndIsolatesClinics()
    {
        SqlServerTestConnection.RequireConfigured();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create($"HemodinksExtrato_{Guid.NewGuid():N}")).Options;
        try
        {
            var seed = await ExtratoMedicoQueryTests.SeedAsync(options);

            ExtratoMedicoQueryTests.AssertManualCheck(
                await ExtratoMedicoQueryTests.QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, medico: seed.Medico));
            ExtratoMedicoQueryTests.AssertManualCheck(
                await ExtratoMedicoQueryTests.QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, 999, seed.Medico, seed.Equipe));
            await ExtratoMedicoQueryTests.AssertIsolatedAsync(options, seed);
        }
        finally
        {
            await using var cleanup = new PlatformDbContext(options, TestCpfProtection.Instance);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
