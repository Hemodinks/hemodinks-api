using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #516: a receber por faixa, prazo médio de pagamento por convênio e previsão, no recorte do faturamento.
public sealed class AReceberQueryTests
{
    private const int ClinicaB = 7516;
    private static readonly DateTimeOffset Agora = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    // Conferência manual (hoje = 11/12/2026):
    // Unimed (cadastrado): pagos em 20, 30 e 40 dias -> prazo 30 (3 pagamentos = mínimo).
    //   01/12 R$ 900 (10 dias, 0–30; previsto 31/12 -> próximos 30)
    //   01/10 R$ 500 (71 dias, 61–90; previsto 31/10 -> atrasado)
    //   01/08 R$ 200 (132 dias, 90+; atrasado)
    //   31/12 R$ 250 (data futura, 0–30; previsto 30/01 -> 31–60)
    // Bradesco (texto livre): 1 pagamento em 60 dias -> abaixo do mínimo, usa a média da clínica 37,5 (38 dias).
    //   20/11 R$ 300 (21 dias, 0–30; previsto 28/12 -> próximos 30)
    //   20/10 R$ 400 (52 dias, 31–60; previsto 27/11 -> atrasado)
    // Sem convênio: 05/12 R$ 100 (6 dias, 0–30; média da clínica -> 12/01 -> 31–60)
    [Fact]
    public async Task Admin_BucketsAndForecastMatchManualCheck()
    {
        var options = NewOptions();
        await SeedAsync(options);

        AssertManualCheck(await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1));
    }

    internal static void AssertManualCheck(AReceberDto result)
    {

        Assert.Equal(new DateTime(2026, 12, 11), result.DataReferencia);
        Assert.Equal(GetAReceberQuery.MinimoPagamentos, result.MinimoPagamentos);
        Assert.Equal(37.5, result.PrazoMedioClinicaDias);
        Assert.Equal(4, result.AmostraClinica);
        Assert.Equal(new AReceberFaixasDto(7, 2650m, 1550m, 400m, 500m, 200m), result.Total);

        Assert.Collection(result.Convenios,
            unimed =>
            {
                Assert.NotNull(unimed.ConvenioId);
                Assert.Equal("Unimed", unimed.Convenio);
                Assert.Equal(new AReceberFaixasDto(4, 1850m, 1150m, 0m, 500m, 200m), unimed.Faixas);
                Assert.Equal(30.0, unimed.PrazoMedioDias);
                Assert.Equal(3, unimed.AmostraPagamentos);
                Assert.False(unimed.UsaMediaClinica);
            },
            bradesco =>
            {
                Assert.Null(bradesco.ConvenioId);
                Assert.Equal("Bradesco", bradesco.Convenio);
                Assert.Equal(new AReceberFaixasDto(2, 700m, 300m, 400m, 0m, 0m), bradesco.Faixas);
                Assert.Equal(37.5, bradesco.PrazoMedioDias);
                Assert.Equal(1, bradesco.AmostraPagamentos);
                Assert.True(bradesco.UsaMediaClinica);
            },
            semConvenio =>
            {
                Assert.Equal(GetAReceberQueryHandler.SemConvenio, semConvenio.Convenio);
                Assert.Equal(new AReceberFaixasDto(1, 100m, 100m, 0m, 0m, 0m), semConvenio.Faixas);
                Assert.True(semConvenio.UsaMediaClinica);
            });

        Assert.Equal(new AReceberPrevisaoDto(1100m, 1200m, 350m, 0m, 0m, 0m), result.Previsao);
    }

    // Tenant (AGENTS.md): valores e pagamentos da Clínica B não entram na Clínica A, e vice-versa.
    [Fact]
    public async Task ClinicB_ValuesAndPaymentsAreIsolated()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var resultA = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);
        Assert.DoesNotContain(resultA.Convenios, item => item.Convenio == "Convênio B");
        Assert.Equal(2650m, resultA.Total.Valor);

        var resultB = await QueryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1);
        var unico = Assert.Single(resultB.Convenios);
        Assert.Equal("Convênio B", unico.Convenio);
        Assert.Equal(new AReceberFaixasDto(1, 5555m, 5555m, 0m, 0m, 0m), resultB.Total);
        // O único pagamento da B (5 dias) define a média dela, sem misturar com os da A.
        Assert.Equal(5.0, resultB.PrazoMedioClinicaDias);
        Assert.Equal(1, resultB.AmostraClinica);
    }

    [Fact]
    public async Task Doctor_SeesOnlyOwnSurgeries_AndWithoutHistoryEverythingIsUnforecast()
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
            Add(seed, Clinica.DefaultId, "do-medico", "Amil", new DateTime(2026, 12, 1), 300m, medicoUserId: medico.Id);
            Add(seed, Clinica.DefaultId, "do-colega", "Amil", new DateTime(2026, 12, 1), 700m, medicoUserId: colega.Id);
            // Pagamento do colega não entra na média do médico.
            Add(seed, Clinica.DefaultId, "pago-colega", "Amil", new DateTime(2026, 10, 1), 50m, medicoUserId: colega.Id,
                pagamento: new DateTime(2026, 10, 11));
            Add(seed, Clinica.DefaultId, "inativo", "Amil", new DateTime(2026, 12, 1), 50m, medicoUserId: medico.Id, ativo: false);
            await seed.SaveChangesAsync();
        }

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.MedicosId, medicoId);

        Assert.Equal(new AReceberFaixasDto(1, 300m, 300m, 0m, 0m, 0m), result.Total);
        Assert.Null(result.PrazoMedioClinicaDias);
        Assert.Equal(0, result.AmostraClinica);
        var amil = Assert.Single(result.Convenios);
        Assert.Null(amil.PrazoMedioDias);
        Assert.Equal(new AReceberPrevisaoDto(0m, 0m, 0m, 0m, 0m, 300m), result.Previsao);

        var admin = await QueryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);
        Assert.Equal(1000m, admin.Total.Valor);
        Assert.Equal(10.0, admin.PrazoMedioClinicaDias);
    }

    [Fact]
    public async Task Controller_SeesWholeClinic_TeamSeesOnlyActiveMembers()
    {
        var options = NewOptions();
        int equipeId;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            await seed.Database.EnsureCreatedAsync();
            var membro = NewUser(Clinica.DefaultId, "membro", Perfil.MedicosId);
            var exMembro = NewUser(Clinica.DefaultId, "ex-membro", Perfil.MedicosId);
            var outro = NewUser(Clinica.DefaultId, "outro", Perfil.MedicosId);
            var login = NewUser(Clinica.DefaultId, "equipe-login", Perfil.EquipeId);
            seed.Users.AddRange(membro, exMembro, outro);
            var equipe = new Equipe { ClinicaId = Clinica.DefaultId, Nome = "Equipe 1", UsuarioLogin = login };
            seed.Equipes.Add(equipe);
            seed.EquipeMembros.Add(new EquipeMembro { ClinicaId = Clinica.DefaultId, Equipe = equipe, User = membro, Ativo = true });
            seed.EquipeMembros.Add(new EquipeMembro { ClinicaId = Clinica.DefaultId, Equipe = equipe, User = exMembro, Ativo = false });
            await seed.SaveChangesAsync();
            equipeId = equipe.Id;
            Add(seed, Clinica.DefaultId, "do-membro", "Amil", new DateTime(2026, 12, 1), 300m, medicoUserId: membro.Id);
            Add(seed, Clinica.DefaultId, "do-ex-membro", "Amil", new DateTime(2026, 12, 1), 200m, medicoUserId: exMembro.Id);
            Add(seed, Clinica.DefaultId, "do-outro", "Amil", new DateTime(2026, 12, 1), 700m, medicoUserId: outro.Id);
            Add(seed, Clinica.DefaultId, "inativo", "Amil", new DateTime(2026, 12, 1), 50m, medicoUserId: membro.Id, ativo: false);
            await seed.SaveChangesAsync();
        }

        var controller = await QueryAsync(options, Clinica.DefaultId, Perfil.ControllerId, userId: 1);
        Assert.Equal(new AReceberFaixasDto(3, 1200m, 1200m, 0m, 0m, 0m), controller.Total);

        var equipeResult = await QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, userId: 1, equipeId);
        Assert.Equal(new AReceberFaixasDto(1, 300m, 300m, 0m, 0m, 0m), equipeResult.Total);
    }

    // Tenant com perfil restrito: médico da Clínica B não vê valores nem pagamentos da A (vínculo entre clínicas
    // já é barrado no salvamento pelo AppDbContext; aqui vale o filtro global na leitura).
    [Fact]
    public async Task ClinicBDoctor_DoesNotSeeClinicAValuesOrPayments()
    {
        var options = NewOptions();
        int medicoB;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Clinicas.Add(new Clinica { Id = ClinicaB, Nome = "Clinica B", Slug = "clinica-a-receber-b", Plano = ClinicaPlanos.Completa });
            var medico = NewUser(ClinicaB, "medico-b", Perfil.MedicosId);
            var medicoA = NewUser(Clinica.DefaultId, "medico-a", Perfil.MedicosId);
            seed.Users.AddRange(medico, medicoA);
            await seed.SaveChangesAsync();
            medicoB = medico.Id;
            Add(seed, Clinica.DefaultId, "A-aberto", "Amil", new DateTime(2026, 12, 1), 900m, medicoUserId: medicoA.Id);
            Add(seed, Clinica.DefaultId, "A-pago", "Amil", new DateTime(2026, 10, 1), 10m, medicoUserId: medicoA.Id,
                pagamento: new DateTime(2026, 10, 11));
            Add(seed, ClinicaB, "B-aberto", "Amil", new DateTime(2026, 12, 1), 400m, medicoUserId: medico.Id);
            await seed.SaveChangesAsync();
        }

        var result = await QueryAsync(options, ClinicaB, Perfil.MedicosId, medicoB);

        Assert.Equal(new AReceberFaixasDto(1, 400m, 400m, 0m, 0m, 0m), result.Total);
        Assert.Null(result.PrazoMedioClinicaDias);
        Assert.Equal(0, result.AmostraClinica);
    }

    [Fact]
    public async Task TeamWithoutId_SeesNothing()
    {
        var options = NewOptions();
        await SeedAsync(options);

        var result = await QueryAsync(options, Clinica.DefaultId, Perfil.EquipeId, userId: 1);

        Assert.Equal(new AReceberFaixasDto(0, 0m, 0m, 0m, 0m, 0m), result.Total);
        Assert.Empty(result.Convenios);
        Assert.Null(result.PrazoMedioClinicaDias);
    }

    internal static async Task<AReceberDto> QueryAsync(DbContextOptions<AppDbContext> options, int clinicaId, int perfilId,
        int userId, int? equipeId = null)
    {
        var slug = clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : "clinica-a-receber-b";
        var tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, slug);
        await using var context = new AppDbContext(options, tenant, TestCpfProtection.Instance);
        var handler = new GetAReceberQueryHandler(context, new FixedClock(Agora));
        return await handler.Handle(new GetAReceberQuery
        {
            CurrentPerfilId = perfilId,
            CurrentUserId = userId,
            CurrentEquipeId = equipeId
        }, default);
    }

    private static DbContextOptions<AppDbContext> NewOptions() =>
        new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    // Devolve o id da Clínica B; no SQL Server o id é gerado pelo banco (sem IDENTITY_INSERT).
    internal static async Task<int> SeedAsync(DbContextOptions<AppDbContext> options, bool idFixo = true)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        var clinicaB = new Clinica { Nome = "Clinica B", Slug = "clinica-a-receber-b", Plano = ClinicaPlanos.Completa };
        if (idFixo) clinicaB.Id = ClinicaB;
        seed.Clinicas.Add(clinicaB);
        var unimed = new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = "Unimed" };
        seed.Convenios.Add(unimed);
        await seed.SaveChangesAsync();

        // Unimed: em aberto.
        Add(seed, Clinica.DefaultId, "U1", null, new DateTime(2026, 12, 1), 1000m, glosa: 100m, convenio: unimed);
        Add(seed, Clinica.DefaultId, "U2", null, new DateTime(2026, 10, 1), 500m, convenio: unimed);
        Add(seed, Clinica.DefaultId, "U3", null, new DateTime(2026, 8, 1), 200m, convenio: unimed);
        Add(seed, Clinica.DefaultId, "U4", null, new DateTime(2026, 12, 31), 250m, convenio: unimed);
        // Unimed: pagos em 20, 30 e 40 dias; o de 2025 fica fora da janela de 12 meses.
        Add(seed, Clinica.DefaultId, "U-pago-20", null, new DateTime(2026, 9, 1), 10m, convenio: unimed, pagamento: new DateTime(2026, 9, 21));
        Add(seed, Clinica.DefaultId, "U-pago-30", null, new DateTime(2026, 10, 1), 10m, convenio: unimed, pagamento: new DateTime(2026, 10, 31));
        Add(seed, Clinica.DefaultId, "U-pago-40", null, new DateTime(2026, 6, 1), 10m, convenio: unimed, pagamento: new DateTime(2026, 7, 11));
        Add(seed, Clinica.DefaultId, "U-pago-antigo", null, new DateTime(2025, 9, 1), 10m, convenio: unimed, pagamento: new DateTime(2025, 12, 10));

        // Bradesco (texto livre): em aberto e um único pagamento (60 dias).
        Add(seed, Clinica.DefaultId, "B1", "Bradesco", new DateTime(2026, 11, 20), 300m);
        Add(seed, Clinica.DefaultId, "B2", "Bradesco", new DateTime(2026, 10, 20), 400m);
        Add(seed, Clinica.DefaultId, "B-pago-60", "Bradesco", new DateTime(2026, 9, 1), 10m, pagamento: new DateTime(2026, 10, 31));
        // Pagamento anterior à consolidação: dado inconsistente, fora da média.
        Add(seed, Clinica.DefaultId, "B-pago-invalido", "Bradesco", new DateTime(2026, 11, 10), 10m, pagamento: new DateTime(2026, 11, 1));

        Add(seed, Clinica.DefaultId, "S1", null, new DateTime(2026, 12, 5), 100m);
        // Fora do a receber: não consolidada e inativa.
        Add(seed, Clinica.DefaultId, "nao-consolidada", "Bradesco", null, 999m);
        Add(seed, Clinica.DefaultId, "inativa", "Bradesco", new DateTime(2026, 12, 1), 777m, ativo: false);

        // Clínica B.
        Add(seed, clinicaB.Id, "B-aberto", "Convênio B", new DateTime(2026, 12, 1), 5555m);
        Add(seed, clinicaB.Id, "B-pago", "Convênio B", new DateTime(2026, 11, 1), 10m, pagamento: new DateTime(2026, 11, 6));
        await seed.SaveChangesAsync();
        return clinicaB.Id;
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{nome}-{clinicaId}-{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), PerfilId = perfilId, Ativo = true
    };

    // Com data de pagamento a cirurgia é registrada como paga.
    private static void Add(PlatformDbContext seed, int clinicaId, string nome, string? convenioTexto, DateTime? consolidacao,
        decimal honorarios, decimal? glosa = null, Convenio? convenio = null, DateTime? pagamento = null, int? medicoUserId = null,
        bool ativo = true)
    {
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, User = NewUser(clinicaId, nome, Perfil.PacientesId), NomePaciente = nome,
            DataAtendimento = consolidacao, StatusPago = pagamento.HasValue, MedicoUserId = medicoUserId, Ativo = ativo,
            Convenio = convenioTexto, ConvenioReferencia = convenio
        };
        paciente.FaturamentoMedico = new FaturamentoMedico
        {
            ClinicaId = clinicaId, Paciente = paciente, HonorariosCirurgiao = honorarios, ValorGlosa = glosa, DataPagamento = pagamento
        };
        seed.Pacientes.Add(paciente);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
