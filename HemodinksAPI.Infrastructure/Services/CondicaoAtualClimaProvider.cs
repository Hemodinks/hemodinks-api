using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HemodinksAPI.Application.Features.Clima;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace HemodinksAPI.Infrastructure.Services;

public sealed class ClimaOptions
{
    public const string SectionName = "Clima";

    // Token da API de estações do INMET (pedido ao INMET; gratuito). Vazio: usa só o aeroporto.
    // Vai no caminho da URL: o client dele não registra logs (ver HttpClientInmetEstacoes) e nada aqui o escreve.
    public string? InmetToken { get; set; }
}

// Temperatura medida há pouco perto do município (centro geográfico do IBGE): estação automática do INMET, quando há
// token, e senão o METAR do aeroporto mais próximo (medição oficial da Aeronáutica, republicada pela NOAA, sem chave).
// Tudo em memória (15 min); nada vai para o banco.
public sealed partial class CondicaoAtualClimaProvider(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IOptions<ClimaOptions> options,
    ILogger<CondicaoAtualClimaProvider> logger,
    TimeProvider? timeProvider = null) : ICondicaoAtualClimaProvider
{
    // Client sem logs: a URL dos dados da estação leva o token no caminho.
    public const string HttpClientInmetEstacoes = "ClimaInmetEstacoes";
    public const string IbgeCentroideUrl = "https://servicodados.ibge.gov.br/api/v3/malhas/municipios/{0}/metadados";
    public const string InmetEstacoesUrl = "https://apitempo.inmet.gov.br/estacoes/T";
    public const string InmetDadosUrl = "https://apitempo.inmet.gov.br/token/estacao/{0}/{1}/{2}/{3}";
    public const string MetarUrl = "https://aviationweather.gov/api/data/metar?bbox={0},{1},{2},{3}&format=json";
    public static readonly TimeSpan IdadeMaxima = TimeSpan.FromHours(2);
    private const double RaioEstacaoKm = 60;
    private const double RaioAeroportoKm = 100;
    // ~110 km em latitude: cobre o raio do aeroporto na busca por região.
    private const double MargemGraus = 1.0;
    private static readonly TimeSpan CondicaoTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SemCondicaoTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CentroideTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan EstacoesTtl = TimeSpan.FromHours(24);
    private const long MaxResponseBytes = 2 * 1024 * 1024;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task<CondicaoAtualClimaDto?> GetCondicaoAtualAsync(int codigoIbge, CancellationToken cancellationToken)
    {
        var key = $"clima:atual:{codigoIbge}";
        if (cache.TryGetValue(key, out CondicaoCache? cached) && cached != null) return cached.Value;

        var centro = await GetCentroideAsync(codigoIbge, cancellationToken);
        CondicaoAtualClimaDto? value = null;
        if (centro != null)
        {
            if (!string.IsNullOrWhiteSpace(options.Value.InmetToken))
                value = await TryInmetAsync(codigoIbge, centro.Value, options.Value.InmetToken.Trim(), cancellationToken);
            value ??= await GetAeroportoAsync(codigoIbge, centro.Value, cancellationToken);
        }

        cache.Set(key, new CondicaoCache(value), value == null ? SemCondicaoTtl : CondicaoTtl);
        return value;
    }

    private async Task<(double Lat, double Lon)?> GetCentroideAsync(int codigoIbge, CancellationToken cancellationToken)
    {
        var key = $"clima:centroide:{codigoIbge}";
        if (cache.TryGetValue(key, out (double Lat, double Lon)? cached)) return cached;

        var body = await GetBodyAsync(InmetClimaProvider.HttpClientName,
            string.Format(CultureInfo.InvariantCulture, IbgeCentroideUrl, codigoIbge), "Localização do município indisponível.", cancellationToken);
        var centro = body == null ? null : ParseCentroide(body);
        cache.Set(key, centro, centro == null ? SemCondicaoTtl : CentroideTtl);
        return centro;
    }

    internal static (double Lat, double Lon)? ParseCentroide(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var item = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("centroide", out var centroide)) return null;
            var lat = Number(centroide, "latitude");
            var lon = Number(centroide, "longitude");
            return lat is >= -35 and <= 6 && lon is >= -75 and <= -28 ? (lat.Value, lon.Value) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Estação automática do INMET mais próxima (até 60 km). Qualquer falha cai no aeroporto, sem registrar a URL.
    private async Task<CondicaoAtualClimaDto?> TryInmetAsync(int codigoIbge, (double Lat, double Lon) centro, string token, CancellationToken cancellationToken)
    {
        try
        {
            var estacoes = await GetEstacoesAsync(cancellationToken);
            var estacao = estacoes
                .Select(item => (item, Km: DistanciaKm(centro, (item.Lat, item.Lon))))
                .Where(item => item.Km <= RaioEstacaoKm)
                .OrderBy(item => item.Km)
                .Cast<(EstacaoInmet Estacao, double Km)?>()
                .FirstOrDefault();
            if (estacao == null) return null;

            var hoje = clock.GetUtcNow().UtcDateTime.Date;
            var url = string.Format(CultureInfo.InvariantCulture, InmetDadosUrl,
                hoje.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), hoje.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                estacao.Value.Estacao.Codigo, Uri.EscapeDataString(token));
            var body = await GetBodyAsync(HttpClientInmetEstacoes, url, null, cancellationToken);
            var medicao = body == null ? null : ParseMedicaoInmet(body);
            if (medicao == null || clock.GetUtcNow() - medicao.Value.MedidoEm > IdadeMaxima) return null;

            return new CondicaoAtualClimaDto(codigoIbge, "inmet", estacao.Value.Estacao.Codigo, estacao.Value.Estacao.Nome,
                Math.Round((decimal)estacao.Value.Km, 1), medicao.Value.MedidoEm, medicao.Value.Temperatura, medicao.Value.Umidade);
        }
        catch (ClimaIndisponivelException)
        {
            // O motivo já foi registrado só pelo tipo; segue para o aeroporto.
            return null;
        }
    }

    private async Task<IReadOnlyList<EstacaoInmet>> GetEstacoesAsync(CancellationToken cancellationToken)
    {
        const string key = "clima:inmet:estacoes";
        if (cache.TryGetValue(key, out IReadOnlyList<EstacaoInmet>? cached) && cached != null) return cached;

        var body = await GetBodyAsync(InmetClimaProvider.HttpClientName, InmetEstacoesUrl, "Estações do INMET indisponíveis.", cancellationToken);
        var estacoes = body == null ? [] : ParseEstacoes(body);
        cache.Set(key, estacoes, estacoes.Count == 0 ? SemCondicaoTtl : EstacoesTtl);
        return estacoes;
    }

    internal static IReadOnlyList<EstacaoInmet> ParseEstacoes(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            return document.RootElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object
                    && string.Equals(Text(item, "CD_SITUACAO"), "Operante", StringComparison.OrdinalIgnoreCase))
                .Select(item => (Codigo: Text(item, "CD_ESTACAO"), Nome: Text(item, "DC_NOME"), Lat: Number(item, "VL_LATITUDE"), Lon: Number(item, "VL_LONGITUDE")))
                // Só códigos como "A507": o código entra no caminho da URL junto com o token.
                .Where(item => item.Codigo != null && CodigoEstacaoValido().IsMatch(item.Codigo) && item.Lat != null && item.Lon != null)
                .Select(item => new EstacaoInmet(item.Codigo!, NomeEstacao(item.Nome ?? item.Codigo!), item.Lat!.Value, item.Lon!.Value))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // Dados horários (UTC): a última hora com temperatura. "CHAVE INVÁLIDA!" (texto, não JSON) vira null.
    internal static (DateTimeOffset MedidoEm, decimal Temperatura, int? Umidade)? ParseMedicaoInmet(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
            (DateTimeOffset MedidoEm, decimal Temperatura, int? Umidade)? ultima = null;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var temperatura = Number(item, "TEM_INS");
                if (temperatura is null or < -30 or > 55) continue;
                if (!DateTime.TryParseExact(Text(item, "DT_MEDICAO"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dia)) continue;
                var hora = Text(item, "HR_MEDICAO");
                if (hora is not { Length: 4 } || !int.TryParse(hora, NumberStyles.None, CultureInfo.InvariantCulture, out var hhmm) || hhmm / 100 > 23 || hhmm % 100 > 59) continue;
                var medidoEm = new DateTimeOffset(dia.Year, dia.Month, dia.Day, hhmm / 100, hhmm % 100, 0, TimeSpan.Zero);
                var umidade = Number(item, "UMD_INS");
                if (ultima == null || medidoEm > ultima.Value.MedidoEm)
                    ultima = (medidoEm, Math.Round((decimal)temperatura.Value, 1), umidade is >= 0 and <= 100 ? (int)Math.Round(umidade.Value) : null);
            }
            return ultima;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<CondicaoAtualClimaDto?> GetAeroportoAsync(int codigoIbge, (double Lat, double Lon) centro, CancellationToken cancellationToken)
    {
        var url = string.Format(CultureInfo.InvariantCulture, MetarUrl,
            Math.Round(centro.Lat - MargemGraus, 2), Math.Round(centro.Lon - MargemGraus, 2),
            Math.Round(centro.Lat + MargemGraus, 2), Math.Round(centro.Lon + MargemGraus, 2));
        var body = await GetBodyAsync(InmetClimaProvider.HttpClientName, url, "Medição do aeroporto indisponível.", cancellationToken);
        return body == null ? null : ParseMetar(codigoIbge, centro, body, clock.GetUtcNow());
    }

    // METAR em JSON (aviationweather.gov): o aeroporto mais próximo (até 100 km) com medição de até 2 h.
    internal static CondicaoAtualClimaDto? ParseMetar(int codigoIbge, (double Lat, double Lon) centro, string body, DateTimeOffset agora)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
            CondicaoAtualClimaDto? melhor = null;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var icao = Text(item, "icaoId");
                var temperatura = Number(item, "temp");
                var obs = Number(item, "obsTime");
                var lat = Number(item, "lat");
                var lon = Number(item, "lon");
                if (icao is not { Length: 4 } || temperatura is null or < -30 or > 55 || obs == null || lat == null || lon == null) continue;
                var medidoEm = DateTimeOffset.FromUnixTimeSeconds((long)obs.Value);
                if (agora - medidoEm > IdadeMaxima || medidoEm - agora > TimeSpan.FromMinutes(15)) continue;
                var km = DistanciaKm(centro, (lat.Value, lon.Value));
                if (km > RaioAeroportoKm || (melhor != null && (double)melhor.DistanciaKm <= km)) continue;
                melhor = new CondicaoAtualClimaDto(codigoIbge, "aeroporto", icao, NomeAeroporto(Text(item, "name"), icao),
                    Math.Round((decimal)km, 1), medidoEm, Math.Round((decimal)temperatura.Value, 1), Umidade(temperatura.Value, Number(item, "dewp")));
            }
            return melhor;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Umidade relativa pela temperatura e pelo ponto de orvalho do METAR (fórmula de Magnus).
    internal static int? Umidade(double temperatura, double? orvalho)
    {
        if (orvalho == null || orvalho > temperatura + 0.5) return null;
        static double Pressao(double t) => Math.Exp(17.625 * t / (243.04 + t));
        var valor = 100 * Pressao(orvalho.Value) / Pressao(temperatura);
        return (int)Math.Round(Math.Clamp(valor, 0, 100));
    }

    internal static double DistanciaKm((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        static double Rad(double graus) => graus * Math.PI / 180;
        var dLat = Rad(b.Lat - a.Lat);
        var dLon = Rad(b.Lon - a.Lon);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(a.Lat)) * Math.Cos(Rad(b.Lat)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * 6371 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    // "Uberlandia Arpt, MG, BR" → "Uberlandia" (a NOAA não usa acentos); sem nome, o ICAO.
    private static string NomeAeroporto(string? name, string icao)
    {
        var nome = name?.Split(',')[0].Trim();
        foreach (var sufixo in new[] { " Intl Arpt", " Intl", " Arpt", " Airport", " Ae", " Afb" })
            if (nome != null && nome.EndsWith(sufixo, StringComparison.OrdinalIgnoreCase)) nome = nome[..^sufixo.Length].Trim();
        return string.IsNullOrWhiteSpace(nome) ? icao : nome;
    }

    // "UBERLANDIA" → "Uberlandia" (o INMET usa maiúsculas sem acento).
    private static string NomeEstacao(string nome) =>
        CultureInfo.GetCultureInfo("pt-BR").TextInfo.ToTitleCase(nome.Trim().ToLowerInvariant());

    // Corpo da resposta como texto, com limite de tamanho. 404 vira null. Falha: só o tipo vai para o log, nunca a URL
    // (a do INMET leva o token); a exceção original não é encadeada para não carregar a URL adiante.
    private async Task<string?> GetBodyAsync(string clientName, string url, string? unavailableMessage, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(clientName);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new HttpRequestException("Resposta acima do limite.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) throw new HttpRequestException("Resposta acima do limite.");
                buffer.Write(chunk, 0, read);
            }
            return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or IOException) && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Serviço de clima indisponível ({ExceptionType}) ao consultar {Fonte}",
                ex.GetType().Name, clientName == HttpClientInmetEstacoes ? "estação do INMET" : "condição atual");
            throw new ClimaIndisponivelException(unavailableMessage ?? "Estação do INMET indisponível.");
        }
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        } : null;

    private static double? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    internal sealed record EstacaoInmet(string Codigo, string Nome, double Lat, double Lon);

    private sealed record CondicaoCache(CondicaoAtualClimaDto? Value);

    [GeneratedRegex("^[A-Z][0-9]{3}$")]
    private static partial Regex CodigoEstacaoValido();
}
