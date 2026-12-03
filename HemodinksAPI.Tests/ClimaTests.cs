using System.Net;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Clima;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

public sealed class ClimaTests : ApiEndpointTestBase
{
    // Formato real do INMET: dias próximos por período (manhã/tarde/noite), seguintes com resumo diário;
    // números às vezes como texto; ícones em base64 (descartados).
    private const string InmetJson = """
    {"3170206":{
      "03/12/2026":{
        "manha":{"uf":"MG","entidade":"Uberlândia","resumo":"Muitas nuvens","temp_max":30,"temp_min":20,"umidade_max":100,"umidade_min":60,"dir_vento":"S","int_vento":"Fracos","dia_semana":"Quinta-Feira","icone":"data:image/png;base64,AAA"},
        "tarde":{"uf":"MG","entidade":"Uberlândia","resumo":"Pancadas de chuva","temp_max":"32","temp_min":21,"umidade_max":90,"umidade_min":50,"dia_semana":"Quinta-Feira"},
        "noite":{"uf":"MG","entidade":"Uberlândia","resumo":"Chuva fraca","temp_max":25,"temp_min":19,"umidade_max":100,"umidade_min":70}
      },
      "04/12/2026":{"uf":"MG","entidade":"Uberlândia","resumo":"Chuva","temp_max":29,"temp_min":20,"umidade_max":100,"umidade_min":55,"dia_semana":"Sexta-Feira"},
      "05/12/2026":{"resumo":"Sol entre nuvens","temp_max":31,"temp_min":19},
      "06/12/2026":{"resumo":"Sol","temp_max":33,"temp_min":20}
    }}
    """;

    [Fact]
    public void Parse_UsesPeriodsWhenPresentAndKeepsUpToFiveDays()
    {
        using var json = JsonDocument.Parse(InmetJson);
        var previsao = InmetClimaProvider.ParsePrevisao(3170206, json.RootElement);

        Assert.NotNull(previsao);
        Assert.Equal("Uberlândia", previsao.Municipio);
        Assert.Equal("MG", previsao.Uf);
        Assert.Equal("INMET", previsao.Fonte);
        Assert.Equal(4, previsao.Dias.Count);

        var hoje = previsao.Dias[0];
        Assert.Equal(new DateOnly(2026, 12, 3), hoje.Data);
        Assert.Equal(["manha", "tarde", "noite"], hoje.Periodos.Select(p => p.Periodo));
        Assert.Equal("Pancadas de chuva", hoje.Resumo);
        Assert.Equal(19, hoje.TempMin);
        Assert.Equal(32, hoje.TempMax);
        Assert.Equal(50, hoje.UmidadeMin);
        Assert.Equal(100, hoje.UmidadeMax);

        var amanha = previsao.Dias[1];
        Assert.Empty(amanha.Periodos);
        Assert.Equal("Chuva", amanha.Resumo);
        Assert.Equal((20, 29), (amanha.TempMin, amanha.TempMax));
    }

    [Fact]
    public void Parse_OtherMunicipalityOrGarbage_ReturnsNull()
    {
        using var json = JsonDocument.Parse(InmetJson);
        Assert.Null(InmetClimaProvider.ParsePrevisao(3550308, json.RootElement));
        using var garbage = JsonDocument.Parse("[]");
        Assert.Null(InmetClimaProvider.ParsePrevisao(3170206, garbage.RootElement));
    }

    [Fact]
    public async Task Provider_CachesForecastPerMunicipality()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(InmetJson, Encoding.UTF8, "application/json") });
        var provider = CreateProvider(handler);

        var first = await provider.GetPrevisaoAsync(3170206, CancellationToken.None);
        var second = await provider.GetPrevisaoAsync(3170206, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(InmetClimaProvider.InmetPrevisaoUrl + "3170206", handler.LastUrl);
    }

    [Fact]
    public async Task Provider_ServiceFailure_ThrowsUnavailableAndIsNotCached()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ClimaIndisponivelException>(() => provider.GetPrevisaoAsync(3170206, CancellationToken.None));
        await Assert.ThrowsAsync<ClimaIndisponivelException>(() => provider.GetPrevisaoAsync(3170206, CancellationToken.None));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Provider_ListsIbgeMunicipalitiesOfUf()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""[{"id":3170107,"nome":"Uberaba"},{"id":3170206,"nome":"Uberlândia"},{"id":0,"nome":"Inválido"}]""", Encoding.UTF8, "application/json")
        });

        var municipios = await CreateProvider(handler).GetMunicipiosAsync("MG", CancellationToken.None);

        Assert.Equal([new MunicipioClimaDto(3170107, "Uberaba"), new MunicipioClimaDto(3170206, "Uberlândia")], municipios);
        Assert.Contains("/estados/MG/municipios", handler.LastUrl);
    }

    [Fact]
    public async Task Provider_UnexpectedJsonTypes_AreIgnoredNotCrashing()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""[{"id":"3170206","nome":12},"x",{"id":3170206,"nome":"Uberlândia"}]""", Encoding.UTF8, "application/json")
        });

        var municipios = await CreateProvider(handler).GetMunicipiosAsync("MG", CancellationToken.None);

        Assert.Equal([new MunicipioClimaDto(3170206, "Uberlândia")], municipios);
    }

    [Fact]
    public async Task Provider_OversizedResponse_IsRejected()
    {
        var huge = "[" + string.Join(",", Enumerable.Repeat("""{"id":3170206,"nome":"Uberlândia"}""", 160_000)) + "]";
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(huge, Encoding.UTF8, "application/json") });

        await Assert.ThrowsAsync<ClimaIndisponivelException>(() => CreateProvider(handler).GetMunicipiosAsync("MG", CancellationToken.None));
    }

    [Fact]
    public async Task Endpoints_AreRateLimitedPerUser()
    {
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IClimaProvider>(new FakeProvider()));
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 31; i++)
        {
            using var response = await client.GetAsync("/api/clima/previsao/3170206");
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses.Take(30), status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[30]);
    }

    private const string AvisosJson = """
    {"hoje":[
      {"id":"10","descricao":"Tempestade","severidade":"Perigo Potencial","aviso_cor":"#fffe00","inicio":"2099-01-01 09:13","fim":"2099-01-01 23:59",
       "geocodes":"3170206,3100104,","encerrado":"False","poligono":"{...}","icone":"data:image/png;base64,AAA",
       "riscos":"['Chuva entre 20 e 30 mm/h.', \"Queda de galhos d'árvores.\"]","instrucoes":"['Não se abrigue debaixo de árvores.', 'Defesa Civil (199).']"},
      {"id":"11","descricao":"Onda de Calor","severidade":"Grande Perigo","aviso_cor":"x","inicio":"2000-01-01 00:00","fim":"2000-01-02 00:00","geocodes":"3170206","encerrado":"False"},
      {"id":"12","descricao":"Chuvas Intensas","severidade":"Perigo","aviso_cor":"#F96602","inicio":"2099-01-01 00:00","fim":"2099-01-02 00:00","geocodes":"3550308","encerrado":"False"},
      {"id":"13","descricao":"Ventania","severidade":"Perigo","inicio":"2099-01-01 00:00","fim":"2099-01-02 00:00","geocodes":"3170206","encerrado":"True"}
    ],"futuro":[
      {"id":"10","descricao":"Duplicado","severidade":"Perigo","inicio":"2099-01-01 09:13","fim":"2099-01-01 23:59","geocodes":"3170206","encerrado":"False"},
      {"id":"14","descricao":"Tempestade","severidade":"Perigo","aviso_cor":"#F96602","inicio":"2099-01-02 00:00","fim":"2099-01-02 23:59","geocodes":"3170206","encerrado":"False"},
      {"id":"15","descricao":"Sem fim","severidade":"Perigo","inicio":"2099-01-02 00:00","fim":"","geocodes":"3170206","encerrado":"False"}
    ]}
    """;

    [Fact]
    public async Task Alertas_FiltersByMunicipalityActiveAndNotClosed_InBrasiliaTime()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AvisosJson, Encoding.UTF8, "application/json") });
        var provider = CreateProvider(handler);

        var alertas = await provider.GetAlertasAsync(3170206, CancellationToken.None);
        var outros = await provider.GetAlertasAsync(3550308, CancellationToken.None);

        Assert.Equal(["10", "14"], alertas.Select(a => a.Id));
        var tempestade = alertas[0];
        Assert.Equal(("Tempestade", "Perigo Potencial", 1, "#FFFE00"), (tempestade.Descricao, tempestade.Severidade, tempestade.Nivel, tempestade.Cor));
        Assert.Equal(new DateTimeOffset(2099, 1, 1, 9, 13, 0, TimeSpan.FromHours(-3)), tempestade.Inicio);
        Assert.Equal(new DateTimeOffset(2099, 1, 1, 23, 59, 0, TimeSpan.FromHours(-3)), tempestade.Fim);
        Assert.Equal(["Chuva entre 20 e 30 mm/h.", "Queda de galhos d'árvores."], tempestade.Riscos);
        Assert.Equal(["Não se abrigue debaixo de árvores.", "Defesa Civil (199)."], tempestade.Instrucoes);
        Assert.Equal(2, alertas[1].Nivel);
        Assert.Equal(["12"], outros.Select(a => a.Id));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(InmetClimaProvider.InmetAvisosUrl, handler.LastUrl);
    }

    [Fact]
    public async Task Alertas_ServiceFailure_ThrowsUnavailable()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<ClimaIndisponivelException>(() => provider.GetAlertasAsync(3170206, CancellationToken.None));
    }

    [Fact]
    public async Task AlertasEndpoint_ReturnsListAndValidates()
    {
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IClimaProvider>(new FakeProvider()));
        using var client = factory.CreateClient();

        using (var anonymous = await client.GetAsync("/api/clima/alertas/3170206"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await AuthenticateAsync(client);
        using var ok = await client.GetAsync("/api/clima/alertas/3170206");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()))
        {
            var alerta = json.RootElement[0];
            Assert.Equal("Tempestade", alerta.GetProperty("descricao").GetString());
            Assert.Equal(1, alerta.GetProperty("nivel").GetInt32());
            Assert.Equal("2099-01-01T09:00:00-03:00", alerta.GetProperty("inicio").GetString());
        }

        using var vazio = await client.GetAsync("/api/clima/alertas/3550308");
        Assert.Equal("[]", await vazio.Content.ReadAsStringAsync());
        using var invalido = await client.GetAsync("/api/clima/alertas/12");
        Assert.Equal(HttpStatusCode.BadRequest, invalido.StatusCode);
    }

    [Fact]
    public async Task Endpoints_RequireAuthentication()
    {
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IClimaProvider>(new FakeProvider()));
        using var client = factory.CreateClient();

        using var previsao = await client.GetAsync("/api/clima/previsao/3170206");
        using var municipios = await client.GetAsync("/api/clima/municipios?uf=MG");

        Assert.Equal(HttpStatusCode.Unauthorized, previsao.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, municipios.StatusCode);
    }

    [Fact]
    public async Task Endpoints_ReturnForecastAndValidateInput()
    {
        var fake = new FakeProvider();
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IClimaProvider>(fake));
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var ok = await client.GetAsync("/api/clima/previsao/3170206");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Uberlândia", json.RootElement.GetProperty("municipio").GetString());
            Assert.Equal("2026-12-03", json.RootElement.GetProperty("dias")[0].GetProperty("data").GetString());
        }

        using var municipios = await client.GetAsync("/api/clima/municipios?uf=mg");
        Assert.Equal(HttpStatusCode.OK, municipios.StatusCode);
        Assert.Equal("MG", fake.LastUf);

        using var semPrevisao = await client.GetAsync("/api/clima/previsao/3550308");
        Assert.Equal(HttpStatusCode.NotFound, semPrevisao.StatusCode);

        foreach (var url in new[] { "/api/clima/previsao/123", "/api/clima/previsao/9999999", "/api/clima/municipios?uf=XX", "/api/clima/municipios" })
        {
            using var invalid = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        Assert.Equal(2, fake.Calls);
    }

    [Fact]
    public async Task Endpoints_ServiceUnavailable_Returns503WithoutDetails()
    {
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IClimaProvider>(new FakeProvider { Fail = true }));
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var response = await client.GetAsync("/api/clima/previsao/3170206");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("indisponível", await response.Content.ReadAsStringAsync());
    }

    private static InmetClimaProvider CreateProvider(StubHandler handler) =>
        new(new StubFactory(handler), new MemoryCache(new MemoryCacheOptions()), NullLogger<InmetClimaProvider>.Instance);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = request.RequestUri?.ToString();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeProvider : IClimaProvider
    {
        public bool Fail { get; init; }
        public int Calls { get; private set; }
        public string? LastUf { get; private set; }

        public Task<PrevisaoClimaDto?> GetPrevisaoAsync(int codigoIbge, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new ClimaIndisponivelException("Previsão do tempo indisponível no momento.");
            return Task.FromResult(codigoIbge != 3170206 ? null : new PrevisaoClimaDto(codigoIbge, "Uberlândia", "MG", "INMET",
                [new PrevisaoDiaDto(new DateOnly(2026, 12, 3), "Quinta-Feira", "Sol", 20, 31, 40, 90, [])]));
        }

        public Task<IReadOnlyList<MunicipioClimaDto>> GetMunicipiosAsync(string uf, CancellationToken cancellationToken)
        {
            LastUf = uf;
            return Task.FromResult<IReadOnlyList<MunicipioClimaDto>>([new MunicipioClimaDto(3170206, "Uberlândia")]);
        }

        public Task<IReadOnlyList<AlertaClimaDto>> GetAlertasAsync(int codigoIbge, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new ClimaIndisponivelException("Avisos meteorológicos indisponíveis.");
            return Task.FromResult<IReadOnlyList<AlertaClimaDto>>(codigoIbge != 3170206 ? [] :
                [new AlertaClimaDto("1", "Tempestade", "Perigo Potencial", 1, "#FFFE00",
                    new DateTimeOffset(2099, 1, 1, 9, 0, 0, TimeSpan.FromHours(-3)), new DateTimeOffset(2099, 1, 1, 23, 59, 0, TimeSpan.FromHours(-3)),
                    ["Chuva forte"], ["Defesa Civil 199"])]);
        }
    }
}
