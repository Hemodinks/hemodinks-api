using HemodinksAPI.Application.Features.Dashboard.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// #515: glosas com recurso em aberto no painel (vencidas e vencendo em ate 7 dias), sem job agendado.
public sealed class DashboardGlosaPrazoTests
{
    private const int ClinicaB = 7402;
    private const int ClinicaSemFaturamento = 7403;
    // 27/11/2026 12:00 em Brasilia.
    private static readonly DateTimeOffset Agora = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Admin_SeesOverdueAndDueWithinSevenDays_OldestFirst()
    {
        var options = await SeedAsync();

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);

        Assert.Equal(2, result.GlosasPrazoAVencerCount);
        Assert.Equal(1, result.GlosasPrazoVencidoCount);
        var itens = Assert.IsAssignableFrom<IReadOnlyList<DashboardGlosaPrazoDto>>(result.GlosasPrazoRecurso);
        // Enviada, fora da janela (8 dias) e inativa ficam de fora.
        Assert.Equal(["A-vencida", "A-hoje", "A-7dias"], itens.Select(item => item.NomePaciente));
        Assert.Equal([true, false, false], itens.Select(item => item.Vencido));
        Assert.Equal("Amil", itens[0].Convenio);
        Assert.Equal(150m, itens[0].ValorGlosa);
    }

    // Tenant (AGENTS.md): os prazos da Clinica A nunca aparecem para a Clinica B, e vice-versa.
    [Fact]
    public async Task ClinicB_DoesNotSeeClinicADeadlines()
    {
        var options = await SeedAsync();

        var resultB = await SummaryAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1);
        Assert.Equal((0, 1), (resultB.GlosasPrazoAVencerCount, resultB.GlosasPrazoVencidoCount));
        Assert.Equal(["B-vencida"], resultB.GlosasPrazoRecurso!.Select(item => item.NomePaciente));

        var notificacoesB = await NotificationsAsync(options, ClinicaB, Perfil.AdministradorId, userId: 1);
        Assert.Equal(["B-vencida"], notificacoesB.Where(item => item.Tipo == "PrazoRecursoGlosa").Select(item => item.NomePaciente));

        var resultA = await SummaryAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1);
        Assert.DoesNotContain(resultA.GlosasPrazoRecurso!, item => item.NomePaciente.StartsWith("B-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Patient_AndProfilesWithoutBillingModule_ReceiveNoDeadlines()
    {
        var options = await SeedAsync();

        var paciente = await SummaryAsync(options, Clinica.DefaultId, Perfil.PacientesId, userId: 1);
        Assert.Null(paciente.GlosasPrazoAVencerCount);
        Assert.Null(paciente.GlosasPrazoVencidoCount);
        Assert.Null(paciente.GlosasPrazoRecurso);
        Assert.DoesNotContain(await NotificationsAsync(options, Clinica.DefaultId, Perfil.PacientesId, userId: 1),
            item => item.Tipo == "PrazoRecursoGlosa");

        var semModulo = await SummaryAsync(options, ClinicaSemFaturamento, Perfil.ControllerId, userId: 1);
        Assert.Null(semModulo.GlosasPrazoRecurso);
        Assert.DoesNotContain(await NotificationsAsync(options, ClinicaSemFaturamento, Perfil.ControllerId, userId: 1),
            item => item.Tipo == "PrazoRecursoGlosa");
    }

    // Mesmo recorte do faturamento: o medico so ve os prazos das proprias cirurgias.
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
            Add(seed, Clinica.DefaultId, "A-do-medico", prazo: new DateOnly(2026, 11, 28), medicoUserId: medico);
            await seed.SaveChangesAsync();
        }

        var result = await SummaryAsync(options, Clinica.DefaultId, Perfil.MedicosId, medico);

        Assert.Equal(["A-do-medico"], result.GlosasPrazoRecurso!.Select(item => item.NomePaciente));
    }

    [Fact]
    public async Task Notifications_ListOneItemPerOpenDeadline()
    {
        var options = await SeedAsync();

        var notificacoes = (await NotificationsAsync(options, Clinica.DefaultId, Perfil.AdministradorId, userId: 1))
            .Where(item => item.Tipo == "PrazoRecursoGlosa")
            .OrderBy(item => item.Data)
            .ToList();

        Assert.Equal(["A-vencida", "A-hoje", "A-7dias"], notificacoes.Select(item => item.NomePaciente));
        Assert.Equal("Prazo de recurso de glosa vencido", notificacoes[0].Titulo);
        Assert.Equal("Prazo de recurso de glosa vencendo", notificacoes[1].Titulo);
        Assert.Contains("(Amil)", notificacoes[0].Mensagem);
        Assert.All(notificacoes, item => Assert.Equal(item.Id, item.PacienteId));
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
            Id = ClinicaSemFaturamento, Nome = "Clinica sem faturamento", Slug = $"clinica-{ClinicaSemFaturamento}",
            Plano = ClinicaPlanos.Parcial, ModulosLiberados = $"{ClinicaModulos.Pacientes},{ClinicaModulos.Usuarios}"
        });
        await seed.SaveChangesAsync();

        Add(seed, Clinica.DefaultId, "A-vencida", new DateOnly(2026, 11, 20), glosa: 150m, convenio: "Amil");
        Add(seed, Clinica.DefaultId, "A-hoje", new DateOnly(2026, 11, 27));
        Add(seed, Clinica.DefaultId, "A-7dias", new DateOnly(2026, 12, 4));
        Add(seed, Clinica.DefaultId, "A-8dias", new DateOnly(2026, 12, 5));
        Add(seed, Clinica.DefaultId, "A-enviada", new DateOnly(2026, 11, 25), envio: new DateOnly(2026, 11, 24));
        Add(seed, Clinica.DefaultId, "A-inativa", new DateOnly(2026, 11, 26), ativo: false);
        Add(seed, Clinica.DefaultId, "A-sem-prazo", null);
        Add(seed, ClinicaB, "B-vencida", new DateOnly(2026, 11, 21));
        Add(seed, ClinicaSemFaturamento, "S-vencida", new DateOnly(2026, 11, 21));
        await seed.SaveChangesAsync();
        return options;
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Email = $"{nome}-{clinicaId}-{Guid.NewGuid():N}@example.invalid", Telefone = "11999999999",
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), PerfilId = perfilId, Ativo = true
    };

    private static void Add(PlatformDbContext seed, int clinicaId, string nome, DateOnly? prazo, decimal? glosa = 100m,
        DateOnly? envio = null, bool ativo = true, string? convenio = null, int? medicoUserId = null)
    {
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, User = NewUser(clinicaId, nome, Perfil.PacientesId), NomePaciente = nome,
            Ativo = ativo, Convenio = convenio, MedicoUserId = medicoUserId
        };
        paciente.FaturamentoMedico = new FaturamentoMedico
        {
            ClinicaId = clinicaId, Paciente = paciente, ValorGlosa = glosa, DataGlosa = prazo?.AddDays(-30),
            PrazoRecursoGlosa = prazo, DataEnvioRecursoGlosa = envio
        };
        seed.Pacientes.Add(paciente);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
