using HemodinksAPI.Application.Features.Noticias;

namespace HemodinksAPI.Api;

// Notícias de saúde do Painel inicial (preferência de cada usuário): qualquer usuário autenticado.
// Manchetes públicas (e do Google Notícias) com link para a origem, sem ClinicaId nem dado pessoal; cache no servidor e limite por usuário.
public static class NoticiasSaudeEndpointExtensions
{
    public const string RateLimitPolicy = "NoticiasSaude";

    public static void MapNoticiasSaudeEndpoints(this WebApplication app)
    {
        app.MapGet("/api/noticias-saude", GetNoticias)
            .WithTags("Noticias de saude")
            .WithName("GetNoticiasSaude")
            .WithSummary("Manchetes de saude (Agencia Brasil e Ministerio da Saude) classificadas em cirurgia/hospitais e ANS/planos")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);

        // Cidade/UF vêm da preferência de Clima do usuário e o termo da busca: dado público, nunca ClinicaId.
        // O termo não vai para log (pode conter algo digitado por engano, como nome de paciente).
        app.MapGet("/api/noticias-saude/google", BuscarGoogle)
            .WithTags("Noticias de saude")
            .WithName("BuscarNoticiasGoogle")
            .WithSummary("Noticias do Google Noticias: saude na cidade do clima ou busca por termo (ultimos 30 dias)")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);
    }

    private static async Task<IResult> BuscarGoogle(
        string? cidade, string? uf, string? q, INoticiasSaudeProvider provider, CancellationToken cancellationToken)
    {
        if (!NoticiasBusca.TryCreate(cidade, uf, q, out var busca))
            return Results.BadRequest(new { message = "Busca inválida: use até 80 letras ou números, e cidade junto da UF." });
        try
        {
            return Results.Ok(await provider.BuscarGoogleNoticiasAsync(busca!, cancellationToken));
        }
        catch (NoticiasIndisponiveisException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> GetNoticias(INoticiasSaudeProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await provider.GetNoticiasAsync(cancellationToken));
        }
        catch (NoticiasIndisponiveisException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
