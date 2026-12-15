using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #462: indicadores de gestão (tempo até consolidar, até receber, taxa de glosa) no recorte do faturamento.
public sealed class IndicadoresClinicaQueryTests
{
    private const int ClinicaB = 7402;
    private static readonly DateTimeOffset Agora = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Admin_ComputesAveragesAndGlosaRateForConsolidatedSurgeriesInWindow()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);

        // Janela de 6 meses: jul/2026 (inclusive) a jan/2027 (exclusive).
        Assert.Equal(new DateTime(2026, 7, 1), result.Inicio);
        Assert.Equal(new DateTime(2027, 1, 1), result.Fim);
        Assert.Equal(3, result.CirurgiasConsolidadas);
        // Solicitação -> consolidação: 10 e 20 dias (a sem data de solicitação fica de fora).
        Assert.Equal(15.0, result.DiasMediosSolicitacaoConsolidacao);
        Assert.Equal(2, result.AmostraSolicitacaoConsolidacao);
        // Consolidação -> recebimento: só a paga com data (30 dias).
        Assert.Equal(30.0, result.DiasMediosConsolidacaoRecebimento);
        Assert.Equal(1, result.AmostraConsolidacaoRecebimento);
        // Glosa: 150 / 2000.
        Assert.Equal(2000m, result.ValorFaturado);
        Assert.Equal(150m, result.ValorGlosado);
        Assert.Equal(0.075m, result.TaxaGlosa);
    }

    [Fact]
    public async Task WindowIsClampedAndEmptyWindowReturnsNulls()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var umMes = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 1);
        Assert.Equal(new DateTime(2026, 12, 1), umMes.Inicio);
        Assert.Equal(0, umMes.CirurgiasConsolidadas);
        Assert.Null(umMes.DiasMediosSolicitacaoConsolidacao);
        Assert.Null(umMes.DiasMediosConsolidacaoRecebimento);
        Assert.Null(umMes.TaxaGlosa);

        var acimaDoLimite = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 99);
        Assert.Equal(GetIndicadoresClinicaQuery.MesesMaximo, acimaDoLimite.Meses);
        // 12 meses alcança a cirurgia de jan/2026.
        Assert.Equal(4, acimaDoLimite.CirurgiasConsolidadas);
    }

    // Tenant (AGENTS.md): cirurgias da Clínica B não entram nos indicadores da Clínica A, e vice-versa.
    [Fact]
    public async Task ClinicB_SurgeriesAreNotCountedForClinicA()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var resultA = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);
        Assert.Equal(3, resultA.CirurgiasConsolidadas);
        Assert.Equal(2000m, resultA.ValorFaturado);

        var resultB = await QueryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1, meses: 6);
        Assert.Equal(1, resultB.CirurgiasConsolidadas);
        Assert.Equal(9999m, resultB.ValorFaturado);
        Assert.Equal(1.0, resultB.DiasMediosSolicitacaoConsolidacao);
    }

    [Fact]
    public async Task Doctor_SeesOnlyOwnSurgeries_AndInactivePatientsAreExcluded()
    {
        var options = NewOptions();
        int medicoId;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            await seed.Database.EnsureCreatedAsync();
            var medico = NewUser(Clinica.DefaultId, "medico", Perfil.MedicosId);
            var colega = NewUser(Clinica.DefaultId, "colega", Perfil.MedicosId);
            seed.Users.AddRange(medico, colega);
            await seed.SaveChangesAsync();
            medicoId = medico.Id;
            Add(seed, Clinica.DefaultId, "do-medico", new DateTime(2026, 11, 1), new DateTime(2026, 11, 5), honorarios: 300m, medicoUserId: medico.Id);
            Add(seed, Clinica.DefaultId, "do-colega", new DateTime(2026, 11, 1), new DateTime(2026, 11, 25), honorarios: 700m, medicoUserId: colega.Id);
            Add(seed, Clinica.DefaultId, "inativo", new DateTime(2026, 11, 1), new DateTime(2026, 11, 9), honorarios: 50m, medicoUserId: medico.Id, ativo: false);
            await seed.SaveChangesAsync();
        }

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, medicoId, meses: 6);

        Assert.Equal(1, result.CirurgiasConsolidadas);
        Assert.Equal(300m, result.ValorFaturado);
        Assert.Equal(4.0, result.DiasMediosSolicitacaoConsolidacao);

        var admin = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);
        Assert.Equal(2, admin.CirurgiasConsolidadas);
    }

    [Fact]
    public async Task Controller_SeesWholeClinic_TeamSeesOnlyMembers_TeamWithoutIdSeesNothing()
    {
        var options = NewOptions();
        int equipeId;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            await seed.Database.EnsureCreatedAsync();
            var membro = NewUser(Clinica.DefaultId, "membro", Perfil.MedicosId);
            var outro = NewUser(Clinica.DefaultId, "outro", Perfil.MedicosId);
            var login = NewUser(Clinica.DefaultId, "equipe-login", Perfil.EquipeId);
            seed.Users.AddRange(membro, outro);
            var equipe = new Equipe { ClinicaId = Clinica.DefaultId, Nome = "Equipe 1", UsuarioLogin = login };
            seed.Equipes.Add(equipe);
            seed.EquipeMembros.Add(new EquipeMembro { ClinicaId = Clinica.DefaultId, Equipe = equipe, User = membro, Ativo = true });
            await seed.SaveChangesAsync();
            equipeId = equipe.Id;
            Add(seed, Clinica.DefaultId, "do-membro", new DateTime(2026, 11, 1), new DateTime(2026, 11, 3), honorarios: 300m, medicoUserId: membro.Id);
            Add(seed, Clinica.DefaultId, "do-outro", new DateTime(2026, 11, 1), new DateTime(2026, 11, 7), honorarios: 700m, medicoUserId: outro.Id);
            await seed.SaveChangesAsync();
        }

        var controller = await QueryAsync(options, Clinica.DefaultId, Perfil.ControllerId, userId: 1, meses: 6);
        Assert.Equal(2, controller.CirurgiasConsolidadas);
        Assert.Equal(1000m, controller.ValorFaturado);

        var equipeResult = await QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, userId: 1, meses: 6, equipeId);
        Assert.Equal(1, equipeResult.CirurgiasConsolidadas);
        Assert.Equal(300m, equipeResult.ValorFaturado);

        var semEquipe = await QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, userId: 1, meses: 6);
        Assert.Equal(0, semEquipe.CirurgiasConsolidadas);
        Assert.Null(semEquipe.TaxaGlosa);
    }

    // #517: quebra por convênio sobre as mesmas cirurgias do período; a soma bate com o total da clínica.
    [Fact]
    public async Task ByInsurer_BreaksDownTotalsAndSumsMatchClinicTotals()
    {
        var options = NewOptions();
        await SeedConveniosAsync(options);

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);

        Assert.Equal(4, result.CirurgiasConsolidadas);
        Assert.Equal(2400m, result.ValorFaturado);
        Assert.Equal(240m, result.ValorGlosado);
        Assert.Collection(result.Convenios,
            unimed =>
            {
                Assert.NotNull(unimed.ConvenioId);
                Assert.Equal(("Unimed", 2, 1500m, 200m, 0.1333m), (unimed.Convenio, unimed.Cirurgias, unimed.ValorFaturado, unimed.ValorGlosado, unimed.TaxaGlosa));
                Assert.Equal(25.0, unimed.DiasMediosConsolidacaoRecebimento);
                Assert.Equal(2, unimed.AmostraConsolidacaoRecebimento);
            },
            bradesco =>
            {
                Assert.Null(bradesco.ConvenioId);
                Assert.Equal(("Bradesco", 1, 800m, 40m, 0.05m), (bradesco.Convenio, bradesco.Cirurgias, bradesco.ValorFaturado, bradesco.ValorGlosado, bradesco.TaxaGlosa));
                Assert.Null(bradesco.DiasMediosConsolidacaoRecebimento);
                Assert.Equal(0, bradesco.AmostraConsolidacaoRecebimento);
            },
            semConvenio =>
            {
                Assert.Equal(GetIndicadoresClinicaQueryHandler.SemConvenio, semConvenio.Convenio);
                Assert.Equal((1, 100m, 0m, 0m), (semConvenio.Cirurgias, semConvenio.ValorFaturado, semConvenio.ValorGlosado, semConvenio.TaxaGlosa));
            });
        Assert.Equal(result.CirurgiasConsolidadas, result.Convenios.Sum(item => item.Cirurgias));
        Assert.Equal(result.ValorFaturado, result.Convenios.Sum(item => item.ValorFaturado));
        Assert.Equal(result.ValorGlosado, result.Convenios.Sum(item => item.ValorGlosado));
        Assert.Equal(result.AmostraConsolidacaoRecebimento, result.Convenios.Sum(item => item.AmostraConsolidacaoRecebimento));
    }

    // #517 (fase 2): glosa por motivo; sem motivo vira "Não informado" e a participação soma 100%.
    [Fact]
    public async Task ByGlosaReason_GroupsGlosaAndSharesSumToTotal()
    {
        var options = NewOptions();
        await SeedConveniosAsync(options);

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);

        Assert.Collection(result.MotivosGlosa,
            documentacao => Assert.Equal(("Documentação incompleta", 1, 200m, 0.8333m),
                (documentacao.Motivo, documentacao.Cirurgias, documentacao.ValorGlosado, documentacao.Participacao)),
            naoInformado => Assert.Equal((GetIndicadoresClinicaQueryHandler.MotivoNaoInformado, 1, 40m, 0.1667m),
                (naoInformado.Motivo, naoInformado.Cirurgias, naoInformado.ValorGlosado, naoInformado.Participacao)));
        Assert.Equal(result.ValorGlosado, result.MotivosGlosa.Sum(item => item.ValorGlosado));
        Assert.DoesNotContain(result.MotivosGlosa, item => item.Motivo == "Motivo da B");

        var resultB = await QueryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1, meses: 6);
        Assert.Equal("Motivo da B", Assert.Single(resultB.MotivosGlosa).Motivo);
    }

    // Tenant (AGENTS.md): convênios e valores da Clínica B não aparecem na quebra da A, e vice-versa.
    [Fact]
    public async Task ByInsurer_ClinicBInsurersAreIsolated()
    {
        var options = NewOptions();
        await SeedConveniosAsync(options);

        var resultA = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1, meses: 6);
        Assert.DoesNotContain(resultA.Convenios, item => item.Convenio == "Convênio B");

        var resultB = await QueryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1, meses: 6);
        var unico = Assert.Single(resultB.Convenios);
        Assert.Equal(("Convênio B", 1, 9999m), (unico.Convenio, unico.Cirurgias, unico.ValorFaturado));
    }

    // Cenário dos convênios (hoje 07/12/2026, janela de 6 meses):
    // Unimed (cadastrado): 1000 com glosa 200 paga em 20 dias; 500 paga em 30 dias; uma de jan/2026 fora da janela.
    // Bradesco (texto livre): 800 com glosa 40, a receber. Sem convênio: 100.
    private static async Task SeedConveniosAsync(DbContextOptions<AppDbContext> options)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        seed.Clinicas.Add(new Clinica { Id = ClinicaB, Nome = "Clinica B", Slug = $"clinica-{ClinicaB}", Plano = ClinicaPlanos.Completa });
        var unimed = new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = "Unimed" };
        seed.Convenios.Add(unimed);
        await seed.SaveChangesAsync();

        Add(seed, Clinica.DefaultId, "U1", null, new DateTime(2026, 11, 1), 1000m, glosa: 200m, pago: true,
            pagamento: new DateTime(2026, 11, 21), convenio: unimed, motivoGlosa: "Documentação incompleta");
        Add(seed, Clinica.DefaultId, "U2", null, new DateTime(2026, 10, 1), 500m, pago: true,
            pagamento: new DateTime(2026, 10, 31), convenio: unimed);
        Add(seed, Clinica.DefaultId, "U-antiga", null, new DateTime(2026, 1, 15), 700m, convenio: unimed);
        Add(seed, Clinica.DefaultId, "B1", null, new DateTime(2026, 11, 10), 800m, glosa: 40m, convenioTexto: "Bradesco");
        Add(seed, Clinica.DefaultId, "S1", null, new DateTime(2026, 11, 15), 100m, convenioTexto: "  ");
        Add(seed, ClinicaB, "B-cirurgia", null, new DateTime(2026, 11, 5), 9999m, glosa: 500m, convenioTexto: "Convênio B",
            motivoGlosa: "Motivo da B");
        await seed.SaveChangesAsync();
    }

    private static async Task<IndicadoresClinicaDto> QueryAsync(DbContextOptions<AppDbContext> options, int clinicaId, int perfilId,
        int userId, int meses, int? equipeId = null)
    {
        var slug = clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : $"clinica-{clinicaId}";
        var tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, slug);
        await using var context = new AppDbContext(options, tenant, TestCpfProtection.Instance);
        var handler = new GetIndicadoresClinicaQueryHandler(context, new FixedClock(Agora));
        return await handler.Handle(new GetIndicadoresClinicaQuery
        {
            Meses = meses,
            CurrentPerfilId = perfilId,
            CurrentUserId = userId,
            CurrentEquipeId = equipeId
        }, default);
    }

    private static DbContextOptions<AppDbContext> NewOptions() =>
        new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private static async Task SeedAsync(DbContextOptions<AppDbContext> options)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        seed.Clinicas.Add(new Clinica { Id = ClinicaB, Nome = "Clinica B", Slug = $"clinica-{ClinicaB}", Plano = ClinicaPlanos.Completa });
        await seed.SaveChangesAsync();

        // Clínica A, dentro da janela de 6 meses: 10 dias até consolidar e paga 30 dias depois, com glosa.
        Add(seed, Clinica.DefaultId, "A-paga", new DateTime(2026, 9, 1), new DateTime(2026, 9, 11), honorarios: 1000m, glosa: 100m,
            pago: true, pagamento: new DateTime(2026, 10, 11));
        // 20 dias até consolidar; a receber.
        Add(seed, Clinica.DefaultId, "A-receber", new DateTime(2026, 10, 1), new DateTime(2026, 10, 21), honorarios: 800m, glosa: 50m);
        // Sem data de solicitação: conta para a glosa, não para o tempo até consolidar. Paga sem data: não entra no tempo até receber.
        Add(seed, Clinica.DefaultId, "A-sem-solicitacao", null, new DateTime(2026, 11, 2), honorarios: 200m, pago: true);
        // Não consolidada e fora da janela de 6 meses (dentro da de 12).
        Add(seed, Clinica.DefaultId, "A-nao-consolidada", new DateTime(2026, 11, 1), null, honorarios: 300m);
        Add(seed, Clinica.DefaultId, "A-antiga", new DateTime(2026, 1, 1), new DateTime(2026, 1, 15), honorarios: 400m);
        // Clínica B: não pode aparecer nos indicadores da A.
        Add(seed, ClinicaB, "B-cirurgia", new DateTime(2026, 11, 4), new DateTime(2026, 11, 5), honorarios: 9999m);
        await seed.SaveChangesAsync();
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{nome}-{clinicaId}-{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), PerfilId = perfilId, Ativo = true
    };

    private static void Add(PlatformDbContext seed, int clinicaId, string nome, DateTime? solicitacao, DateTime? consolidacao,
        decimal honorarios, decimal? glosa = null, bool pago = false, DateTime? pagamento = null, int? medicoUserId = null, bool ativo = true,
        string? convenioTexto = null, Convenio? convenio = null, string? motivoGlosa = null)
    {
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, User = NewUser(clinicaId, nome, Perfil.PacientesId), NomePaciente = nome,
            Data = solicitacao, DataAtendimento = consolidacao, StatusPago = pago, MedicoUserId = medicoUserId, Ativo = ativo,
            Convenio = convenioTexto, ConvenioReferencia = convenio
        };
        paciente.FaturamentoMedico = new FaturamentoMedico
        {
            ClinicaId = clinicaId, Paciente = paciente, HonorariosCirurgiao = honorarios, ValorGlosa = glosa, DataPagamento = pagamento,
            MotivoGlosa = motivoGlosa
        };
        seed.Pacientes.Add(paciente);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
