using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #541: modelo de calculo, percentual por convenio e cadastro de precos pela API, com isolamento entre clinicas.
public sealed class ValorCombinadoEndpointTests : ApiEndpointTestBase
{
    private const string Url = "/api/faturamentos-medicos/pago-x-combinado";
    private const string Precos = "/api/convenios-procedimentos-precos/";

    [Fact]
    public async Task Admin_SavesModelAndPercentage_AndReportUsesThem()
    {
        using var factory = new HemodinksApiFactory();
        var convenioId = await AddConvenioAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using (var json = await ReadJsonAsync(await client.GetAsync($"{Url}/configuracao")))
        {
            Assert.Equal(ValorCombinadoRules.PercentualPorConvenio, json.RootElement.GetProperty("modelo").GetString());
            Assert.Equal(50m, json.RootElement.GetProperty("percentualPadrao").GetDecimal());
        }

        using var percentual = await client.PutAsJsonAsync($"{Url}/convenios/{convenioId}/percentual", new { PercentualDemais = 70.5m });
        Assert.Equal(HttpStatusCode.OK, percentual.StatusCode);
        using var modelo = await client.PutAsJsonAsync($"{Url}/configuracao", new { Modelo = ValorCombinadoRules.SomaIntegral });
        Assert.Equal(HttpStatusCode.OK, modelo.StatusCode);
        Assert.Equal((ModeloValorCombinado.SomaIntegral, (decimal?)70.5m), await StoredAsync(factory, Clinica.DefaultId, convenioId));

        using var invalidModel = await client.PutAsJsonAsync($"{Url}/configuracao", new { Modelo = "outro" });
        using var invalidPercentage = await client.PutAsJsonAsync($"{Url}/convenios/{convenioId}/percentual", new { PercentualDemais = 101 });
        using var invalidQuery = await client.GetAsync($"{Url}?modelo=outro");
        using var missingField = await client.PutAsJsonAsync($"{Url}/convenios/{convenioId}/percentual", new { });
        using var invalidPeriod = await client.GetAsync($"{Url}?inicio=2026-12-02&fim=2026-12-01");
        Assert.All([invalidModel, invalidPercentage, invalidQuery, missingField, invalidPeriod],
            response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));

        using var lastDate = await client.GetAsync($"{Url}?fim=9999-12-31");
        Assert.Equal(HttpStatusCode.OK, lastDate.StatusCode);

        // Quem mudou o modelo e o percentual fica na auditoria, com o valor novo.
        using (var scope = PlatformScope(factory))
        {
            var audits = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasPlataforma.AsNoTracking()
                .Where(item => item.Recurso == "financeiro:faturamentos-medicos").Select(item => item.DetalhesJson).ToListAsync();
            Assert.Contains(audits, item => item!.Contains("70.5"));
            Assert.Contains(audits, item => item!.Contains(ValorCombinadoRules.SomaIntegral));
        }

        // Trocar o modelo na consulta nao altera o padrao da clinica.
        using (var json = await ReadJsonAsync(await client.GetAsync($"{Url}?modelo={ValorCombinadoRules.PercentualPorConvenio}")))
        {
            Assert.Equal(ValorCombinadoRules.PercentualPorConvenio, json.RootElement.GetProperty("modelo").GetString());
            Assert.Equal(ValorCombinadoRules.SomaIntegral, json.RootElement.GetProperty("modeloPadrao").GetString());
        }
        Assert.Equal((ModeloValorCombinado.SomaIntegral, (decimal?)70.5m), await StoredAsync(factory, Clinica.DefaultId, convenioId));

        using var cleared = await client.PutAsJsonAsync($"{Url}/convenios/{convenioId}/percentual", new { PercentualDemais = (decimal?)null });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await StoredAsync(factory, Clinica.DefaultId, convenioId)).Percentual);
    }

    // Tenant (AGENTS.md): a Clinica B nao altera nem usa convenio da A, e a configuracao da A fica intacta.
    [Fact]
    public async Task AdminOfAnotherClinic_CannotTouchConvenioPricesOrModel()
    {
        using var factory = new HemodinksApiFactory();
        var convenioA = await AddConvenioAsync(factory);
        int precoA;
        using (var clientA = factory.CreateClient())
        {
            await AuthenticateAsync(clientA);
            using var json = await ReadJsonAsync(await clientA.PostAsJsonAsync(Precos, Preco(convenioA)));
            precoA = json.RootElement.GetProperty("id").GetInt32();
        }
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var percentual = await client.PutAsJsonAsync($"{Url}/convenios/{convenioA}/percentual", new { PercentualDemais = 10 });
        using var post = await client.PostAsJsonAsync(Precos, Preco(convenioA));
        using var put = await client.PutAsJsonAsync($"{Precos}{precoA}", Preco(convenioA, valor: 1m));
        // Convenio da propria Clinica B com o Id do preco da A: o filtro do preco tambem nega.
        var convenioB = await AddConvenioAsync(factory, beta.Id);
        using var putOwnConvenio = await client.PutAsJsonAsync($"{Precos}{precoA}", Preco(convenioB, valor: 1m));
        using var delete = await client.DeleteAsync($"{Precos}{precoA}");
        Assert.All([percentual, post, put, putOwnConvenio, delete], response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));

        using (var json = await ReadJsonAsync(await client.GetAsync($"{Precos}?convenioId={convenioA}")))
            Assert.Equal(0, json.RootElement.GetArrayLength());
        using (var json = await ReadJsonAsync(await client.GetAsync($"{Url}/configuracao")))
            Assert.DoesNotContain(json.RootElement.GetProperty("convenios").EnumerateArray(),
                item => item.GetProperty("convenioId").GetInt32() == convenioA);

        using var modelo = await client.PutAsJsonAsync($"{Url}/configuracao", new { Modelo = ValorCombinadoRules.SomaIntegral });
        Assert.Equal(HttpStatusCode.OK, modelo.StatusCode);
        Assert.Equal((ModeloValorCombinado.PercentualPorConvenio, (decimal?)null), await StoredAsync(factory, Clinica.DefaultId, convenioA));
        using var scope = PlatformScope(factory);
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ConvenioProcedimentoPrecos.AsNoTracking().SingleAsync();
        Assert.Equal((precoA, 1500m, true), (stored.Id, stored.ValorNegociado, stored.Ativo));
    }

    [Fact]
    public async Task Price_CodeIsNormalized_OverlapIsRejected_AndDeletedPriceCanBeCreatedAgain()
    {
        using var factory = new HemodinksApiFactory();
        var convenioId = await AddConvenioAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var created = await client.PostAsJsonAsync(Precos, Preco(convenioId, "3.09.06.01-1"));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var json = await ReadJsonAsync(created);
        var id = json.RootElement.GetProperty("id").GetInt32();
        Assert.Equal("30906011", json.RootElement.GetProperty("cbhpmCodigo").GetString());

        using var duplicated = await client.PostAsJsonAsync(Precos, Preco(convenioId));
        using var withoutDigits = await client.PostAsJsonAsync(Precos, Preco(convenioId, "abc"));
        Assert.Equal(HttpStatusCode.BadRequest, duplicated.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, withoutDigits.StatusCode);
        // Mesmo inicio de um preco ativo, ou fim e inicio no mesmo dia: mensagem de negocio, nunca erro de banco.
        using var inactiveSameStart = await client.PostAsJsonAsync(Precos, Preco(convenioId, ativo: false));
        Assert.Equal(HttpStatusCode.BadRequest, inactiveSameStart.StatusCode);
        using var ended = await client.PutAsJsonAsync($"{Precos}{id}", Preco(convenioId, fim: new DateTime(2026, 6, 30)));
        using var sameDay = await client.PostAsJsonAsync(Precos, Preco(convenioId, inicio: new DateTime(2026, 6, 30, 12, 0, 0)));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (ended.StatusCode, sameDay.StatusCode));

        using var deleted = await client.DeleteAsync($"{Precos}{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var again = await client.PostAsJsonAsync(Precos, Preco(convenioId, valor: 1800m));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using var scope = PlatformScope(factory);
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ConvenioProcedimentoPrecos.AsNoTracking().SingleAsync();
        Assert.Equal((id, 1800m, true), (stored.Id, stored.ValorNegociado, stored.Ativo));
    }

    private static object Preco(int convenioId, string codigo = "30906011", decimal valor = 1500m,
        bool ativo = true, DateTime? inicio = null, DateTime? fim = null) => new
    {
        ConvenioId = convenioId, CbhpmCodigo = codigo, ValorNegociado = valor, PercentualPrincipal = 100, PercentualAuxiliar1 = 0,
        PercentualAuxiliar2 = 0, VigenciaInicio = inicio ?? new DateTime(2026, 1, 1), VigenciaFinal = fim, Ativo = ativo
    };

    private static IServiceScope PlatformScope(HemodinksApiFactory factory)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return scope;
    }

    private static async Task<int> AddConvenioAsync(HemodinksApiFactory factory, int clinicaId = Clinica.DefaultId)
    {
        using var scope = PlatformScope(factory);
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var convenio = new Convenio { ClinicaId = clinicaId, DescricaoConvenio = $"Convenio {Guid.NewGuid():N}" };
        context.Convenios.Add(convenio);
        await context.SaveChangesAsync();
        return convenio.IdConvenio;
    }

    private static async Task<(ModeloValorCombinado Modelo, decimal? Percentual)> StoredAsync(HemodinksApiFactory factory, int clinicaId, int convenioId)
    {
        using var scope = PlatformScope(factory);
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await context.ConfiguracoesSistema.AsNoTracking().Where(item => item.ClinicaId == clinicaId).Select(item => item.ModeloValorCombinado).SingleAsync(),
            await context.Convenios.AsNoTracking().Where(item => item.IdConvenio == convenioId).Select(item => item.PercentualDemaisProcedimentos).SingleAsync());
    }
}
