using System.Globalization;
using System.Net;
using System.Text.Json;
using HemodinksAPI.Application.Features.Clima;
using Microsoft.Extensions.Caching.Memory;

namespace HemodinksAPI.Infrastructure.Services;

// Previsão oficial do INMET (mesma fonte pública do portal inmet.gov.br, sem chave) e municípios do IBGE.
// Cache em memória por município/UF: todos os usuários compartilham a mesma consulta e o painel não depende
// da disponibilidade do serviço externo a cada acesso.
public sealed class InmetClimaProvider(IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<InmetClimaProvider> logger)
    : IClimaProvider
{
    public const string HttpClientName = "Clima";
    public const string InmetPrevisaoUrl = "https://apiprevmet3.inmet.gov.br/previsao/";
    public const string IbgeMunicipiosUrl = "https://servicodados.ibge.gov.br/api/v1/localidades/estados/{0}/municipios?orderBy=nome";
    private const int MaxDias = 3;
    private static readonly TimeSpan PrevisaoTtl = TimeSpan.FromMinutes(30);
    // "Sem previsão" fica pouco tempo: códigos inexistentes não podem lotar a memória.
    private static readonly TimeSpan SemPrevisaoTtl = TimeSpan.FromMinutes(2);
    // Respostas reais ficam abaixo de 400 KB; acima disso algo está errado no caminho.
    private const long MaxResponseBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan MunicipiosTtl = TimeSpan.FromHours(24);
    private static readonly string[] OrdemPeriodos = ["manha", "tarde", "noite"];

    public async Task<PrevisaoClimaDto?> GetPrevisaoAsync(int codigoIbge, CancellationToken cancellationToken)
    {
        var key = $"clima:previsao:{codigoIbge}";
        if (cache.TryGetValue(key, out PrevisaoCache? cached) && cached != null) return cached.Value;

        using var document = await GetJsonAsync(InmetPrevisaoUrl + codigoIbge.ToString(CultureInfo.InvariantCulture), cancellationToken);
        var value = document == null ? null : ParsePrevisao(codigoIbge, document.RootElement);
        cache.Set(key, new PrevisaoCache(value), value == null ? SemPrevisaoTtl : PrevisaoTtl);
        return value;
    }

    public async Task<IReadOnlyList<MunicipioClimaDto>> GetMunicipiosAsync(string uf, CancellationToken cancellationToken)
    {
        var key = $"clima:municipios:{uf}";
        if (cache.TryGetValue(key, out IReadOnlyList<MunicipioClimaDto>? cached) && cached != null) return cached;

        using var document = await GetJsonAsync(string.Format(CultureInfo.InvariantCulture, IbgeMunicipiosUrl, uf), cancellationToken);
        if (document == null || document.RootElement.ValueKind != JsonValueKind.Array)
            throw new ClimaIndisponivelException("Lista de municípios indisponível.");

        var municipios = document.RootElement.EnumerateArray()
            .Select(item => (
                Codigo: item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id)
                    && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var codigo) ? codigo : 0,
                Nome: item.ValueKind == JsonValueKind.Object && item.TryGetProperty("nome", out var nome)
                    && nome.ValueKind == JsonValueKind.String ? nome.GetString() : null))
            .Where(item => ClimaRules.IsCodigoMunicipioValido(item.Codigo) && !string.IsNullOrWhiteSpace(item.Nome))
            .Select(item => new MunicipioClimaDto(item.Codigo, item.Nome!.Trim()))
            .ToList();
        if (municipios.Count == 0) throw new ClimaIndisponivelException("Lista de municípios indisponível.");

        cache.Set(key, (IReadOnlyList<MunicipioClimaDto>)municipios, MunicipiosTtl);
        return municipios;
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new ClimaIndisponivelException("Resposta do serviço de clima acima do limite.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                    throw new ClimaIndisponivelException("Resposta do serviço de clima acima do limite.");
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            return await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or JsonException) && !cancellationToken.IsCancellationRequested)
        {
            // Só o tipo: a URL é pública, mas não há o que ganhar registrando o corpo da resposta.
            logger.LogWarning("Serviço de clima indisponível ({ExceptionType})", ex.GetType().Name);
            throw new ClimaIndisponivelException("Previsão do tempo indisponível no momento.", ex);
        }
    }

    internal static PrevisaoClimaDto? ParsePrevisao(int codigoIbge, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(codigoIbge.ToString(CultureInfo.InvariantCulture), out var municipio)
            || municipio.ValueKind != JsonValueKind.Object) return null;

        string? nome = null, uf = null;
        var dias = new List<PrevisaoDiaDto>();
        foreach (var dia in municipio.EnumerateObject())
        {
            if (!DateOnly.TryParseExact(dia.Name, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var data)
                || dia.Value.ValueKind != JsonValueKind.Object) continue;

            var periodos = OrdemPeriodos
                .Where(periodo => dia.Value.TryGetProperty(periodo, out var item) && item.ValueKind == JsonValueKind.Object)
                .Select(periodo => ParsePeriodo(periodo, dia.Value.GetProperty(periodo)))
                .ToList();
            var principal = periodos.Count > 0
                ? dia.Value.TryGetProperty("tarde", out var tarde) ? tarde : dia.Value.GetProperty(periodos[0].Periodo)
                : dia.Value;
            nome ??= Text(principal, "entidade");
            uf ??= Text(principal, "uf");

            var resumoDia = periodos.Count > 0 ? periodos.FirstOrDefault(p => p.Periodo == "tarde")?.Resumo ?? periodos[0].Resumo : Text(dia.Value, "resumo") ?? "";
            dias.Add(new PrevisaoDiaDto(
                data,
                Text(principal, "dia_semana"),
                resumoDia,
                periodos.Count > 0 ? Min(periodos.Select(p => p.TempMin)) : Number(dia.Value, "temp_min"),
                periodos.Count > 0 ? Max(periodos.Select(p => p.TempMax)) : Number(dia.Value, "temp_max"),
                periodos.Count > 0 ? Min(periodos.Select(p => p.UmidadeMin)) : Number(dia.Value, "umidade_min"),
                periodos.Count > 0 ? Max(periodos.Select(p => p.UmidadeMax)) : Number(dia.Value, "umidade_max"),
                periodos));
        }

        if (dias.Count == 0) return null;
        return new PrevisaoClimaDto(codigoIbge, nome ?? "", uf ?? "", "INMET", dias.OrderBy(d => d.Data).Take(MaxDias).ToList());
    }

    private static PrevisaoPeriodoDto ParsePeriodo(string periodo, JsonElement item) => new(
        periodo,
        Text(item, "resumo") ?? "",
        Number(item, "temp_min"),
        Number(item, "temp_max"),
        Number(item, "umidade_min"),
        Number(item, "umidade_max"),
        Text(item, "dir_vento"),
        Text(item, "int_vento"));

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    // O INMET manda números ora como número, ora como texto.
    private static int? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return (int)Math.Round(number);
        return value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                ? (int)Math.Round(parsed)
                : null;
    }

    // Enumerable.Min/Max de int? ignoram nulos e devolvem null quando todos são nulos.
    private static int? Min(IEnumerable<int?> values) => values.Min();
    private static int? Max(IEnumerable<int?> values) => values.Max();

    private sealed record PrevisaoCache(PrevisaoClimaDto? Value);
}
