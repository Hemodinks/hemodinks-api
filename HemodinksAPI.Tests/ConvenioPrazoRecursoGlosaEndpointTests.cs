using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #515: dias para recurso de glosa por convenio, alterados so pelo administrador da propria clinica.
public sealed class ConvenioPrazoRecursoGlosaEndpointTests : ApiEndpointTestBase
{
    [Fact]
    public async Task Admin_SetsAndClearsDays_RejectsInvalidValues()
    {
        using var factory = new HemodinksApiFactory();
        var convenioId = await AddConvenioAsync(factory, Clinica.DefaultId);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var url = $"/api/convenios/{convenioId}/prazo-recurso-glosa";

        using var set = await client.PutAsJsonAsync(url, new { PrazoRecursoGlosaDias = 30 });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        using (var json = await ReadJsonAsync(set))
        {
            Assert.Equal(30, json.RootElement.GetProperty("prazoRecursoGlosaDias").GetInt32());
        }
        Assert.Equal(30, await StoredDaysAsync(factory, convenioId));

        using var zero = await client.PutAsJsonAsync(url, new { PrazoRecursoGlosaDias = 0 });
        using var tooLong = await client.PutAsJsonAsync(url, new { PrazoRecursoGlosaDias = 366 });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(30, await StoredDaysAsync(factory, convenioId));

        using var cleared = await client.PutAsJsonAsync(url, new { PrazoRecursoGlosaDias = (int?)null });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(await StoredDaysAsync(factory, convenioId));
    }

    // Tenant (AGENTS.md): o administrador da Clinica B recebe 404 para o convenio da Clinica A e nada muda.
    [Fact]
    public async Task AdminOfAnotherClinic_GetsNotFound_AndValueIsUnchanged()
    {
        using var factory = new HemodinksApiFactory();
        var convenioA = await AddConvenioAsync(factory, Clinica.DefaultId);
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var response = await client.PutAsJsonAsync($"/api/convenios/{convenioA}/prazo-recurso-glosa",
            new { PrazoRecursoGlosaDias = 15 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(await StoredDaysAsync(factory, convenioA));
    }

    private static async Task<int> AddConvenioAsync(HemodinksApiFactory factory, int clinicaId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var convenio = new Convenio { ClinicaId = clinicaId, DescricaoConvenio = $"Convenio {Guid.NewGuid():N}" };
        context.Convenios.Add(convenio);
        await context.SaveChangesAsync();
        return convenio.IdConvenio;
    }

    private static async Task<int?> StoredDaysAsync(HemodinksApiFactory factory, int convenioId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await context.Convenios.AsNoTracking()
            .Where(item => item.IdConvenio == convenioId)
            .Select(item => item.PrazoRecursoGlosaDias)
            .SingleAsync();
    }
}
