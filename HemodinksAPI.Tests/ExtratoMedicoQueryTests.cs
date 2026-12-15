using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #543: extrato mensal do medico com conferencia manual, limites do mes, escopo por perfil e isolamento entre clinicas.
public sealed class ExtratoMedicoQueryTests
{
    internal sealed record Seed(int ClinicaB, int Medico, int Colega, int MedicoB, int Equipe);

    [Fact]
    public async Task Admin_ValuesMatchManualCheck()
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, medico: seed.Medico));
    }

    internal static void AssertManualCheck(ExtratoMedicoDto result)
    {
        Assert.Equal(("Dr. Extrato", 2026, 8), (result.Medico, result.Ano, result.Mes));
        // Primeiro e ultimo instantes de agosto entram; julho, setembro, inativa, sem data e do colega ficam fora.
        Assert.Equal(["paga", "sem-principal", "sem-valor", "legado", "aberta"], result.Cirurgias.Select(item => item.Paciente));
        Assert.Equal(new ExtratoMedicoResumoDto(5, 4310.5m, 910m, 650m, 2450.5m, 1), result.Resumo);

        ExtratoMedicoCirurgiaDto Item(string nome) => result.Cirurgias.Single(item => item.Paciente == nome);
        Assert.Equal((1000m, (decimal?)900m, 100m, 0m, true), Valores(Item("paga")));
        Assert.Equal((2000m, (decimal?)null, 500m, 1500m, false), Valores(Item("aberta")));
        Assert.Equal((300m, (decimal?)null, 0m, 0m, true), Valores(Item("sem-valor")));
        Assert.Equal((1000.5m, (decimal?)null, 50m, 950.5m, false), Valores(Item("legado")));
        Assert.Equal(("Unimed", "Proc 1, Proc 2"), (Item("paga").Convenio, Item("paga").Procedimento));
        Assert.Equal((GetAReceberQueryHandler.SemConvenio, "Procedimento legado"), (Item("legado").Convenio, Item("legado").Procedimento));

        // Auxiliar com cirurgiao principal: aparece a parte e nao entra nos totais.
        Assert.Equal([("auxiliar", "Dra. Colega"), ("auxiliar-2", "Dra. Colega"), ("auxiliar-legado", "Dr. So Texto")],
            result.ParticipacoesAuxiliar.Select(item => (item.Paciente, item.Cirurgiao)));
    }

    private static (decimal, decimal?, decimal, decimal, bool) Valores(ExtratoMedicoCirurgiaDto item) =>
        (item.Faturado, item.Pago, item.Glosado, item.AReceber, item.StatusPago);

    [Fact]
    public async Task Doctor_SeesOnlyOwnStatement_EvenForGroupColleague()
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, seed.Medico));
        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, seed.Medico, seed.Medico));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, seed.Medico, seed.Colega));
    }

    [Fact]
    public async Task Team_ReachesOnlyMembers_AndPatientReachesNobody()
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, 999, seed.Medico, seed.Equipe));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, 999, seed.Colega, seed.Equipe));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, 999, seed.Medico));
        await using (var context = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            (await context.EquipeMembros.SingleAsync(item => item.EquipeId == seed.Equipe)).Ativo = false;
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, 999, seed.Medico, seed.Equipe));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.PacientesId, 999, seed.Medico));
    }

    // Tenant (AGENTS.md): medico de uma clinica nao existe para a outra.
    [Fact]
    public async Task ClinicB_IsIsolated()
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);

        await AssertIsolatedAsync(options, seed);
    }

    internal static async Task AssertIsolatedAsync(DbContextOptions<AppDbContext> options, Seed seed)
    {
        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            QueryAsync(options, seed.ClinicaB, Perfil.AdministradorId, medico: seed.Medico));
        foreach (var perfil in new[] { Perfil.SuperAdministradorId, Perfil.ControllerId })
            await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
                QueryAsync(options, Clinica.DefaultId, perfil, medico: seed.MedicoB));
        var daB = await QueryAsync(options, seed.ClinicaB, Perfil.AdministradorId, medico: seed.MedicoB);
        Assert.Equal(("da-b", 70m), (Assert.Single(daB.Cirurgias).Paciente, daB.Resumo.AReceber));
    }

    [Theory]
    [InlineData(0, 2026)]
    [InlineData(13, 2026)]
    [InlineData(8, 0)]
    [InlineData(12, 9999)]
    public async Task InvalidPeriod_IsRejected(int mes, int ano)
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, medico: seed.Medico, mes: mes, ano: ano));
    }

    [Fact]
    public async Task MissingDoctor_IsRejected_AndEmptyMonthIsZero()
    {
        var options = NewOptions();
        var seed = await SeedAsync(options);
        await Assert.ThrowsAsync<BusinessRuleException>(() => QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId));

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.ControllerId, medico: seed.Medico));
        var vazio = await QueryAsync(options, Clinica.DefaultId, Perfil.ControllerId, medico: seed.Medico, mes: 1);
        Assert.Equal(new ExtratoMedicoResumoDto(0, 0m, 0m, 0m, 0m, 0), vazio.Resumo);
    }

    internal static async Task<ExtratoMedicoDto> QueryAsync(DbContextOptions<AppDbContext> options, int clinicaId, int perfilId,
        int userId = 1, int? medico = null, int? equipe = null, int mes = 8, int ano = 2026)
    {
        var tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : "clinica-extrato-b");
        await using var context = new AppDbContext(options, tenant, TestCpfProtection.Instance);
        return await new GetExtratoMedicoQueryHandler(context).Handle(new GetExtratoMedicoQuery
        {
            Ano = ano, Mes = mes, MedicoUserId = medico, CurrentPerfilId = perfilId, CurrentUserId = userId, CurrentEquipeId = equipe
        }, default);
    }

    private static DbContextOptions<AppDbContext> NewOptions() =>
        new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    internal static async Task<Seed> SeedAsync(DbContextOptions<AppDbContext> options)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        var clinicaB = new Clinica { Nome = "Clinica B", Slug = "clinica-extrato-b", Plano = ClinicaPlanos.Completa };
        seed.Clinicas.Add(clinicaB);
        await seed.SaveChangesAsync();

        var medico = NewUser(Clinica.DefaultId, "Dr. Extrato", Perfil.MedicosId);
        var colega = NewUser(Clinica.DefaultId, "Dra. Colega", Perfil.MedicosId);
        var medicoB = NewUser(clinicaB.Id, "Dr. B", Perfil.MedicosId);
        var equipe = new Equipe { ClinicaId = Clinica.DefaultId, Nome = "Equipe", UsuarioLogin = NewUser(Clinica.DefaultId, "Equipe", Perfil.EquipeId) };
        var unimed = new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = "Unimed" };
        var grupo = new GrupoMedico { ClinicaId = Clinica.DefaultId, Nome = "Grupo" };
        seed.AddRange(medico, colega, medicoB, equipe, unimed, grupo,
            new EquipeMembro { ClinicaId = Clinica.DefaultId, Equipe = equipe, User = medico },
            new GrupoMedicoUsuario { ClinicaId = Clinica.DefaultId, GrupoMedico = grupo, User = medico },
            new GrupoMedicoUsuario { ClinicaId = Clinica.DefaultId, GrupoMedico = grupo, User = colega });
        await seed.SaveChangesAsync();

        Paciente Add(string nome, DateTime? data, int? principal, decimal? honorarios, decimal? glosa = null, bool pago = false,
            string? pagamento = null, int? auxiliar = null, int clinica = Clinica.DefaultId)
        {
            var paciente = new Paciente
            {
                ClinicaId = clinica, User = NewUser(clinica, nome, Perfil.PacientesId), NomePaciente = nome, DataAtendimento = data,
                MedicoUserId = principal, MedicoAuxiliar1UserId = auxiliar, StatusPago = pago, Pagamento = pagamento, Ativo = true,
                ConvenioId = clinica == Clinica.DefaultId ? unimed.IdConvenio : null
            };
            foreach (var ordem in new[] { 2, 1 })
                paciente.Procedimentos.Add(new PacienteProcedimento { ClinicaId = clinica, Procedimento = $"Proc {ordem}", Ordem = ordem });
            paciente.FaturamentoMedico = new FaturamentoMedico
            {
                ClinicaId = clinica, Paciente = paciente, HonorariosCirurgiao = honorarios, ValorGlosa = glosa
            };
            seed.Pacientes.Add(paciente);
            return paciente;
        }

        Add("paga", new DateTime(2026, 8, 1), medico.Id, 1000m, 100m, pago: true, pagamento: "R$ 900,00");
        Add("aberta", new DateTime(2026, 8, 31, 23, 59, 59), medico.Id, 2000m, 500m);
        Add("sem-valor", new DateTime(2026, 8, 10), medico.Id, 300m, pago: true, pagamento: "pago");
        var legado = Add("legado", new DateTime(2026, 8, 11), medico.Id, null, pagamento: "1.000,50");
        legado.RepasseGlosa = "50,00";
        legado.FaturamentoMedico = null;
        legado.ConvenioId = null;
        legado.Procedimentos.Clear();
        legado.Procedimento = "Procedimento legado";
        Add("sem-principal", new DateTime(2026, 8, 5), null, 10m, pago: true, pagamento: "10,00", auxiliar: medico.Id);

        Add("julho", new DateTime(2026, 7, 31, 23, 59, 59), medico.Id, 9m);
        Add("setembro", new DateTime(2026, 9, 1), medico.Id, 9m);
        Add("sem-data", null, medico.Id, 9m);
        Add("inativa", new DateTime(2026, 8, 10), medico.Id, 9m).Ativo = false;
        Add("do-colega", new DateTime(2026, 8, 10), colega.Id, 9m);
        Add("auxiliar", new DateTime(2026, 8, 10), colega.Id, 777m, auxiliar: medico.Id).Medico = "Dra. Colega";
        var auxiliar2 = Add("auxiliar-2", new DateTime(2026, 8, 11), colega.Id, 777m);
        (auxiliar2.MedicoAuxiliar2UserId, auxiliar2.Medico) = (medico.Id, "Dra. Colega");
        Add("auxiliar-legado", new DateTime(2026, 8, 12), null, 777m, auxiliar: medico.Id).Medico = "Dr. So Texto";
        Add("auxiliar-inativa", new DateTime(2026, 8, 10), colega.Id, 777m, auxiliar: medico.Id).Ativo = false;
        Add("da-b", new DateTime(2026, 8, 10), medicoB.Id, 70m, clinica: clinicaB.Id);
        await seed.SaveChangesAsync();
        return new Seed(clinicaB.Id, medico.Id, colega.Id, medicoB.Id, equipe.Id);
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = "hash", PerfilId = perfilId, Ativo = true
    };
}
