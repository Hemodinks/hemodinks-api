using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #519: regras de pendencias antes da cirurgia, alteradas so pelo administrador e so na propria clinica.
public sealed class PendenciasCirurgiaConfiguracaoEndpointTests : ApiEndpointTestBase
{
    private const string Url = "/api/pendencias-cirurgia/configuracao";

    [Fact]
    public async Task Admin_ReadsDefaults_SavesRules_AndInvalidDaysAreRejected()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using (var json = await ReadJsonAsync(await client.GetAsync(Url)))
        {
            Assert.Equal(7, json.RootElement.GetProperty("dias").GetInt32());
            Assert.False(json.RootElement.GetProperty("exigirOpme").GetBoolean());
        }

        using var saved = await client.PutAsJsonAsync(Url, new { Dias = 10, ExigirOpme = true, ExigirDocumento = true });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal((10, true, true), await StoredAsync(factory, Clinica.DefaultId));

        using var zero = await client.PutAsJsonAsync(Url, new { Dias = 0, ExigirOpme = false, ExigirDocumento = false });
        using var tooLong = await client.PutAsJsonAsync(Url, new { Dias = 31, ExigirOpme = false, ExigirDocumento = false });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal((10, true, true), await StoredAsync(factory, Clinica.DefaultId));
    }

    // Tenant (AGENTS.md): o administrador da Clinica B so altera a propria configuracao; a da Clinica A fica intacta.
    [Fact]
    public async Task AdminOfAnotherClinic_ChangesOnlyItsOwnRules()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var response = await client.PutAsJsonAsync(Url, new { Dias = 3, ExigirOpme = true, ExigirDocumento = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((3, true, false), await StoredAsync(factory, beta.Id));
        Assert.Equal((7, false, false), await StoredAsync(factory, Clinica.DefaultId));
    }

    private static async Task<(int, bool, bool)> StoredAsync(HemodinksApiFactory factory, int clinicaId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = await context.ConfiguracoesSistema.AsNoTracking().SingleAsync(item => item.ClinicaId == clinicaId);
        return (config.PendenciasCirurgiaDias, config.PendenciasCirurgiaExigirOpme, config.PendenciasCirurgiaExigirDocumento);
    }
}
