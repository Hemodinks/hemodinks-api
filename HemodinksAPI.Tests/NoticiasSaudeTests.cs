using System.Net;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Noticias;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;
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
    public void Categorizar_UsesKeywordsWithoutAccents(string texto, string[] esperado) =>
        Assert.Equal(esperado, NoticiasSaudeProvider.Categorizar(texto));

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

    private static HttpResponseMessage Ok(string xml) => new(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/rss+xml") };

    private static NoticiasSaudeProvider CreateProvider(StubHandler handler) =>
        new(new StubFactory(handler), new MemoryCache(new MemoryCacheOptions()), NullLogger<NoticiasSaudeProvider>.Instance);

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
    }
}
