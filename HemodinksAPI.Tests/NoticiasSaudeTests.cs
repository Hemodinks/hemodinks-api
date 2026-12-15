using System.Net;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Noticias;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

public sealed class NoticiasSaudeTests : ApiEndpointTestBase
{
    private static string Rfc1123(DateTimeOffset date) => date.ToOffset(TimeSpan.FromHours(-3)).ToString("ddd, dd MMM yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " -0300";

    private static string AgenciaRss(DateTimeOffset now) => $"""
    <?xml version="1.0" encoding="utf-8" ?>
    <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel><title>Saúde</title>
      <item><title>Hospital realiza mutirão de cirurgias eletivas</title><link>https://agenciabrasil.ebc.com.br/saude/noticia/a</link>
        <description>&lt;p&gt;&lt;img src="x.jpg" /&gt;O &lt;b&gt;mutirão&lt;/b&gt; reduz a fila &amp;amp; amplia leitos.&lt;/p&gt;</description>
        <pubDate>{Rfc1123(now.AddHours(-2))}</pubDate></item>
      <item><title>ANS aprova novas regras para planos de saúde</title><link>https://agenciabrasil.ebc.com.br/saude/noticia/b</link>
        <pubDate>{Rfc1123(now.AddHours(-5))}</pubDate></item>
      <item><title>Link perigoso</title><link>javascript:alert(1)</link><pubDate>{Rfc1123(now)}</pubDate></item>
      <item><title>Outro domínio</title><link>https://exemplo.com/x</link><pubDate>{Rfc1123(now)}</pubDate></item>
      <item><title>Antiga</title><link>https://agenciabrasil.ebc.com.br/saude/noticia/velha</link><pubDate>{Rfc1123(now.AddDays(-40))}</pubDate></item>
    </channel></rss>
    """;

    private static string MinisterioRdf(DateTimeOffset now) => $"""
    <?xml version="1.0" encoding="utf-8" ?>
    <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns="http://purl.org/rss/1.0/">
      <channel rdf:about="https://www.gov.br/saude"><title>Dezembro</title></channel>
      <item rdf:about="https://www.gov.br/saude/pt-br/assuntos/noticias/2026/dezembro/vacina">
        <title>Ministério amplia vacinação</title><link>https://www.gov.br/saude/pt-br/assuntos/noticias/2026/dezembro/vacina</link>
        <description>Campanha nacional.</description><dc:date>{now.AddHours(-1).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}</dc:date>
      </item>
      <item rdf:about="https://agenciabrasil.ebc.com.br/saude/noticia/a">
        <title>Duplicada</title><link>https://agenciabrasil.ebc.com.br/saude/noticia/a</link><dc:date>{now.AddHours(-3).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}</dc:date>
      </item>
    </rdf:RDF>
    """;

    [Fact]
    public async Task Provider_MergesSourcesSanitizesAndCategorizes()
    {
        var now = DateTimeOffset.UtcNow;
        var handler = new StubHandler(request => request.RequestUri!.Host.Contains("agenciabrasil")
            ? Ok(AgenciaRss(now))
            : request.RequestUri.AbsolutePath.Contains(NoticiasSaudeProvider.MinisterioUrl(now.ToOffset(TimeSpan.FromHours(-3))).Split("noticias/")[1].Split("/RSS")[0])
                ? Ok(MinisterioRdf(now))
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        var provider = CreateProvider(handler);

        var noticias = await provider.GetNoticiasAsync(CancellationToken.None);

        Assert.Equal(["Ministério amplia vacinação", "Hospital realiza mutirão de cirurgias eletivas", "ANS aprova novas regras para planos de saúde"],
            noticias.Select(n => n.Titulo));
        var hospital = noticias[1];
        Assert.Equal("Agência Brasil", hospital.Fonte);
        Assert.Equal("O mutirão reduz a fila & amplia leitos.", hospital.Resumo);
        Assert.Equal([NoticiaCategorias.Cirurgia], hospital.Categorias);
        Assert.Equal([NoticiaCategorias.Ans], noticias[2].Categorias);
        Assert.Equal("Ministério da Saúde", noticias[0].Fonte);
        Assert.Empty(noticias[0].Categorias);
        Assert.All(noticias, n => Assert.StartsWith("https://", n.Link));

        await provider.GetNoticiasAsync(CancellationToken.None);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Provider_OneSourceDown_KeepsOthers_AllDown_ThrowsUnavailable()
    {
        var now = DateTimeOffset.UtcNow;
        var parcial = CreateProvider(new StubHandler(request => request.RequestUri!.Host.Contains("agenciabrasil")
            ? Ok(AgenciaRss(now)) : new HttpResponseMessage(HttpStatusCode.BadGateway)));
        Assert.Equal(2, (await parcial.GetNoticiasAsync(CancellationToken.None)).Count);

        var fora = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<NoticiasIndisponiveisException>(() => fora.GetNoticiasAsync(CancellationToken.None));
    }

    [Fact]
    public void ParseFeed_RejectsDtdAndExternalEntities()
    {
        const string xxe = """<?xml version="1.0"?><!DOCTYPE r [<!ENTITY x SYSTEM "file:///etc/passwd">]><rss><channel><item><title>&x;</title></item></channel></rss>""";
        Assert.Throws<System.Xml.XmlException>(() => NoticiasSaudeProvider.ParseFeed(new MemoryStream(Encoding.UTF8.GetBytes(xxe)), "x"));
    }

    [Theory]
    [InlineData(2026, 3, "https://www.gov.br/saude/pt-br/assuntos/noticias/2026/marco/RSS")]
    [InlineData(2026, 12, "https://www.gov.br/saude/pt-br/assuntos/noticias/2026/dezembro/RSS")]
    public void MinisterioUrl_UsesPortugueseMonthSlug(int year, int month, string expected) =>
        Assert.Equal(expected, NoticiasSaudeProvider.MinisterioUrl(new DateTimeOffset(year, month, 10, 12, 0, 0, TimeSpan.FromHours(-3))));

    [Theory]
    [InlineData("Transplantes de rim batem recorde", new[] { "cirurgia" })]
    [InlineData("Reajuste dos planos de saúde individuais", new[] { "ans" })]
    [InlineData("A ANS e os hospitais da rede", new[] { "cirurgia", "ans" })]
    [InlineData("Campanha de vacinação", new string[0])]
    [InlineData("Transação bancária", new string[0])]
    [InlineData("Saúde destina R$ 1 milhão para ações emergenciais em Santarém", new string[0])]
    [InlineData("Plano de utilidade pública para a cidade", new string[0])]
    [InlineData("Pacientes aguardam vaga de UTI; emergência lotada", new[] { "cirurgia" })]
    [InlineData("Pronto-socorro amplia atendimento", new[] { "cirurgia" })]
    [InlineData("Operadoras e a ANS: novas regras", new[] { "ans" })]
    [InlineData("Transações e ansiedade no fim do ano", new string[0])]
    public void Categorizar_UsesKeywordsWithoutAccents(string texto, string[] esperado) =>
        Assert.Equal(esperado, NoticiasSaudeProvider.Categorizar(texto));

    [Fact]
    public void ParseFeed_CategorizesByTitleAndDropsRelatedNewsFromSummary()
    {
        var now = DateTimeOffset.UtcNow;
        var rss = $"""
        <rss version="2.0"><channel>
          <item><title>Papai Noel dos Correios visita crianças em tratamento no Inca</title><link>https://agenciabrasil.ebc.com.br/saude/noticia/noel</link>
            <description>&lt;p&gt;A visita ocorreu na unidade pediátrica do Hospital do Câncer.&lt;/p&gt;&lt;p&gt;Notícias relacionadas: Cirurgias eletivas batem recorde.&lt;/p&gt;</description>
            <pubDate>{Rfc1123(now)}</pubDate></item>
        </channel></rss>
        """;

        var noticia = Assert.Single(NoticiasSaudeProvider.ParseFeed(new MemoryStream(Encoding.UTF8.GetBytes(rss)), "Agência Brasil"));

        Assert.Empty(noticia.Categorias);
        Assert.Equal("A visita ocorreu na unidade pediátrica do Hospital do Câncer.", noticia.Resumo);
    }

    [Fact]
    public async Task Endpoint_RequiresAuthentication_ReturnsList_And503WhenDown()
    {
        using (var factory = new HemodinksApiFactory(services => services.AddSingleton<INoticiasSaudeProvider>(new FakeProvider())))
        {
            using var client = factory.CreateClient();
            using (var anonymous = await client.GetAsync("/api/noticias-saude"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            await AuthenticateAsync(client);
            using var ok = await client.GetAsync("/api/noticias-saude");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal("Hospital amplia cirurgias", json.RootElement[0].GetProperty("titulo").GetString());
            Assert.Equal("cirurgia", json.RootElement[0].GetProperty("categorias")[0].GetString());
        }

        using (var factory = new HemodinksApiFactory(services => services.AddSingleton<INoticiasSaudeProvider>(new FakeProvider { Fail = true })))
        {
            using var client = factory.CreateClient();
            await AuthenticateAsync(client);
            using var down = await client.GetAsync("/api/noticias-saude");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        }
    }

    private static string GoogleRss(DateTimeOffset now) => $"""
    <?xml version="1.0" encoding="UTF-8"?>
    <rss version="2.0"><channel><title>Google Notícias</title>
      <item><title>Hospital de Recife amplia cirurgias - Jornal do Commercio</title>
        <link>https://news.google.com/rss/articles/abc?oc=5</link><pubDate>{now.AddHours(-2):R}</pubDate>
        <description>&lt;a href="https://news.google.com/rss/articles/abc"&gt;Hospital&lt;/a&gt;</description>
        <source url="https://jc.uol.com.br">Jornal do Commercio</source></item>
      <item><title>Mesmo título - Outro veículo</title><link>https://news.google.com/rss/articles/d1</link><pubDate>{now.AddHours(-3):R}</pubDate>
        <source url="https://x">Outro veículo</source></item>
      <item><title>Mesmo título - Outro veículo</title><link>https://news.google.com/rss/articles/d2</link><pubDate>{now.AddHours(-4):R}</pubDate>
        <source url="https://x">Outro veículo</source></item>
      <item><title>Fora do Google</title><link>https://exemplo.com/a</link><pubDate>{now:R}</pubDate></item>
      <item><title>Sem https</title><link>http://news.google.com/rss/articles/x</link><pubDate>{now:R}</pubDate></item>
      <item><title>Antiga</title><link>https://news.google.com/rss/articles/old</link><pubDate>{now.AddDays(-45):R}</pubDate></item>
    </channel></rss>
    """;

    [Fact]
    public async Task Google_ParsesPublisherFiltersLinksDeduplicatesAndCaches()
    {
        var now = DateTimeOffset.UtcNow;
        Uri? pedido = null;
        var handler = new StubHandler(request => { pedido = request.RequestUri; return Ok(GoogleRss(now)); });
        var provider = CreateProvider(handler);
        var busca = new NoticiasBusca("Recife", "PE", null);

        var noticias = await provider.BuscarGoogleNoticiasAsync(busca, CancellationToken.None);

        Assert.Equal(["Hospital de Recife amplia cirurgias", "Mesmo título"], noticias.Select(n => n.Titulo));
        Assert.Equal("Jornal do Commercio", noticias[0].Fonte);
        Assert.Null(noticias[0].Resumo);
        Assert.Equal([NoticiaCategorias.Cirurgia], noticias[0].Categorias);
        Assert.All(noticias, n => Assert.StartsWith("https://news.google.com/", n.Link));
        Assert.Equal("news.google.com", pedido!.Host);
        Assert.Contains("q=sa%C3%BAde%20%22Recife%22%20when%3A30d", pedido.Query);

        await provider.BuscarGoogleNoticiasAsync(busca, CancellationToken.None);
        Assert.Equal(1, handler.Calls);

        var fora = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)));
        await Assert.ThrowsAsync<NoticiasIndisponiveisException>(() => fora.BuscarGoogleNoticiasAsync(busca, CancellationToken.None));
    }

    // #510: a chave vem do termo digitado; o cache próprio das notícias tem teto e segue servindo além dele.
    [Fact]
    public async Task Google_CacheHasEntryCeilingAndKeepsServingBeyondIt()
    {
        var now = DateTimeOffset.UtcNow;
        var handler = new StubHandler(_ => Ok(GoogleRss(now)));
        using var cache = NoticiasSaudeProvider.CriarCache();
        var provider = new NoticiasSaudeProvider(new StubFactory(handler), cache, NullLogger<NoticiasSaudeProvider>.Instance);
        var total = NoticiasSaudeProvider.MaxEntradasCache + 50;

        for (var i = 0; i < total; i++)
        {
            Assert.NotEmpty(await provider.BuscarGoogleNoticiasAsync(new NoticiasBusca(null, null, $"termo {i}"), CancellationToken.None));
        }

        Assert.Equal(total, handler.Calls);
        Assert.InRange(cache.Count, 1, NoticiasSaudeProvider.MaxEntradasCache);
    }

    [Fact]
    public void GoogleUrl_UsesTermAndQuotedCity()
    {
        Assert.Equal("https://news.google.com/rss/search?q=dengue%20%22S%C3%A3o%20Paulo%22%20when%3A30d&hl=pt-BR&gl=BR&ceid=BR:pt-419",
            NoticiasSaudeProvider.GoogleUrl(new NoticiasBusca("São Paulo", "SP", "dengue")));
        Assert.Equal("https://news.google.com/rss/search?q=planos%20de%20sa%C3%BAde%20when%3A30d&hl=pt-BR&gl=BR&ceid=BR:pt-419",
            NoticiasSaudeProvider.GoogleUrl(new NoticiasBusca(null, null, "planos de saúde")));
    }

    [Theory]
    [InlineData("Recife", null, null)]
    [InlineData(null, "PE", null)]
    [InlineData("Recife", "P1", null)]
    [InlineData(null, null, "a")]
    [InlineData(null, null, "site:exemplo.com")]
    [InlineData(null, null, "\"frase\" OR x")]
    [InlineData("Recife\" OR \"x", "PE", null)]
    [InlineData(null, null, "-cirurgia")]
    public void Busca_RejectsInvalidOrOperatorInput(string? cidade, string? uf, string? termo) =>
        Assert.False(NoticiasBusca.TryCreate(cidade, uf, termo, out _));

    [Fact]
    public void Busca_NormalizesAndLimitsLength()
    {
        Assert.True(NoticiasBusca.TryCreate("  Santa   Bárbara d'Oeste ", "sp", "  vacina  dengue ", out var busca));
        Assert.Equal(new NoticiasBusca("Santa Bárbara d'Oeste", "SP", "vacina dengue"), busca);
        Assert.True(NoticiasBusca.TryCreate(null, null, null, out var vazia));
        Assert.Equal(new NoticiasBusca(null, null, null), vazia);
        Assert.False(NoticiasBusca.TryCreate(null, null, new string('a', 81), out _));
    }

    [Fact]
    public async Task GoogleEndpoint_RequiresAuthentication_ValidatesInput_And503WhenDown()
    {
        using (var factory = new HemodinksApiFactory(services => services.AddSingleton<INoticiasSaudeProvider>(new FakeProvider())))
        {
            using var client = factory.CreateClient();
            using (var anonymous = await client.GetAsync("/api/noticias-saude/google?cidade=Recife&uf=PE"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            await AuthenticateAsync(client);
            using (var invalida = await client.GetAsync("/api/noticias-saude/google?q=site%3Ax.com"))
                Assert.Equal(HttpStatusCode.BadRequest, invalida.StatusCode);
            using var ok = await client.GetAsync("/api/noticias-saude/google?cidade=Recife&uf=PE&q=dengue");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal("dengue em Recife/PE", json.RootElement[0].GetProperty("titulo").GetString());
        }

        using (var factory = new HemodinksApiFactory(services => services.AddSingleton<INoticiasSaudeProvider>(new FakeProvider { Fail = true })))
        {
            using var client = factory.CreateClient();
            await AuthenticateAsync(client);
            using var down = await client.GetAsync("/api/noticias-saude/google");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        }
    }

    private static HttpResponseMessage Ok(string xml) => new(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/rss+xml") };

    private static NoticiasSaudeProvider CreateProvider(StubHandler handler) =>
        new(new StubFactory(handler), NoticiasSaudeProvider.CriarCache(), NullLogger<NoticiasSaudeProvider>.Instance);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeProvider : INoticiasSaudeProvider
    {
        public bool Fail { get; init; }

        public Task<IReadOnlyList<NoticiaSaudeDto>> GetNoticiasAsync(CancellationToken cancellationToken) => Fail
            ? throw new NoticiasIndisponiveisException("Notícias de saúde indisponíveis no momento.")
            : Task.FromResult<IReadOnlyList<NoticiaSaudeDto>>([new NoticiaSaudeDto("Hospital amplia cirurgias",
                "https://agenciabrasil.ebc.com.br/saude/noticia/a", "Agência Brasil", DateTimeOffset.UtcNow, null, ["cirurgia"])]);

        public Task<IReadOnlyList<NoticiaSaudeDto>> BuscarGoogleNoticiasAsync(NoticiasBusca busca, CancellationToken cancellationToken) => Fail
            ? throw new NoticiasIndisponiveisException("Notícias indisponíveis no momento.")
            : Task.FromResult<IReadOnlyList<NoticiaSaudeDto>>([new NoticiaSaudeDto($"{busca.Termo} em {busca.Cidade}/{busca.Uf}",
                "https://news.google.com/rss/articles/a", "Jornal", DateTimeOffset.UtcNow, null, [])]);
    }
}
