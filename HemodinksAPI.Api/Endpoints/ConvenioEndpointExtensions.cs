using HemodinksAPI.Application.Features.Convenios.Commands;
using HemodinksAPI.Application.Features.Convenios.Queries;
using MediatR;

namespace HemodinksAPI.Api;

public static class ConvenioEndpointExtensions
{
    public static void MapConvenioEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/convenios")
            .WithTags("Convenios")
            .RequireAuthorization();

        group.MapGet("/", GetConvenios)
            .WithName("GetConvenios")
            .WithSummary("Listar convenios");

        // #515: prazo padrao para recorrer de glosa (dias); null remove o padrao.
        group.MapPut("/{id:int}/prazo-recurso-glosa", SetPrazoRecursoGlosa)
            .WithName("SetConvenioPrazoRecursoGlosa")
            .WithSummary("Definir o prazo de recurso de glosa do convenio")
            .RequireAuthorization("Administrador");
    }

    public sealed record PrazoRecursoGlosaRequest(int? PrazoRecursoGlosaDias);

    private static Task<IResult> SetPrazoRecursoGlosa(
        int id,
        PrazoRecursoGlosaRequest request,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
            Results.Ok(await mediator.Send(new SetConvenioPrazoRecursoGlosaCommand(id, request.PrazoRecursoGlosaDias), cancellationToken)),
            logger, "Erro ao definir prazo de recurso de glosa do convenio", "Erro ao definir prazo de recurso de glosa");
    }

    private static Task<IResult> GetConvenios(
        IMediator mediator,
        ILogger<Program> logger)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            return Results.Ok(await mediator.Send(new GetConveniosQuery()));
        }, logger, "Erro ao buscar convenios", "Erro ao buscar convenios");
    }
}
