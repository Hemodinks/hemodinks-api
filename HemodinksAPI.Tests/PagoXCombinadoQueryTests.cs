using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #541: pago x combinado com conferencia manual, vigencia, modelos de calculo, escopo e isolamento entre clinicas.
public sealed class PagoXCombinadoQueryTests
{
    private const string SlugB = "clinica-combinado-b";
    private const string P1 = "30906011"; // R$ 10.000
    private const string P2 = "30906020"; // R$ 4.000
    private const string P3 = "30906038"; // R$ 800 ate 30/06/2026; R$ 1.000 depois

    [Fact]
    public async Task Admin_ValuesMatchManualCheck()
    {
        var options = NewOptions();
        await SeedAsync(options);

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId));
    }

    internal static void AssertManualCheck(PagoXCombinadoDto result)
    {
        Assert.Equal(ValorCombinadoRules.PercentualPorConvenio, result.Modelo);
        Assert.Equal(ValorCombinadoRules.PercentualPorConvenio, result.ModeloPadrao);
        Assert.Equal(new PagoXCombinadoResumoDto(6, 1, 1, 1, 1, 37800m, 35000m, 2500m, 500m, 200m), result.Total);
        Assert.Equal(("Unimed", result.Total), (Assert.Single(result.Convenios).Convenio, result.Convenios[0].Resumo));

        PagoXCombinadoItemDto Item(string nome) => result.Itens.Single(item => item.Paciente == nome);
        Assert.Equal("conforme", Item("dois-procedimentos").Situacao);
        Assert.Equal([(50m, 2000m), (100m, 10000m)],
            Item("dois-procedimentos").Procedimentos.Select(item => (item.Percentual!.Value, item.Valor!.Value)));
        Assert.Equal(("abaixo", 2000m, 1500m, 500m), (Item("glosa-parcial").Situacao, Item("glosa-parcial").Diferenca!.Value,
            Item("glosa-parcial").ExplicadaPorGlosa, Item("glosa-parcial").SemExplicacao));
        // Cirurgia as 15h do ultimo dia usa o preco antigo; no dia seguinte, o novo.
        Assert.Equal(800m, Item("ultimo-dia").Combinado);
        Assert.Equal((1000m, "acima"), (Item("preco-novo").Combinado!.Value, Item("preco-novo").Situacao));
        Assert.Equal("glosa", Item("glosa-total").Situacao);
        Assert.Equal((10000m, 10000m), (Item("legado").Combinado!.Value, Item("legado").Pago!.Value));

        // Um procedimento sem preco tira a cirurgia inteira da comparacao, mas mostra qual falta.
        var semPreco = Item("sem-preco");
        Assert.Equal(("sem-preco", (decimal?)null, (decimal?)null), (semPreco.Situacao, semPreco.Combinado, semPreco.Diferenca));
        Assert.Equal([10000m, null], semPreco.Procedimentos.Select(item => item.Preco));
        Assert.Equal(("sem-valor-pago", (decimal?)null), (Item("sem-valor").Situacao, Item("sem-valor").Pago));
        Assert.Equal(("em-aberto", (decimal?)null), (Item("em-aberto").Situacao, Item("em-aberto").Diferenca));
    }

    [Fact]
    public async Task ModelOverride_ChangesOnlyThatQuery()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var soma = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, modelo: ValorCombinadoRules.SomaIntegral);

        Assert.Equal((ValorCombinadoRules.SomaIntegral, ValorCombinadoRules.PercentualPorConvenio), (soma.Modelo, soma.ModeloPadrao));
        Assert.Equal((39800m, 2500m, 2), (soma.Total.Combinado, soma.Total.SemExplicacao, soma.Total.AbaixoDoCombinado));
        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId));
    }

    [Fact]
    public async Task Period_FiltersByConsolidationDate_IncludingWholeLastDay()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId,
            inicio: new DateTime(2026, 6, 30), fim: new DateTime(2026, 6, 30));

        Assert.Equal("ultimo-dia", Assert.Single(result.Itens).Paciente);
    }

    // Tenant (AGENTS.md): cirurgias e precos de uma clinica nao entram na outra, mesmo com o mesmo codigo CBHPM.
    [Fact]
    public async Task ClinicB_SurgeriesAndPricesAreIsolated()
    {
        var options = NewOptions();
        var clinicaB = await SeedAsync(options);

        AssertClinicB(await QueryAsync(options, clinicaB, Perfil.AdministradorId));
        var convenioDaA = (await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId)).Convenios[0].ConvenioId;
        Assert.Empty((await QueryAsync(options, clinicaB, Perfil.AdministradorId, convenioId: convenioDaA)).Itens);
    }

    internal static void AssertClinicB(PagoXCombinadoDto result)
    {
        var item = Assert.Single(result.Itens);
        Assert.Equal(("da-b", "Convenio B", 70m), (item.Paciente, item.Convenio, item.Combinado!.Value));
    }

    [Fact]
    public async Task Doctor_SeesOnlyOwnSurgeries()
    {
        var options = NewOptions();
        await SeedAsync(options);
        int medicoId;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            var medico = NewUser(Clinica.DefaultId, "medico", Perfil.MedicosId);
            seed.Users.Add(medico);
            await seed.SaveChangesAsync();
            medicoId = medico.Id;
            var unimed = await seed.Convenios.SingleAsync(item => item.DescricaoConvenio == "Unimed");
            Add(seed, Clinica.DefaultId, "do-medico", unimed, new DateTime(2026, 9, 1), "4000,00", null, [P2], medico: medico.Id);
            await seed.SaveChangesAsync();
        }

        Assert.Equal("do-medico", Assert.Single((await QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, medicoId)).Itens).Paciente);
        Assert.Empty((await QueryAsync(options, Clinica.DefaultId, Perfil.PacientesId, medicoId)).Itens);
    }

    internal static async Task<PagoXCombinadoDto> QueryAsync(DbContextOptions<AppDbContext> options, int clinicaId, int perfilId,
        int userId = 1, string? modelo = null, DateTime? inicio = null, DateTime? fim = null, int? convenioId = null)
    {
        var tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : SlugB);
        await using var context = new AppDbContext(options, tenant, TestCpfProtection.Instance);
        return await new GetPagoXCombinadoQueryHandler(context).Handle(new GetPagoXCombinadoQuery
        {
            CurrentPerfilId = perfilId, CurrentUserId = userId, Modelo = modelo, Inicio = inicio, Fim = fim, ConvenioId = convenioId
        }, default);
    }

    private static DbContextOptions<AppDbContext> NewOptions() =>
        new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    internal static async Task<int> SeedAsync(DbContextOptions<AppDbContext> options)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        var clinicaB = new Clinica { Nome = "Clinica B", Slug = SlugB, Plano = ClinicaPlanos.Completa };
        seed.Clinicas.Add(clinicaB);
        var unimed = new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = "Unimed" };
        seed.Convenios.Add(unimed);
        await seed.SaveChangesAsync();
        var convenioB = new Convenio { ClinicaId = clinicaB.Id, DescricaoConvenio = "Convenio B" };
        seed.Convenios.Add(convenioB);
        await seed.SaveChangesAsync();

        // Preco antigo com pontuacao no codigo: comparado so pelos digitos.
        Preco(seed, unimed, "3.09.06.01-1", 10000m);
        Preco(seed, unimed, P2, 4000m);
        Preco(seed, unimed, P3, 800m, fim: new DateTime(2026, 6, 30));
        Preco(seed, unimed, P3, 1000m, inicio: new DateTime(2026, 7, 1));
        Preco(seed, unimed, "99999999", 1m, ativo: false);
        Preco(seed, convenioB, P1, 70m);

        var agosto = new DateTime(2026, 8, 10);
        Add(seed, Clinica.DefaultId, "dois-procedimentos", unimed, agosto, "R$ 12.000,00", null, [P2, P1]);
        Add(seed, Clinica.DefaultId, "glosa-parcial", unimed, agosto, "R$ 8.000,00", 1500m, [P1]);
        Add(seed, Clinica.DefaultId, "ultimo-dia", unimed, new DateTime(2026, 6, 30, 15, 0, 0), "800,00", null, [P3]);
        Add(seed, Clinica.DefaultId, "preco-novo", unimed, new DateTime(2026, 7, 1), "1.200,00", null, [P3]);
        Add(seed, Clinica.DefaultId, "sem-preco", unimed, agosto, "5,00", null, [P1, "99999999"]);
        Add(seed, Clinica.DefaultId, "sem-valor", unimed, agosto, "pago", null, [P1]);
        Add(seed, Clinica.DefaultId, "em-aberto", unimed, agosto, null, null, [P1], pago: false);
        Add(seed, Clinica.DefaultId, "glosa-total", unimed, agosto, "3.000,00", 1000m, [P2]);
        Add(seed, Clinica.DefaultId, "legado", unimed, agosto, null, null, [], codigoLegado: P1, repasse: 10000m);
        Add(seed, Clinica.DefaultId, "nao-consolidada", unimed, null, "1,00", null, [P1]);
        Add(seed, Clinica.DefaultId, "inativa", unimed, agosto, "1,00", null, [P1], ativo: false);
        Add(seed, clinicaB.Id, "da-b", convenioB, agosto, "70,00", null, [P1]);
        await seed.SaveChangesAsync();
        return clinicaB.Id;
    }

    private static void Preco(PlatformDbContext seed, Convenio convenio, string codigo, decimal valor,
        DateTime? inicio = null, DateTime? fim = null, bool ativo = true) =>
        seed.ConvenioProcedimentoPrecos.Add(new ConvenioProcedimentoPreco
        {
            ClinicaId = convenio.ClinicaId, ConvenioId = convenio.IdConvenio, CbhpmCodigo = codigo, ValorNegociado = valor,
            VigenciaInicio = inicio ?? new DateTime(2026, 1, 1), VigenciaFinal = fim, Ativo = ativo
        });

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{nome}-{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), PerfilId = perfilId, Ativo = true
    };

    private static void Add(PlatformDbContext seed, int clinicaId, string nome, Convenio convenio, DateTime? data, string? pagamento,
        decimal? glosa, string[] codigos, bool pago = true, bool ativo = true, int? medico = null, string? codigoLegado = null, decimal? repasse = null)
    {
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, User = NewUser(clinicaId, nome, Perfil.PacientesId), NomePaciente = nome, DataAtendimento = data,
            StatusPago = pago, Pagamento = pagamento, MedicoUserId = medico, Ativo = ativo, ConvenioId = convenio.IdConvenio,
            CbhpmCodigo = codigoLegado ?? codigos.FirstOrDefault(), Procedimento = "Procedimento"
        };
        for (var i = 0; i < codigos.Length; i++)
            paciente.Procedimentos.Add(new PacienteProcedimento { ClinicaId = clinicaId, CbhpmCodigo = codigos[i], Procedimento = $"Proc {i}", Ordem = i + 1 });
        // Honorarios de proposito diferentes do preco: nao podem ser usados como valor combinado.
        paciente.FaturamentoMedico = new FaturamentoMedico
        {
            ClinicaId = clinicaId, Paciente = paciente, HonorariosCirurgiao = 123m, ValorGlosa = glosa, RepasseMedico = repasse
        };
        seed.Pacientes.Add(paciente);
    }
}
