using HemodinksAPI.Application.Features.Clima;

namespace HemodinksAPI.Api;

// Clima no Painel inicial (preferência de cada usuário): qualquer usuário autenticado.
// Dado público (INMET/IBGE/NOAA), sem ClinicaId nem dado pessoal; a API intermedeia com cache e limite por usuário.
public static class ClimaEndpointExtensions
{
    public const string RateLimitPolicy = "Clima";

    public static void MapClimaEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/clima")
            .WithTags("Clima")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);

        group.MapGet("/municipios", GetMunicipios)
            .WithName("GetClimaMunicipios")
            .WithSummary("Listar municipios de uma UF (IBGE) para escolher a cidade do clima");

        group.MapGet("/previsao/{codigoIbge:int}", GetPrevisao)
            .WithName("GetClimaPrevisao")
            .WithSummary("Previsao do tempo do INMET para um municipio (codigo IBGE)");

        group.MapGet("/alertas/{codigoIbge:int}", GetAlertas)
            .WithName("GetClimaAlertas")
            .WithSummary("Avisos meteorologicos ativos e futuros do INMET para um municipio (codigo IBGE)");

        group.MapGet("/condicao-atual/{codigoIbge:int}", GetCondicaoAtual)
            .WithName("GetClimaCondicaoAtual")
            .WithSummary("Temperatura medida ha pouco perto de um municipio (estacao do INMET ou aeroporto)");
    }

    private static async Task<IResult> GetCondicaoAtual(int codigoIbge, ICondicaoAtualClimaProvider provider, CancellationToken cancellationToken)
    {
        if (!ClimaRules.IsCodigoMunicipioValido(codigoIbge)) return Results.BadRequest(new { message = "Município inválido." });
        try
        {
            var condicao = await provider.GetCondicaoAtualAsync(codigoIbge, cancellationToken);
            return condicao == null ? Results.NotFound(new { message = "Sem medição recente perto deste município." }) : Results.Ok(condicao);
        }
        catch (ClimaIndisponivelException ex)
        {
            return Unavailable(ex.Message);
        }
    }

    private static async Task<IResult> GetAlertas(int codigoIbge, IClimaProvider provider, CancellationToken cancellationToken)
    {
        if (!ClimaRules.IsCodigoMunicipioValido(codigoIbge)) return Results.BadRequest(new { message = "Município inválido." });
        try
        {
            return Results.Ok(await provider.GetAlertasAsync(codigoIbge, cancellationToken));
        }
        catch (ClimaIndisponivelException ex)
        {
            return Unavailable(ex.Message);
        }
    }

    private static async Task<IResult> GetMunicipios(string? uf, IClimaProvider provider, CancellationToken cancellationToken)
    {
        var normalized = ClimaRules.NormalizeUf(uf);
        if (normalized == null) return Results.BadRequest(new { message = "UF inválida." });
        try
        {
            return Results.Ok(await provider.GetMunicipiosAsync(normalized, cancellationToken));
        }
        catch (ClimaIndisponivelException ex)
        {
            return Unavailable(ex.Message);
        }
    }

    private static async Task<IResult> GetPrevisao(int codigoIbge, IClimaProvider provider, CancellationToken cancellationToken)
    {
        if (!ClimaRules.IsCodigoMunicipioValido(codigoIbge)) return Results.BadRequest(new { message = "Município inválido." });
        try
        {
            var previsao = await provider.GetPrevisaoAsync(codigoIbge, cancellationToken);
            return previsao == null ? Results.NotFound(new { message = "Sem previsão para este município." }) : Results.Ok(previsao);
        }
        catch (ClimaIndisponivelException ex)
        {
            return Unavailable(ex.Message);
        }
    }

    private static IResult Unavailable(string message) =>
        Results.Json(new { message }, statusCode: StatusCodes.Status503ServiceUnavailable);
}
