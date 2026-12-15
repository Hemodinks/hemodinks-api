using HemodinksAPI.Application.Features.MotivosGlosa;
using MediatR;

namespace HemodinksAPI.Api;

public static class MotivoGlosaEndpointExtensions
{
    // #517: lista do campo "Motivo da glosa" no cadastro do paciente (mesmos perfis do faturamento).
    public static void MapMotivoGlosaEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/motivos-glosa")
            .WithTags("Faturamento medico")
            .RequireAuthorization();

        group.MapGet("/", async (IMediator mediator, CancellationToken cancellationToken) =>
                Results.Ok(await mediator.Send(new GetMotivosGlosaQuery(), cancellationToken)))
            .WithName("GetMotivosGlosa")
            .WithSummary("Listar motivos de glosa da clínica")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        // #542: texto padrao da carta de recurso para este motivo.
        group.MapPut("/{id:int}/justificativa-recurso", async (int id, AtualizarJustificativaRecursoCommand command, IMediator mediator, CancellationToken cancellationToken) =>
                Results.Ok(await mediator.Send(command with { Id = id }, cancellationToken)))
            .WithName("AtualizarJustificativaRecurso")
            .WithSummary("Definir a justificativa padrão da carta de recurso para o motivo")
            .RequireAuthorization("Administrador")
            .WithConfiguracaoAudit("motivo-glosa.justificativa");
    }
}
