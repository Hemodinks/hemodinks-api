using HemodinksAPI.Application.Features.Noticias;

namespace HemodinksAPI.Api;

// Notícias de saúde do Painel inicial (preferência de cada usuário): qualquer usuário autenticado.
// Manchetes públicas com link para a origem, sem ClinicaId nem dado pessoal; cache no servidor e limite por usuário.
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
