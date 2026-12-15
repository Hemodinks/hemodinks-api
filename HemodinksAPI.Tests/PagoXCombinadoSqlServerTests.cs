using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #541: a projecao com a lista de procedimentos e a tabela de precos precisa traduzir no SQL Server.
[Collection(SqlServerTestCollection.Name)]
public sealed class PagoXCombinadoSqlServerTests
{
    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task PagoXCombinado_TranslatesOnSqlServer_AndIsolatesClinics()
    {
        SqlServerTestConnection.RequireConfigured();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create($"HemodinksCombinado_{Guid.NewGuid():N}")).Options;
        try
        {
            var clinicaB = await PagoXCombinadoQueryTests.SeedAsync(options);

            PagoXCombinadoQueryTests.AssertManualCheck(
                await PagoXCombinadoQueryTests.QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId));

            PagoXCombinadoQueryTests.AssertClinicB(await PagoXCombinadoQueryTests.QueryAsync(options, clinicaB, Perfil.AdministradorId));
        }
        finally
        {
            await using var cleanup = new PlatformDbContext(options, TestCpfProtection.Instance);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
