using System.Text;
using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Features.Pacientes.Importacao;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// #544: a busca de CPF em lote precisa traduzir e o lote inteiro (usuario, identidade, vinculo, paciente e
// faturamento) precisa entrar num unico SaveChanges no SQL Server, com as chaves geradas pelo banco.
[Collection(SqlServerTestCollection.Name)]
public sealed class PacienteImportacaoSqlServerTests
{
    private const string Cpf = "52998224725";

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task Import_SavesTheWholeBatchOnSqlServer_DetectsDuplicates_AndIsolatesClinics()
    {
        SqlServerTestConnection.RequireConfigured();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(SqlServerTestConnection.Create($"HemodinksImportacao_{Guid.NewGuid():N}")).Options;
        try
        {
            int clinicaB;
            await using (var platform = new PlatformDbContext(options, TestCpfProtection.Instance))
            {
                await platform.Database.EnsureCreatedAsync();
                var clinica = new Clinica { Nome = "Clinica B", Slug = "importacao-b", Ativa = true };
                platform.Clinicas.Add(clinica);
                platform.Convenios.Add(new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = "Unimed Lote" });
                await platform.SaveChangesAsync();
                clinicaB = clinica.Id;
            }
            var csv = $"nome;cpf;convenio\nAna;{Cpf};Unimed Lote\n"
                + string.Concat(Enumerable.Range(1, 50).Select(i => $"Lote {i};;Unimed Lote\n"));

            Assert.Equal((51, 0), await ImportAsync(options, Clinica.DefaultId, csv));
            Assert.Equal((0, 51), await ImportAsync(options, Clinica.DefaultId, csv));
            // Outra clinica: mesmo CPF entra sem duplicidade; o convenio da primeira nao existe aqui.
            Assert.Equal((1, 1), await ImportAsync(options, clinicaB, $"nome;cpf;convenio\nAna;{Cpf};\nLia;;Unimed Lote\n"));

            await using var check = new PlatformDbContext(options, TestCpfProtection.Instance);
            Assert.Equal(51, await check.FaturamentosMedicos.CountAsync(item => item.ClinicaId == Clinica.DefaultId && item.Paciente.ConvenioId != null));
            Assert.Equal(2, await check.UsuariosClinicas.Where(item => item.User.Nome == "Ana").Select(item => item.UsuarioGlobalId).Distinct().CountAsync());
        }
        finally
        {
            await using var cleanup = new PlatformDbContext(options, TestCpfProtection.Instance);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<(int Importados, int Recusados)> ImportAsync(DbContextOptions<AppDbContext> options, int clinicaId, string csv)
    {
        var clinica = new ClinicaContext();
        clinica.SetCurrent(clinicaId, clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : "importacao-b");
        await using var context = new AppDbContext(options, clinica, TestCpfProtection.Instance);
        var handler = new ImportarPacientesCommandHandler(context, clinica, new PasswordHasher(), TestPasswordPolicy.Instance,
            new ClinicAuditRecorder(context), TimeProvider.System, NullLogger<ImportarPacientesCommandHandler>.Instance);
        var result = await handler.Handle(
            new ImportarPacientesCommand(Encoding.UTF8.GetBytes(csv), true, 1, Perfil.AdministradorId), CancellationToken.None);
        return (result.Importados, result.Resumo.Duplicadas + result.Resumo.Invalidas);
    }
}
