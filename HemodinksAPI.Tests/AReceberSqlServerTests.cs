using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #516: o agrupamento por convênio e dia da consolidação precisa traduzir no SQL Server (o InMemory aceita qualquer
// expressão). Mesma conferência manual de AReceberQueryTests, mais o isolamento entre clínicas.
[Collection(SqlServerTestCollection.Name)]
public sealed class AReceberSqlServerTests
{
    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task AReceber_TranslatesOnSqlServer_AndIsolatesClinics()
    {
        SqlServerTestConnection.RequireConfigured();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create($"HemodinksAReceber_{Guid.NewGuid():N}")).Options;
        try
        {
            var clinicaB = await AReceberQueryTests.SeedAsync(options, idFixo: false);

            AReceberQueryTests.AssertManualCheck(
                await AReceberQueryTests.QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1));

            var resultB = await AReceberQueryTests.QueryAsync(options, clinicaB, Perfil.AdministradorId, userId: 1);
            Assert.Equal(5555m, resultB.Total.Valor);
            Assert.Equal("Convênio B", Assert.Single(resultB.Convenios).Convenio);
        }
        finally
        {
            await using var cleanup = new PlatformDbContext(options, TestCpfProtection.Instance);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
