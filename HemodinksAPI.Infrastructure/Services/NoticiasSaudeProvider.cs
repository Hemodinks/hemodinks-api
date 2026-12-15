using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using HemodinksAPI.Application.Features.Noticias;
using Microsoft.Extensions.Caching.Memory;

namespace HemodinksAPI.Infrastructure.Services;

// Manchetes de saúde de fontes públicas e gratuitas: Agência Brasil (editoria Saúde, RSS 2.0) e Ministério da Saúde
// (RSS 1.0 das pastas do mês atual e anterior em gov.br). Só título, data, link e um resumo curto; o texto fica na origem.
// Google Notícias (RSS de busca, sem chave): notícias locais pela cidade do Clima e busca por termo; só título, veículo e link.
public sealed partial class NoticiasSaudeProvider(IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<NoticiasSaudeProvider> logger)
    : INoticiasSaudeProvider
{
    public const string HttpClientName = "NoticiasSaude";
    public const string AgenciaBrasilUrl = "https://agenciabrasil.ebc.com.br/rss/saude/feed.xml";
    public const string MinisterioUrlFormat = "https://www.gov.br/saude/pt-br/assuntos/noticias/{0}/{1}/RSS";
    public const string GoogleNoticiasUrl = "https://news.google.com/rss/search";
    private const string GoogleHost = "news.google.com";
    private const string CacheKey = "noticias:saude";
    // #510: a chave da busca vem do termo digitado; o cache próprio tem teto de entradas (cada uma conta 1).
    public const int MaxEntradasCache = 200;
    private const int MaxItens = 30;
    private const int MaxResumo = 220;
    private const long MaxResponseBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
    private static readonly MemoryCacheEntryOptions CacheEntry = new() { AbsoluteExpirationRelativeToNow = CacheTtl, Size = 1 };
    private static readonly TimeSpan JanelaDias = TimeSpan.FromDays(30);
    private static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);
    private static readonly string[] Meses =
        ["janeiro", "fevereiro", "marco", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];
    private static readonly HashSet<string> HostsPermitidos = new(StringComparer.OrdinalIgnoreCase) { "agenciabrasil.ebc.com.br", "www.gov.br" };

    // Termos (sem acento, minúsculas) que classificam a manchete. Radicais valem no início de uma palavra
    // ("cirurg" pega "cirurgias"); palavras só valem inteiras ("emergencia" não pega "emergenciais").
    private static readonly string[] RadicaisCirurgia =
        ["cirurg", "hospita", "anestes", "transplant", "ortoped", "cardiolog", "oncolog", "leito", "protese", "opme",
         "marcapasso", "procedimento", "fila de espera", "pronto socorro"];
    private static readonly string[] PalavrasCirurgia = ["uti", "utis", "cancer", "emergencia", "emergencias", "trauma", "traumas"];
    private static readonly string[] RadicaisAns =
        ["agencia nacional de saude suplementar", "plano de saude", "planos de saude", "saude suplementar",
         "operadora", "beneficiario", "rol de procedimentos", "reajuste"];
    private static readonly string[] PalavrasAns = ["ans"];

    public async Task<IReadOnlyList<NoticiaSaudeDto>> GetNoticiasAsync(CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey, out IReadOnlyList<NoticiaSaudeDto>? cached) && cached != null) return cached;

        var agora = DateTimeOffset.UtcNow.ToOffset(Brasilia);
        var anterior = agora.AddMonths(-1);
        var fontes = new (string Url, string Fonte)[]
        {
            (AgenciaBrasilUrl, "Agência Brasil"),
            (MinisterioUrl(agora), "Ministério da Saúde"),
            (MinisterioUrl(anterior), "Ministério da Saúde"),
        };

        var resultados = await Task.WhenAll(fontes.Select(fonte =>
            LerFonteAsync(fonte.Url, fonte.Fonte, stream => ParseFeed(stream, fonte.Fonte), cancellationToken)));
        if (resultados.All(r => r == null)) throw new NoticiasIndisponiveisException("Notícias de saúde indisponíveis no momento.");

        var limite = DateTimeOffset.UtcNow - JanelaDias;
        var noticias = resultados.Where(r => r != null).SelectMany(r => r!)
            .Where(n => n.PublicadoEm >= limite)
            .GroupBy(n => n.Link, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(n => n.PublicadoEm)
            .Take(MaxItens)
            .ToList();

        cache.Set(CacheKey, (IReadOnlyList<NoticiaSaudeDto>)noticias, CacheEntry);
        return noticias;
    }

    public async Task<IReadOnlyList<NoticiaSaudeDto>> BuscarGoogleNoticiasAsync(NoticiasBusca busca, CancellationToken cancellationToken)
    {
        var url = GoogleUrl(busca);
        var cacheKey = $"noticias:google:{Normalizar(url)}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<NoticiaSaudeDto>? cached) && cached != null) return cached;

        var itens = await LerFonteAsync(url, "Google Notícias", ParseGoogleNoticias, cancellationToken)
            ?? throw new NoticiasIndisponiveisException("Notícias indisponíveis no momento.");
        var limite = DateTimeOffset.UtcNow - JanelaDias;
        var noticias = itens.Where(n => n.PublicadoEm >= limite)
            .GroupBy(n => n.Titulo, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(n => n.PublicadoEm)
            .Take(MaxItens)
            .ToList();

        cache.Set(cacheKey, (IReadOnlyList<NoticiaSaudeDto>)noticias, CacheEntry);
        return noticias;
    }

    // Cache só das notícias, separado do IMemoryCache compartilhado (que segue sem limite para CBHPM e afins).
    public static MemoryCache CriarCache() => new(new MemoryCacheOptions { SizeLimit = MaxEntradasCache });

    // Sem termo: "saúde"; com cidade, o nome entre aspas restringe à cidade. Só pt-BR e últimos 30 dias.
    internal static string GoogleUrl(NoticiasBusca busca)
    {
        var consulta = busca.Termo ?? "saúde";
        if (busca.Cidade != null) consulta += $" \"{busca.Cidade}\"";
        consulta += " when:30d";
        return $"{GoogleNoticiasUrl}?q={Uri.EscapeDataString(consulta)}&hl=pt-BR&gl=BR&ceid=BR:pt-419";
    }

    internal static string MinisterioUrl(DateTimeOffset data) =>
        string.Format(CultureInfo.InvariantCulture, MinisterioUrlFormat, data.Year, Meses[data.Month - 1]);

    // null quando a fonte falha (as demais seguem); lista vazia quando responde sem itens.
    private async Task<IReadOnlyList<NoticiaSaudeDto>?> LerFonteAsync(
        string url, string fonte, Func<Stream, IReadOnlyList<NoticiaSaudeDto>> parse, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return [];
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxResponseBytes) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            return parse(buffer);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or XmlException) && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Fonte de notícias de saúde indisponível ({Fonte}, {ExceptionType})", fonte, ex.GetType().Name);
            return null;
        }
    }

    // RSS 2.0 e RSS 1.0 (RDF): procura <item> em qualquer namespace. Sem DTD nem entidades externas (XXE).
    internal static IReadOnlyList<NoticiaSaudeDto> ParseFeed(Stream xml, string fonte)
    {
        var result = new List<NoticiaSaudeDto>();
        foreach (var item in Itens(xml))
        {
            var titulo = Limpar(Child(item, "title"));
            var link = Child(item, "link")?.Trim();
            var data = ParseData(Child(item, "pubDate") ?? Child(item, "date"));
            if (string.IsNullOrWhiteSpace(titulo) || data == null || !LinkPermitido(link)) continue;

            var resumo = Resumo(Child(item, "description"));
            // Só o título classifica: o resumo cita lugares e assuntos de passagem (ex.: "Hospital do Câncer").
            result.Add(new NoticiaSaudeDto(titulo, link!, fonte, data.Value, resumo, Categorizar(titulo)));
        }
        return result;
    }

    // Título "Manchete - Veículo": o veículo vira a fonte e sai do título. A descrição só repete o título (sem resumo).
    internal static IReadOnlyList<NoticiaSaudeDto> ParseGoogleNoticias(Stream xml)
    {
        var result = new List<NoticiaSaudeDto>();
        foreach (var item in Itens(xml))
        {
            var titulo = Limpar(Child(item, "title"));
            var link = Child(item, "link")?.Trim();
            var data = ParseData(Child(item, "pubDate"));
            var veiculo = Limpar(Child(item, "source"));
            if (veiculo.Length > 0 && titulo.EndsWith($" - {veiculo}", StringComparison.Ordinal)) titulo = titulo[..^(veiculo.Length + 3)].TrimEnd();
            if (string.IsNullOrWhiteSpace(titulo) || data == null || !LinkPermitido(link, GoogleHost)) continue;

            var fonte = veiculo.Length is > 0 and <= 80 ? veiculo : "Google Notícias";
            result.Add(new NoticiaSaudeDto(titulo, link!, fonte, data.Value, null, Categorizar(titulo)));
        }
        return result;
    }

    private static IEnumerable<XElement> Itens(Stream xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxResponseBytes,
            IgnoreComments = true,
        };
        using var reader = XmlReader.Create(xml, settings);
        var document = XDocument.Load(reader);
        return document.Descendants().Where(e => e.Name.LocalName == "item").ToList();
    }

    internal static IReadOnlyList<string> Categorizar(string texto)
    {
        var normalizado = $" {NaoAlfanumerico().Replace(Normalizar(texto), " ").Trim()} ";
        bool Tem(string[] radicais, string[] palavras) =>
            radicais.Any(r => normalizado.Contains($" {r}", StringComparison.Ordinal))
            || palavras.Any(p => normalizado.Contains($" {p} ", StringComparison.Ordinal));
        var categorias = new List<string>(2);
        if (Tem(RadicaisCirurgia, PalavrasCirurgia)) categorias.Add(NoticiaCategorias.Cirurgia);
        if (Tem(RadicaisAns, PalavrasAns)) categorias.Add(NoticiaCategorias.Ans);
        return categorias;
    }

    private static string? Child(XElement item, string localName) =>
        item.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;

    // Só links https das fontes conhecidas: nada de javascript:, data: ou domínios de terceiros.
    private static bool LinkPermitido(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && HostsPermitidos.Contains(uri.Host);

    private static bool LinkPermitido(string? link, string host) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset? ParseData(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = OffsetSemDoisPontos().Replace(value.Trim(), "$1:$2");
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var data) ? data : null;
    }

    private static string? Resumo(string? html)
    {
        var texto = Limpar(html);
        // A Agência Brasil emenda links de outras matérias ("Notícias relacionadas: ...") no meio da descrição.
        var relacionadas = texto.IndexOf("Notícias relacionadas", StringComparison.OrdinalIgnoreCase);
        if (relacionadas >= 0) texto = texto[..relacionadas].TrimEnd();
        if (string.IsNullOrEmpty(texto)) return null;
        if (texto.Length <= MaxResumo) return texto;
        var corte = texto.LastIndexOf(' ', MaxResumo);
        return texto[..(corte > 120 ? corte : MaxResumo)].TrimEnd(',', ';', '.', ' ') + "…";
    }

    // Texto puro: sem tags, entidades decodificadas e espaços normalizados.
    private static string Limpar(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var semTags = Tags().Replace(value, " ");
        return Espacos().Replace(WebUtility.HtmlDecode(semTags), " ").Trim();
    }

    private static string Normalizar(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        return builder.ToString();
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacos();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NaoAlfanumerico();

    // "Fri, 04 Dec 2026 09:16:00 -0300" → "-03:00", que o parser entende.
    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")]
    private static partial Regex OffsetSemDoisPontos();
}
