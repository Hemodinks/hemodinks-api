using System.Security.Claims;
using HemodinksAPI.Application.Features.Licencas;
using HemodinksAPI.Application.Features.CartasRecursoGlosa;
using MediatR;

namespace HemodinksAPI.Api;

public static partial class PacienteEndpointExtensions
{
    // #542: carta de recurso de glosa. O PDF e montado no front; o POST so registra a geracao na trilha, sem conteudo.
    private static void MapRecursoGlosa(RouteGroupBuilder group)
    {
        group.MapGet("/{id:int}/carta-recurso-glosa", GetCartaRecursoGlosa)
            .WithName("GetCartaRecursoGlosa")
            .WithSummary("Dados para montar a carta de recurso de glosa")
            .RequireAuthorization(LicencaPolicies.PacientesVisualizar)
            .RequireAuthorization("FaturamentoMedicoVisualizar")
            .WithPacienteAudit("paciente.ler");

        group.MapPost("/{id:int}/carta-recurso-glosa", RegistrarCartaRecursoGlosa)
            .WithName("RegistrarCartaRecursoGlosa")
            .WithSummary("Registrar na trilha que a carta de recurso de glosa foi gerada")
            .RequireAuthorization(LicencaPolicies.PacientesVisualizar)
            .RequireAuthorization("FaturamentoMedicoVisualizar")
            .WithPacienteAudit("paciente.carta-recurso-glosa");

        group.MapPut("/{id:int}/recurso-glosa/envio", RegistrarEnvioRecursoGlosa)
            .WithName("RegistrarEnvioRecursoGlosa")
            .WithSummary("Marcar o recurso de glosa como enviado")
            .RequireAuthorization("PacienteEditar")
            .RequireAuthorization("EquipeOperacaoSensivel")
            .WithPacienteAudit("paciente.recurso-glosa-envio");
    }

    private static Task<IResult> GetCartaRecursoGlosa(
        int id, ClaimsPrincipal claimsPrincipal, IMediator mediator, ILogger<Program> logger, CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () =>
        {
            var user = GetRequiredCurrentUser(claimsPrincipal);
            return Results.Ok(await mediator.Send(new GetCartaRecursoGlosaQuery(id, user.Id, user.PerfilId, user.EquipeId), cancellationToken));
        }, logger, "Erro ao carregar a carta de recurso", "Erro ao carregar a carta de recurso");

    private static Task<IResult> RegistrarCartaRecursoGlosa(
        int id, ClaimsPrincipal claimsPrincipal, IMediator mediator, ILogger<Program> logger, CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () =>
        {
            var user = GetRequiredCurrentUser(claimsPrincipal);
            await mediator.Send(new RegistrarCartaRecursoGlosaCommand(id, user.Id, user.PerfilId, user.EquipeId), cancellationToken);
            return Results.NoContent();
        }, logger, "Erro ao registrar a carta de recurso", "Erro ao registrar a carta de recurso");

    private static Task<IResult> RegistrarEnvioRecursoGlosa(
        int id, EnvioRecursoGlosaRequest request, ClaimsPrincipal claimsPrincipal, IMediator mediator, ILogger<Program> logger,
        CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () =>
        {
            var user = GetRequiredCurrentUser(claimsPrincipal);
            return Results.Ok(await mediator.Send(new RegistrarEnvioRecursoGlosaCommand(
                id, request.DataEnvio, request.DataEnvioAtual, user.Id, user.PerfilId, user.EquipeId), cancellationToken));
        }, logger, "Erro ao marcar o envio do recurso", "Erro ao marcar o envio do recurso");

    private sealed record EnvioRecursoGlosaRequest(DateOnly? DataEnvio, DateOnly? DataEnvioAtual);
}
