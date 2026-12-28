using HemodinksAPI.Application.Features.RegistrosEnvio;
using MediatR;

namespace HemodinksAPI.Api;

public static class RegistrosEnvioEndpointExtensions
{
    // Log de envios (Opções → Envios de e-mail e notificações): só Administrador/SuperAdministrador e sempre restrito
    // à clínica ativa (filtro de tenant). Traz nome e e-mail de destinatários: resposta sem cache.
    public static void MapRegistrosEnvioEndpoints(this WebApplication app)
    {
        app.MapGet("/api/registros-envio", async (int? page, int? pageSize, [AsParameters] RegistrosEnvioFiltros filtros,
                HttpContext httpContext, IMediator mediator, CancellationToken ct) =>
            {
                httpContext.Response.Headers.CacheControl = "no-store";
                return Results.Ok(await mediator.Send(new ListarRegistrosEnvioQuery(page ?? 1, pageSize ?? 20, filtros), ct));
            })
            .WithTags("Registros de envio")
            .WithName("ListarRegistrosEnvio")
            .WithSummary("Listar envios de e-mail e notificacoes da clinica")
            .RequireAuthorization("Administrador");

        app.MapGet("/api/registros-envio/resumo", async (int? dias, HttpContext httpContext, IMediator mediator, CancellationToken ct) =>
            {
                httpContext.Response.Headers.CacheControl = "no-store";
                return Results.Ok(await mediator.Send(new ResumoRegistrosEnvioQuery(dias ?? 7), ct));
            })
            .WithTags("Registros de envio")
            .WithName("ResumoRegistrosEnvio")
            .WithSummary("Resumo dos envios da clinica por situacao")
            .RequireAuthorization("Administrador");
    }
}
