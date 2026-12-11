using HemodinksAPI.Application.Features.PendenciasCirurgia;
using MediatR;

namespace HemodinksAPI.Api;

public static class PendenciasCirurgiaEndpointExtensions
{
    // #519: regras de pendencias antes da cirurgia da clinica ativa (filtro de tenant), so Administrador/SuperAdministrador.
    public static void MapPendenciasCirurgiaEndpoints(this WebApplication app)
    {
        app.MapGet("/api/pendencias-cirurgia/configuracao", async (IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new ObterPendenciasCirurgiaConfiguracaoQuery(), ct)))
            .WithTags("Dashboard")
            .WithName("ObterPendenciasCirurgiaConfiguracao")
            .WithSummary("Consultar o que conta como pendencia antes da cirurgia na clinica")
            .RequireAuthorization("Administrador");

        app.MapPut("/api/pendencias-cirurgia/configuracao", async (AtualizarPendenciasCirurgiaConfiguracaoCommand command,
                IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(command, ct)))
            .WithTags("Dashboard")
            .WithName("AtualizarPendenciasCirurgiaConfiguracao")
            .WithSummary("Alterar janela de dias e exigencia de OPME e documento antes da cirurgia")
            .RequireAuthorization("Administrador");
    }
}
