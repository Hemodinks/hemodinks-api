using HemodinksAPI.Application.Features.Dashboard.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// #519: cirurgias da agenda nos proximos dias sem guia, OPME ou documento, calculadas ao abrir o painel.
public sealed class DashboardPendenciasCirurgiaTests
{
    private const int ClinicaB = 7502;
    private const int ClinicaSemPacientes = 7503;
    private static readonly DateTimeOffset Agora = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
    private static DateTime EmDias(double dias) => Agora.UtcDateTime.AddDays(dias);

    [Fact]
    public async Task Admin_SeesSurgeriesWithoutGuide_InTheNextSevenDays_NearestFirst()
    {
        var options = await SeedAsync();

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);

        Assert.Equal(7, result.PendenciasCirurgiaDias);
        Assert.Equal(2, result.CirurgiasComPendenciaCount);
        var itens = Assert.IsAssignableFrom<IReadOnlyList<DashboardPendenciaCirurgiaDto>>(result.PendenciasCirurgia);
        // Com guia (no cadastro ou no faturamento), fora da janela, concluida, passada e paciente inativo ficam de fora.
        Assert.Equal(["A-amanha", "A-sem-guia"], itens.Select(item => item.NomePaciente));
        Assert.All(itens, item => Assert.Equal(["Guia"], item.Pendencias));
    }

    // Criterio de aceite: com guia, some.
    [Fact]
    public async Task FillingTheGuide_RemovesTheSurgery()
    {
        var options = await SeedAsync();
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            var paciente = await seed.Pacientes.IgnoreQueryFilters().SingleAsync(item => item.NomePaciente == "A-sem-guia");
            paciente.Autorizacao = "GUIA-123";
            await seed.SaveChangesAsync();
        }

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);

        Assert.Equal(["A-amanha"], result.PendenciasCirurgia!.Select(item => item.NomePaciente));
    }

    [Fact]
    public async Task ClinicRules_AddOpmeAndDocument_AndShortenTheWindow()
    {
        var options = await SeedAsync();
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            var config = await seed.ConfiguracoesSistema.IgnoreQueryFilters().SingleAsync(item => item.ClinicaId == Clinica.DefaultId);
            (config.PendenciasCirurgiaDias, config.PendenciasCirurgiaExigirOpme, config.PendenciasCirurgiaExigirDocumento) = (3, true, true);
            Add(seed, Clinica.DefaultId, "A-completo", EmDias(2), guia: "G", opme: "Fornecedor", arquivo: true);
            Add(seed, Clinica.DefaultId, "A-sem-opme-doc", EmDias(2.5), guia: "G");
            Add(seed, Clinica.DefaultId, "A-doc-excluido", EmDias(2.6), guia: "G", opme: "Fornecedor", arquivo: true, arquivoExcluido: true);
            await seed.SaveChangesAsync();
        }

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);

        Assert.Equal(3, result.PendenciasCirurgiaDias);
        var porPaciente = result.PendenciasCirurgia!.ToDictionary(item => item.NomePaciente, item => item.Pendencias);
        // "A-sem-guia" (dia 4) saiu da janela de 3 dias; com guia, OPME e documento ativo, "A-completo" nao aparece.
        Assert.False(porPaciente.ContainsKey("A-sem-guia"));
        Assert.False(porPaciente.ContainsKey("A-completo"));
        Assert.Equal(["Guia", "Opme", "Documento"], porPaciente["A-amanha"]);
        Assert.Equal(["Opme", "Documento"], porPaciente["A-sem-opme-doc"]);
        // Arquivo excluido nao conta como documento.
        Assert.Equal(["Documento"], porPaciente["A-doc-excluido"]);
        // A guia do faturamento vale como guia; so faltam OPME e documento.
        Assert.Equal(["Opme", "Documento"], porPaciente["A-guia-faturamento"]);
    }

    // Tenant (AGENTS.md): as cirurgias da Clinica A nunca aparecem para a Clinica B, e vice-versa.
    [Fact]
    public async Task ClinicB_DoesNotSeeClinicASurgeries()
    {
        var options = await SeedAsync();

        var resultB = await SummaryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1);
        Assert.Equal(["B-sem-guia"], resultB.PendenciasCirurgia!.Select(item => item.NomePaciente));

        var notificacaoB = Assert.Single(await NotificationsAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1),
            item => item.Tipo == "PendenciaCirurgia");
        Assert.StartsWith("1 cirurgia dos proximos 7 dias", notificacaoB.Mensagem);

        var resultA = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);
        Assert.DoesNotContain(resultA.PendenciasCirurgia!, item => item.NomePaciente.StartsWith("B-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Patient_AndClinicWithoutPatientsModule_ReceiveNothing()
    {
        var options = await SeedAsync();

        var paciente = await SummaryAsync(options, Clinica.DefaultId, Perfil.PacientesId, userId: 1);
        Assert.Null(paciente.CirurgiasComPendenciaCount);
        Assert.Null(paciente.PendenciasCirurgia);
        Assert.DoesNotContain(await NotificationsAsync(options, Clinica.DefaultId, Perfil.PacientesId, userId: 1),
            item => item.Tipo == "PendenciaCirurgia");

        var semModulo = await SummaryAsync(options, ClinicaSemPacientes, Perfil.ControllerId, userId: 1);
        Assert.Null(semModulo.PendenciasCirurgia);
        Assert.DoesNotContain(await NotificationsAsync(options, ClinicaSemPacientes, Perfil.ControllerId, userId: 1),
            item => item.Tipo == "PendenciaCirurgia");
    }

    [Fact]
    public async Task Doctor_SeesOnlyOwnSurgeries()
    {
        var options = await SeedAsync();
        int medico;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            var user = NewUser(Clinica.DefaultId, "medico", Perfil.MedicosId);
            seed.Users.Add(user);
            await seed.SaveChangesAsync();
            medico = user.Id;
            Add(seed, Clinica.DefaultId, "A-do-medico", EmDias(3), medicoUserId: medico);
            await seed.SaveChangesAsync();
        }

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.MedicosId, medico);

        Assert.Equal(["A-do-medico"], result.PendenciasCirurgia!.Select(item => item.NomePaciente));
    }

    // Revisao de seguranca: a pendencia segue tambem o escopo da agenda. Evento da agenda de uma equipe nao aparece
    // para o administrador que nao e membro, e o Controller so ve os proprios eventos.
    [Fact]
    public async Task SurgeriesOutsideTheViewersAgenda_AreHidden()
    {
        var options = await SeedAsync();
        int controller;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            var loginEquipe = NewUser(Clinica.DefaultId, "login-equipe", Perfil.EquipeId);
            var controllerUser = NewUser(Clinica.DefaultId, "controller", Perfil.ControllerId);
            seed.Users.AddRange(loginEquipe, controllerUser);
            seed.Equipes.Add(new Equipe { ClinicaId = Clinica.DefaultId, Nome = "Equipe X", UsuarioLogin = loginEquipe, Ativa = true });
            Add(seed, Clinica.DefaultId, "A-agenda-equipe", EmDias(2), donoEvento: loginEquipe);
            Add(seed, Clinica.DefaultId, "A-do-controller", EmDias(3), donoEvento: controllerUser);
            await seed.SaveChangesAsync();
            controller = controllerUser.Id;
        }

        var admin = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);
        Assert.DoesNotContain(admin.PendenciasCirurgia!, item => item.NomePaciente == "A-agenda-equipe");
        Assert.Contains(admin.PendenciasCirurgia!, item => item.NomePaciente == "A-do-controller");

        var doController = await SummaryAsync(options, Clinica.DefaultId, Perfil.ControllerId, controller);
        Assert.Equal(["A-do-controller"], doController.PendenciasCirurgia!.Select(item => item.NomePaciente));
    }

    [Fact]
    public async Task Notification_IsASingleAggregateWithoutPatientNames()
    {
        var options = await SeedAsync();

        var notificacao = Assert.Single(await NotificationsAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1),
            item => item.Tipo == "PendenciaCirurgia");

        Assert.Equal("2 cirurgias dos proximos 7 dias sem guia, OPME ou documento.", notificacao.Mensagem);
        Assert.Equal(0, notificacao.PacienteId);
        Assert.Equal(string.Empty, notificacao.NomePaciente);
    }

    private static async Task<DashboardSummaryDto> SummaryAsync(DbContextOptions<AppDbContext> options, int clinicaId, int perfilId, int userId)
    {
        await using var context = TenantContext(options, clinicaId, out var tenant);
        var handler = new GetDashboardSummaryQueryHandler(context, NullLogger<GetDashboardSummaryQueryHandler>.Instance,
            new FixedClock(Agora), context, tenant);
        return await handler.Handle(new GetDashboardSummaryQuery { CurrentPerfilId = perfilId, CurrentUserId = userId }, default);
    }

    private static async Task<IReadOnlyList<DashboardNotificationDto>> NotificationsAsync(
        DbContextOptions<AppDbContext> options, int clinicaId, int perfilId, int userId)
    {
        await using var context = TenantContext(options, clinicaId, out var tenant);
        var handler = new GetDashboardNotificationsQueryHandler(context, NullLogger<GetDashboardNotificationsQueryHandler>.Instance,
            new FixedClock(Agora), context, tenant);
        return await handler.Handle(new GetDashboardNotificationsQuery
        {
            CurrentPerfilId = perfilId,
            CurrentUserId = userId,
            Limit = 50
        }, default);
    }

    private static AppDbContext TenantContext(DbContextOptions<AppDbContext> options, int clinicaId, out ClinicaContext tenant)
    {
        tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, clinicaId == Clinica.DefaultId ? Clinica.DefaultSlug : $"clinica-{clinicaId}");
        return new AppDbContext(options, tenant, TestCpfProtection.Instance);
    }

    private static async Task<DbContextOptions<AppDbContext>> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        seed.Clinicas.Add(new Clinica { Id = ClinicaB, Nome = "Clinica B", Slug = $"clinica-{ClinicaB}", Plano = ClinicaPlanos.Completa });
        seed.Clinicas.Add(new Clinica
        {
            Id = ClinicaSemPacientes, Nome = "Clinica sem pacientes", Slug = $"clinica-{ClinicaSemPacientes}",
            Plano = ClinicaPlanos.Parcial, ModulosLiberados = $"{ClinicaModulos.Faturamento},{ClinicaModulos.Usuarios}"
        });
        await seed.SaveChangesAsync();

        Add(seed, Clinica.DefaultId, "A-sem-guia", EmDias(4));
        Add(seed, Clinica.DefaultId, "A-amanha", EmDias(1));
        Add(seed, Clinica.DefaultId, "A-com-guia", EmDias(2), guia: "GUIA-1");
        Add(seed, Clinica.DefaultId, "A-guia-faturamento", EmDias(2), guiaFaturamento: "TISS-9");
        Add(seed, Clinica.DefaultId, "A-8dias", EmDias(8));
        Add(seed, Clinica.DefaultId, "A-concluida", EmDias(2), concluida: true);
        Add(seed, Clinica.DefaultId, "A-passada", EmDias(-1));
        Add(seed, Clinica.DefaultId, "A-inativa", EmDias(2), ativo: false);
        Add(seed, Clinica.DefaultId, "A-sem-evento", null);
        Add(seed, ClinicaB, "B-sem-guia", EmDias(2));
        Add(seed, ClinicaSemPacientes, "S-sem-guia", EmDias(2));
        await seed.SaveChangesAsync();
        return options;
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{nome}-{clinicaId}-{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), PerfilId = perfilId, Ativo = true
    };

    private static void Add(PlatformDbContext seed, int clinicaId, string nome, DateTime? cirurgia, string? guia = null,
        string? guiaFaturamento = null, string? opme = null, bool arquivo = false, bool arquivoExcluido = false,
        bool concluida = false, bool ativo = true, int? medicoUserId = null, User? donoEvento = null)
    {
        var user = NewUser(clinicaId, nome, Perfil.PacientesId);
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, User = user, NomePaciente = nome, Ativo = ativo, Autorizacao = guia,
            OpmeFornecedor = opme, MedicoUserId = medicoUserId
        };
        if (guiaFaturamento != null)
        {
            paciente.FaturamentoMedico = new FaturamentoMedico
            {
                ClinicaId = clinicaId, Paciente = paciente, GuiaAutorizacaoConvenio = guiaFaturamento
            };
        }
        if (arquivo)
        {
            paciente.Arquivos.Add(new PacienteArquivo
            {
                ClinicaId = clinicaId, Paciente = paciente, NomeOriginal = "pedido.pdf", ContentType = "application/pdf",
                TamanhoBytes = 10, Url = "pacientes/pedido.pdf", ExcluidoEm = arquivoExcluido ? Agora.UtcDateTime.AddDays(-1) : null
            });
        }
        seed.Pacientes.Add(paciente);
        if (cirurgia is { } inicio)
        {
            seed.Events.Add(new Event
            {
                ClinicaId = clinicaId, User = donoEvento ?? user, Title = $"Cirurgia {nome}", Start = inicio, End = inicio.AddHours(2),
                Paciente = paciente, IsCompleted = concluida, MedicalUserId = medicoUserId
            });
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
