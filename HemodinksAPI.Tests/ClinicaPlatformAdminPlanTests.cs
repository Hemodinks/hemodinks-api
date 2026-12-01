using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #444: o Administrador edita a própria clínica, mas plano, módulos, assinatura, limite, datas e situação são da
// plataforma (SuperAdministrador). Antes o handler aplicava esses campos sem olhar o perfil.
public sealed class ClinicaPlatformAdminPlanTests : ApiEndpointTestBase
{
    private static readonly DateTime ValidaAte = new(2027, 1, 6, 0, 0, 0, DateTimeKind.Utc);

    private static async Task ConfigureBetaPlanAsync(HemodinksApiFactory factory, int clinicId)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
        var clinica = await context.Clinicas.SingleAsync(item => item.Id == clinicId);
        clinica.Cnpj = "11222333000181";
        clinica.Plano = ClinicaPlanos.Parcial;
        clinica.ModulosLiberados = "usuarios,pacientes,faturamento,grupos-medicos";
        clinica.AssinaturaStatus = ClinicaAssinaturaStatus.Ativa;
        clinica.LimiteUsuarios = 5;
        clinica.TrialAte = null;
        clinica.AssinaturaValidaAte = ValidaAte;
        clinica.Ativa = true;
        await context.SaveChangesAsync();
    }

    private static async Task<Clinica> ReadClinicAsync(HemodinksApiFactory factory, int clinicId)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
        return await context.Clinicas.AsNoTracking().SingleAsync(item => item.Id == clinicId);
    }

    private static void AssertPlanUnchanged(Clinica clinica)
    {
        Assert.Equal(ClinicaPlanos.Parcial, clinica.Plano);
        Assert.Equal("usuarios,pacientes,faturamento,grupos-medicos", clinica.ModulosLiberados);
        Assert.Equal(ClinicaAssinaturaStatus.Ativa, clinica.AssinaturaStatus);
        Assert.Equal(5, clinica.LimiteUsuarios);
        Assert.Null(clinica.TrialAte);
        Assert.Equal(ValidaAte.Date, clinica.AssinaturaValidaAte?.Date);
        Assert.True(clinica.Ativa);
    }

    public static TheoryData<string, object> PlatformManagedChanges => new()
    {
        { "plano", new { cnpj = ValidCnpj, plano = "Completa" } },
        { "modulos", new { cnpj = ValidCnpj, plano = "Parcial", modulosLiberados = new[] { "usuarios", "pacientes", "faturamento", "grupos-medicos", "agenda" } } },
        { "assinaturaStatus", new { cnpj = ValidCnpj, assinaturaStatus = "Cancelada" } },
        { "limiteUsuarios", new { cnpj = ValidCnpj, limiteUsuarios = 500 } },
        { "assinaturaValidaAte", new { cnpj = ValidCnpj, assinaturaValidaAte = "2099-12-31" } },
        { "trialAte", new { cnpj = ValidCnpj, plano = "Trial", trialAte = "2099-12-31" } },
        { "ativa", new { cnpj = ValidCnpj, ativa = false } },
    };

    [Theory]
    [MemberData(nameof(PlatformManagedChanges))]
    public async Task Administrador_WhenChangingPlatformManagedField_IsForbiddenAndNothingChanges(string field, object payload)
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", payload);

        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{field}: esperado 403, veio {(int)response.StatusCode}");
        AssertPlanUnchanged(await ReadClinicAsync(factory, beta.Id));
    }

    [Fact]
    public async Task Administrador_WhenResendingSameValuesFromForm_CanUpdateOwnRegistration()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        // Mesmo formato que o formulário do front envia: todos os campos, com os de plataforma inalterados.
        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new
        {
            nome = "Clinica Beta Renomeada",
            slug = beta.Slug,
            cnpj = ValidCnpj,
            plano = "Parcial",
            modulosLiberados = new[] { "grupos-medicos", "usuarios", "faturamento", "pacientes" },
            assinaturaStatus = "Ativa",
            ativa = true,
            limiteUsuarios = 5,
            trialAte = (string?)null,
            assinaturaValidaAte = "2027-01-06",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var clinica = await ReadClinicAsync(factory, beta.Id);
        Assert.Equal("Clinica Beta Renomeada", clinica.Nome);
        AssertPlanUnchanged(clinica);
    }

    [Fact]
    public async Task Administrador_ResendWithCaseVariationAndStoredModulesOutOfOrder_IsAllowed()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
            var clinica = await context.Clinicas.SingleAsync(item => item.Id == beta.Id);
            clinica.ModulosLiberados = "grupos-medicos,usuarios,faturamento,pacientes"; // gravado fora da ordem canônica
            await context.SaveChangesAsync();
        }
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new
        {
            cnpj = ValidCnpj, plano = "parcial", assinaturaStatus = "ativa", limiteUsuarios = 5, assinaturaValidaAte = "2027-01-06",
            modulosLiberados = new[] { "PACIENTES", "usuarios", "faturamento", "grupos-medicos" },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Administrador_TrialClinic_ResendingSameTrialDate_IsAllowedAndKeepsIt()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var trialAte = new DateTime(2026, 12, 15, 13, 22, 0, DateTimeKind.Utc); // como o DateTime.UtcNow.AddDays(14) grava
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
            var clinica = await context.Clinicas.SingleAsync(item => item.Id == beta.Id);
            (clinica.Cnpj, clinica.Plano, clinica.AssinaturaStatus, clinica.TrialAte, clinica.AssinaturaValidaAte) =
                ("11222333000181", ClinicaPlanos.Trial, ClinicaAssinaturaStatus.Trial, trialAte, null);
            await context.SaveChangesAsync();
        }
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        // O front recorta a data da própria resposta da API (slice(0, 10)).
        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new
        {
            nome = "Clinica Beta Trial", cnpj = ValidCnpj, plano = "Trial", assinaturaStatus = "Trial", trialAte = "2026-12-15", assinaturaValidaAte = (string?)null,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await ReadClinicAsync(factory, beta.Id);
        Assert.Equal(ClinicaPlanos.Trial, stored.Plano);
        Assert.Equal(trialAte.Date, stored.TrialAte?.Date);
    }

    [Fact]
    public async Task Administrador_ChangingPlanWithNewTeamAndAdminPassword_IsForbiddenWithoutSideEffects()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        (int Users, int Teams, string Senha) Snapshot()
        {
            using var scope = factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
            var admin = context.Users.Single(item => item.ClinicaId == beta.Id && item.PerfilId == Perfil.AdministradorId);
            return (context.Users.Count(item => item.ClinicaId == beta.Id), context.Equipes.Count(item => item.ClinicaId == beta.Id), admin.Senha);
        }
        var before = Snapshot();

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new
        {
            cnpj = ValidCnpj,
            plano = "Completa",
            administradorNovaSenha = TestPasswords.Valid + "x",
            novaEquipe = new { nome = "Equipe Indevida", email = $"equipe-{Guid.NewGuid():N}@example.com", senha = TestPasswords.Valid, modoIdentificacao = "Nenhuma" },
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, Snapshot());
        AssertPlanUnchanged(await ReadClinicAsync(factory, beta.Id));
    }

    [Fact]
    public async Task Administrador_PartialUpdate_DoesNotClearSubscriptionValidity()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new { nome = "Clinica Beta Parcial", cnpj = ValidCnpj });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPlanUnchanged(await ReadClinicAsync(factory, beta.Id));
    }

    [Fact]
    public async Task Administrador_OfAnotherClinic_StillForbiddenBeforeAnyChange()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        var before = await ReadClinicAsync(factory, Clinica.DefaultId);

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{Clinica.DefaultId}", new { cnpj = ValidCnpj, plano = "Completa", limiteUsuarios = 999 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var after = await ReadClinicAsync(factory, Clinica.DefaultId);
        Assert.Equal((before.Plano, before.LimiteUsuarios, before.AssinaturaStatus), (after.Plano, after.LimiteUsuarios, after.AssinaturaStatus));
    }

    [Fact]
    public async Task SuperAdministrador_CanStillChangePlanSubscriptionAndStatus()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await ConfigureBetaPlanAsync(factory, beta.Id);
        await AuthenticateAsync(client, Clinica.DefaultSlug, "gmarcone@gmail.com", TestPasswords.Valid);

        var response = await client.PutAsJsonAsync($"/api/platform/clinicas/{beta.Id}", new
        {
            cnpj = ValidCnpj,
            plano = "Completa",
            assinaturaStatus = "Suspensa",
            limiteUsuarios = 50,
            assinaturaValidaAte = "2028-03-01",
            ativa = false,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var clinica = await ReadClinicAsync(factory, beta.Id);
        Assert.Equal(ClinicaPlanos.Completa, clinica.Plano);
        Assert.Null(clinica.ModulosLiberados);
        Assert.Equal("Suspensa", clinica.AssinaturaStatus);
        Assert.Equal(50, clinica.LimiteUsuarios);
        Assert.Equal(new DateTime(2028, 3, 1), clinica.AssinaturaValidaAte?.Date);
        Assert.False(clinica.Ativa);
    }
}
