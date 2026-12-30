using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Clima;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HemodinksAPI.Tests;

// Condição atual do clima: estação do INMET (com token) ou METAR do aeroporto (NOAA), perto do centro do município.
// Sem paralelismo: o Serilog é global, e em paralelo os logs de outra instância da API cairiam na captura do teste do token.
[Collection(ClimaLogsCollection.Name)]
public sealed class ClimaCondicaoAtualTests : ApiEndpointTestBase
{
    private const int Uberlandia = 3170206;
    private const string Token = "token-secreto-de-teste-9f3a";
    private static readonly (double Lat, double Lon) Centro = (-19.0278, -48.3317);
    private static readonly DateTimeOffset Agora = new(2026, 12, 29, 20, 30, 0, TimeSpan.Zero);

    private const string CentroideJson = """[{"id":"3170206","centroide":{"longitude":-48.3317,"latitude":-19.0278}}]""";
    private const string EstacoesJson = """
    [{"CD_ESTACAO":"A507","DC_NOME":"UBERLANDIA","SG_ESTADO":"MG","CD_SITUACAO":"Operante","VL_LATITUDE":"-18.91694443","VL_LONGITUDE":"-48.25555555"},
     {"CD_ESTACAO":"A999","DC_NOME":"DESATIVADA","SG_ESTADO":"MG","CD_SITUACAO":"Pane","VL_LATITUDE":"-19.0","VL_LONGITUDE":"-48.3"}]
    """;
    private const string InmetDadosJson = """
    [{"CD_ESTACAO":"A507","DT_MEDICAO":"2026-12-29","HR_MEDICAO":"1900","TEM_INS":"30.8","UMD_INS":"44"},
     {"CD_ESTACAO":"A507","DT_MEDICAO":"2026-12-29","HR_MEDICAO":"2000","TEM_INS":"31.6","UMD_INS":"41"},
     {"CD_ESTACAO":"A507","DT_MEDICAO":"2026-12-29","HR_MEDICAO":"2100","TEM_INS":null,"UMD_INS":null}]
    """;

    // obsTime 1798574400 = 29/12/2026 20:00 UTC; Uberaba fica a ~95 km, Araxá a ~170 km (fora do raio).
    private static string MetarJson(long obsTime = 1798574400) => $$"""
    [{"icaoId":"SBUR","obsTime":{{obsTime}},"temp":34,"dewp":17,"lat":-19.765,"lon":-47.965,"name":"Uberaba Arpt, MG, BR"},
     {"icaoId":"SBUL","obsTime":{{obsTime}},"temp":32,"dewp":19,"lat":-18.883,"lon":-48.226,"name":"Uberlandia Arpt, MG, BR"},
     {"icaoId":"SBAX","obsTime":{{obsTime}},"temp":30,"dewp":18,"lat":-19.561,"lon":-46.966,"name":"Araxa Arpt, MG, BR"}]
    """;

    [Fact]
    public void Metar_EscolheOAeroportoMaisProximoComUmidadeCalculada()
    {
        var condicao = CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro, MetarJson(), Agora);

        Assert.NotNull(condicao);
        Assert.Equal("aeroporto", condicao.Fonte);
        Assert.Equal("SBUL", condicao.Estacao);
        Assert.Equal("Uberlandia", condicao.Local);
        Assert.Equal(32m, condicao.Temperatura);
        Assert.InRange(condicao.DistanciaKm, 15m, 20m);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero), condicao.MedidoEm);
        // 32 °C com orvalho a 19 °C: cerca de 46%.
        Assert.InRange(condicao.Umidade!.Value, 44, 48);
    }

    [Fact]
    public void Metar_DescartaMedicaoVelhaForaDoRaioOuInvalida()
    {
        // 3 h atrás: descartada.
        Assert.Null(CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro, MetarJson(1798563600), Agora));
        // Só Araxá (fora dos 100 km).
        Assert.Null(CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro,
            """[{"icaoId":"SBAX","obsTime":1798574400,"temp":30,"dewp":18,"lat":-19.561,"lon":-46.966}]""", Agora));
        Assert.Null(CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro, "", Agora));
        Assert.Null(CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro, "{}", Agora));
        Assert.Null(CondicaoAtualClimaProvider.ParseMetar(Uberlandia, Centro,
            """[{"icaoId":"SBUL","obsTime":1798574400,"temp":null,"lat":-18.883,"lon":-48.226}]""", Agora));
    }

    [Fact]
    public void Inmet_UsaAUltimaHoraComTemperaturaERecusaChaveInvalida()
    {
        var medicao = CondicaoAtualClimaProvider.ParseMedicaoInmet(InmetDadosJson);

        Assert.NotNull(medicao);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero), medicao.Value.MedidoEm);
        Assert.Equal(31.6m, medicao.Value.Temperatura);
        Assert.Equal(41, medicao.Value.Umidade);
        Assert.Null(CondicaoAtualClimaProvider.ParseMedicaoInmet("CHAVE INVÁLIDA!"));
        Assert.Null(CondicaoAtualClimaProvider.ParseMedicaoInmet("[]"));
        Assert.Single(CondicaoAtualClimaProvider.ParseEstacoes(EstacoesJson));
        // Código fora do padrão do INMET (letra + 3 dígitos) não entra: ele vai no caminho da URL junto com o token.
        var estacao = """{"DC_NOME":"X","CD_SITUACAO":"Operante","VL_LATITUDE":"-19","VL_LONGITUDE":"-48","CD_ESTACAO":""";
        Assert.Empty(CondicaoAtualClimaProvider.ParseEstacoes($$"""[{{estacao}}"../x?"}, {{estacao}}"a507"}]"""));
        Assert.Equal((-19.0278, -48.3317), CondicaoAtualClimaProvider.ParseCentroide(CentroideJson));
        Assert.Null(CondicaoAtualClimaProvider.ParseCentroide("""[{"centroide":{"latitude":40,"longitude":-48}}]"""));
    }

    [Fact]
    public async Task SemToken_NaoConsultaOInmet_UsaOAeroporto_EGuardaEmMemoria()
    {
        var handler = new RoutingHandler(MetarJson());
        var provider = CreateProvider(handler, token: null);

        var primeira = await provider.GetCondicaoAtualAsync(Uberlandia, CancellationToken.None);
        var segunda = await provider.GetCondicaoAtualAsync(Uberlandia, CancellationToken.None);

        Assert.Equal("SBUL", primeira!.Estacao);
        Assert.Same(primeira, segunda);
        Assert.DoesNotContain(handler.Urls, url => url.Contains("apitempo.inmet.gov.br", StringComparison.Ordinal));
        // Centroide e METAR, uma vez cada (a segunda leitura veio da memória).
        Assert.Equal(2, handler.Urls.Count);
        Assert.Contains(handler.Urls, url => url.Contains("bbox=-20.03,-49.33,-18.03,-47.33", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ComToken_UsaAEstacaoDoInmet_EComChaveInvalidaCaiNoAeroporto()
    {
        var comDados = new RoutingHandler(MetarJson(), inmetDados: InmetDadosJson);
        var inmet = await CreateProvider(comDados, Token).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None);
        Assert.Equal("inmet", inmet!.Fonte);
        Assert.Equal("A507", inmet.Estacao);
        Assert.Equal("Uberlandia", inmet.Local);
        Assert.Equal(31.6m, inmet.Temperatura);
        Assert.Contains(comDados.Urls, url => url.EndsWith($"/A507/{Token}", StringComparison.Ordinal)
            && url.Contains("/2026-12-28/2026-12-29/", StringComparison.Ordinal));

        var chaveInvalida = new RoutingHandler(MetarJson(), inmetDados: "CHAVE INVÁLIDA!");
        var aeroporto = await CreateProvider(chaveInvalida, Token).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None);
        Assert.Equal("aeroporto", aeroporto!.Fonte);

        var inmetFora = new RoutingHandler(MetarJson(), inmetStatus: HttpStatusCode.ServiceUnavailable);
        Assert.Equal("aeroporto", (await CreateProvider(inmetFora, Token).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None))!.Fonte);
    }

    [Fact]
    public async Task SemMedicaoRecente_DevolveNull_EFalhaDoAeroportoViraIndisponivel()
    {
        Assert.Null(await CreateProvider(new RoutingHandler(MetarJson(1798563600)), null).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None));
        Assert.Null(await CreateProvider(new RoutingHandler(""), null).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None));
        await Assert.ThrowsAsync<ClimaIndisponivelException>(() =>
            CreateProvider(new RoutingHandler(MetarJson(), metarStatus: HttpStatusCode.BadGateway), null).GetCondicaoAtualAsync(Uberlandia, CancellationToken.None));
    }

    // O token vai no caminho da URL do INMET: nenhum log da API pode conter esse caminho, nem com o INMET falhando.
    [Fact]
    public async Task Endpoint_NuncaRegistraOTokenDoInmetEmLog()
    {
        var logs = new CapturingLoggerProvider();
        foreach (var inmetDados in new[] { InmetDadosJson, "CHAVE INVÁLIDA!" })
        {
            var handler = new RoutingHandler(MetarJson(DateTimeOffset.UtcNow.AddMinutes(-20).ToUnixTimeSeconds()),
                inmetDados: InmetDadosJson.Replace("2026-12-29", DateTime.UtcNow.ToString("yyyy-MM-dd"), StringComparison.Ordinal)
                    .Replace("\"2000\"", $"\"{DateTime.UtcNow.AddMinutes(-30):HH}00\"", StringComparison.Ordinal),
                inmetStatus: inmetDados == InmetDadosJson ? HttpStatusCode.OK : HttpStatusCode.InternalServerError);
            using var factory = new HemodinksApiFactory(services =>
            {
                services.AddSingleton<ILoggerProvider>(logs);
                services.Configure<ClimaOptions>(options => options.InmetToken = Token);
                services.AddHttpClient(InmetClimaProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
                services.AddHttpClient(CondicaoAtualClimaProvider.HttpClientInmetEstacoes).ConfigurePrimaryHttpMessageHandler(() => handler);
            });
            using var client = factory.CreateClient();
            await AuthenticateAsync(client);

            using var response = await client.GetAsync($"/api/clima/condicao-atual/{Uberlandia}");
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
            Assert.Contains(handler.Urls, url => url.Contains(Token, StringComparison.Ordinal));
        }

        // Os logs do client público continuam (prova de que a captura funciona); nenhum contém o token.
        Assert.Contains(logs.Messages, message => message.Contains("aviationweather.gov", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(Token, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains("/token/estacao/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Endpoint_ExigeLogin_ValidaOMunicipio_E404SemMedicao()
    {
        var fake = new FakeCondicaoProvider();
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<ICondicaoAtualClimaProvider>(fake));
        using var client = factory.CreateClient();

        using (var anonymous = await client.GetAsync($"/api/clima/condicao-atual/{Uberlandia}"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await AuthenticateAsync(client);
        using var ok = await client.GetAsync($"/api/clima/condicao-atual/{Uberlandia}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()))
        {
            Assert.Equal("aeroporto", json.RootElement.GetProperty("fonte").GetString());
            Assert.Equal("SBUL", json.RootElement.GetProperty("estacao").GetString());
            Assert.Equal(32m, json.RootElement.GetProperty("temperatura").GetDecimal());
            Assert.Equal("2026-12-29T20:00:00+00:00", json.RootElement.GetProperty("medidoEm").GetString());
        }

        using var semMedicao = await client.GetAsync("/api/clima/condicao-atual/3550308");
        Assert.Equal(HttpStatusCode.NotFound, semMedicao.StatusCode);
        using var invalido = await client.GetAsync("/api/clima/condicao-atual/12");
        Assert.Equal(HttpStatusCode.BadRequest, invalido.StatusCode);

        fake.Fail = true;
        using var indisponivel = await client.GetAsync($"/api/clima/condicao-atual/{Uberlandia}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, indisponivel.StatusCode);
        Assert.Equal(3, fake.Calls);
    }

    private static CondicaoAtualClimaProvider CreateProvider(RoutingHandler handler, string? token) =>
        new(new StubFactory(handler), new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new ClimaOptions { InmetToken = token }), NullLogger<CondicaoAtualClimaProvider>.Instance, new FixedClock(Agora));

    private sealed class RoutingHandler(
        string metar,
        string? inmetDados = null,
        HttpStatusCode inmetStatus = HttpStatusCode.OK,
        HttpStatusCode metarStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Urls.Enqueue(url);
            var (status, body) = url switch
            {
                _ when url.Contains("servicodados.ibge.gov.br", StringComparison.Ordinal) => (HttpStatusCode.OK, CentroideJson),
                _ when url.EndsWith("/estacoes/T", StringComparison.Ordinal) => (HttpStatusCode.OK, EstacoesJson),
                _ when url.Contains("/token/estacao/", StringComparison.Ordinal) => (inmetStatus, inmetDados ?? "[]"),
                _ when url.Contains("aviationweather.gov", StringComparison.Ordinal) => (metarStatus, metar),
                _ => (HttpStatusCode.NotFound, ""),
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeCondicaoProvider : ICondicaoAtualClimaProvider
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }

        public Task<CondicaoAtualClimaDto?> GetCondicaoAtualAsync(int codigoIbge, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new ClimaIndisponivelException("Medição do aeroporto indisponível.");
            return Task.FromResult(codigoIbge != Uberlandia ? null : new CondicaoAtualClimaDto(codigoIbge, "aeroporto", "SBUL", "Uberlandia",
                16.5m, new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero), 32m, 46));
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Messages);

        public void Dispose() { }

        private sealed class CapturingLogger(string category, ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue($"{category}: {formatter(state, exception)} {exception}");
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ClimaLogsCollection
{
    public const string Name = "Clima: captura de logs";
}
