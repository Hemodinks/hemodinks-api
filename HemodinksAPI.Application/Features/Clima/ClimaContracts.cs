namespace HemodinksAPI.Application.Features.Clima;

// Clima no Painel inicial: previsão oficial do INMET por município (código IBGE) e lista de municípios do IBGE.
// Dado público, sem vínculo com clínica ou paciente; a API só faz de intermediária com cache.
public sealed record MunicipioClimaDto(int Codigo, string Nome);

public sealed record PrevisaoPeriodoDto(
    string Periodo,
    string Resumo,
    int? TempMin,
    int? TempMax,
    int? UmidadeMin,
    int? UmidadeMax,
    string? VentoDirecao,
    string? VentoIntensidade);

public sealed record PrevisaoDiaDto(
    DateOnly Data,
    string? DiaSemana,
    string Resumo,
    int? TempMin,
    int? TempMax,
    int? UmidadeMin,
    int? UmidadeMax,
    IReadOnlyList<PrevisaoPeriodoDto> Periodos);

public sealed record PrevisaoClimaDto(int Codigo, string Municipio, string Uf, string Fonte, IReadOnlyList<PrevisaoDiaDto> Dias);

// Aviso meteorológico oficial do INMET que inclui o município. Nivel: 1 Perigo Potencial, 2 Perigo, 3 Grande Perigo.
// Início e fim no horário de Brasília (-03:00).
public sealed record AlertaClimaDto(
    string Id,
    string Descricao,
    string Severidade,
    int Nivel,
    string Cor,
    DateTimeOffset Inicio,
    DateTimeOffset Fim,
    IReadOnlyList<string> Riscos,
    IReadOnlyList<string> Instrucoes);

public interface IClimaProvider
{
    // null quando o INMET não tem previsão para o município.
    Task<PrevisaoClimaDto?> GetPrevisaoAsync(int codigoIbge, CancellationToken cancellationToken);

    Task<IReadOnlyList<MunicipioClimaDto>> GetMunicipiosAsync(string uf, CancellationToken cancellationToken);

    // Avisos ativos ou futuros que incluem o município, por início; lista vazia quando não há.
    Task<IReadOnlyList<AlertaClimaDto>> GetAlertasAsync(int codigoIbge, CancellationToken cancellationToken);
}

// Temperatura medida há pouco perto do município, para mostrar ao lado da previsão (que só traz máxima e mínima).
// Fonte "inmet" (estação automática, só com token configurado) ou "aeroporto" (METAR oficial do aeródromo, pela NOAA).
// Estacao: código da estação do INMET (ex.: A507) ou ICAO do aeroporto (ex.: SBUL). MedidoEm em UTC.
public sealed record CondicaoAtualClimaDto(
    int Codigo,
    string Fonte,
    string Estacao,
    string Local,
    decimal DistanciaKm,
    DateTimeOffset MedidoEm,
    decimal Temperatura,
    int? Umidade);

public interface ICondicaoAtualClimaProvider
{
    // null quando não há medição recente (até 2 h) perto do município.
    Task<CondicaoAtualClimaDto?> GetCondicaoAtualAsync(int codigoIbge, CancellationToken cancellationToken);
}

// Falha ou indisponibilidade do serviço externo (INMET/IBGE); vira 503 sem detalhes.
public sealed class ClimaIndisponivelException(string message, Exception? inner = null) : Exception(message, inner);

public static class ClimaRules
{
    public static readonly IReadOnlySet<string> Ufs = new HashSet<string>(StringComparer.Ordinal)
    {
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA",
        "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO"
    };

    // Código IBGE de município: 7 dígitos, começando pelo código da UF (11 a 53).
    public static bool IsCodigoMunicipioValido(int codigo) => codigo is >= 1_100_000 and <= 5_399_999;

    public static string? NormalizeUf(string? uf)
    {
        var value = uf?.Trim().ToUpperInvariant();
        return value != null && Ufs.Contains(value) ? value : null;
    }
}
