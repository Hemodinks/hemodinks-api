using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #485 (achado do ZAP, #474): rota anônima de /api/users com Bearer respondia 500 porque o middleware de módulos
// exigia a clínica resolvida. O bloqueio por módulo nas rotas protegidas continua igual.
public sealed class ClinicaModuleAnonymousRouteTests : ApiEndpointTestBase
{
    private const string DoctorEmail = "maria.silva@email.com";

    [Fact]
    public async Task AnonymousUserRoutes_WithBearerOfNonAdministrator_DoNotFail()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, email: DoctorEmail);

        var loginContext = await client.PostAsJsonAsync("/api/users/login-context",
            new { email = DoctorEmail, senha = "senha-errada-485" });
        var resetConfirm = await client.PostAsJsonAsync("/api/users/password/reset/confirm",
            new { token = "token-invalido-485", novaSenha = "Nova-Senha-485-segura!" });
        var authenticate = await client.PostAsJsonAsync("/api/users/authenticate",
            new { email = DoctorEmail, senha = "senha-errada-485" });
        var resetRequest = await client.PostAsJsonAsync("/api/users/password/reset",
            new { email = "inexistente-485@example.com" });

        Assert.Equal(HttpStatusCode.Unauthorized, loginContext.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, resetConfirm.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, authenticate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, resetRequest.StatusCode);
    }

    [Theory]
    [InlineData("/api/events", ClinicaModulos.Usuarios + "," + ClinicaModulos.Pacientes)]
    [InlineData("/api/faturamentos-medicos/pago-x-combinado", ClinicaModulos.Pacientes)]
    [InlineData("/api/faturamentos-medicos/extrato-medico", ClinicaModulos.Pacientes)]
    [InlineData("/api/users/perfis", ClinicaModulos.Pacientes + "," + ClinicaModulos.Agenda)]
    public async Task ProtectedRoute_OfModuleOutsidePlan_IsStillBlockedByModuleForNonAdministrator(string route, string modules)
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, email: DoctorEmail);
        await SetPartialPlanAsync(factory, modules);

        var response = await client.GetAsync(route);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Modulo nao contratado", await response.Content.ReadAsStringAsync());
    }

    private static async Task SetPartialPlanAsync(HemodinksApiFactory factory, string modules)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
        var clinica = await context.Clinicas.SingleAsync(item => item.Id == Clinica.DefaultId);
        clinica.Plano = ClinicaPlanos.Parcial;
        clinica.ModulosLiberados = modules;
        await context.SaveChangesAsync();
    }
}
