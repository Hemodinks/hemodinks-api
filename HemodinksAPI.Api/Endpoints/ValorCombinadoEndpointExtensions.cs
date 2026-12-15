using System.Security.Claims;
using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using MediatR;

namespace HemodinksAPI.Api;

public static class ValorCombinadoEndpointExtensions
{
    // #541: pago x combinado. Leitura pela politica da tabela de precos (a Equipe nao ve valores negociados);
    // sob /api/faturamentos-medicos, o modulo Faturamento do plano ja e exigido.
    public static void MapValorCombinadoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/faturamentos-medicos/pago-x-combinado")
            .WithTags("Faturamento medico")
            .RequireAuthorization()
            .AddEndpointFilter<FinanceiroAuditFilter>();

        group.MapGet("/", GetPagoXCombinado)
            .WithName("GetPagoXCombinado")
            .WithSummary("Comparar o valor pago com o negociado por convenio")
            .RequireAuthorization("TabelaPrecoVisualizar");

        group.MapGet("/configuracao", async (IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new ObterValorCombinadoConfiguracaoQuery(), ct)))
            .WithName("ObterValorCombinadoConfiguracao")
            .WithSummary("Consultar o modelo de calculo e os percentuais por convenio")
            .RequireAuthorization("TabelaPrecoVisualizar");

        group.MapPut("/configuracao", async (AtualizarModeloValorCombinadoCommand command, IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(command, ct)))
            .WithName("AtualizarModeloValorCombinado")
            .WithSummary("Definir o modelo de calculo do valor combinado da clinica")
            .RequireAuthorization("Administrador");

        group.MapPut("/convenios/{id:int}/percentual", async (int id, AtualizarConvenioPercentualCommand command, IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(command with { ConvenioId = id }, ct)))
            .WithName("AtualizarConvenioPercentual")
            .WithSummary("Definir o percentual dos demais procedimentos do convenio")
            .RequireAuthorization("Administrador");
    }

    private static Task<IResult> GetPagoXCombinado(
        string? modelo,
        DateTime? inicio,
        DateTime? fim,
        int? convenioId,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () =>
        {
            var currentUser = claimsPrincipal.ToCurrentUserContext()
                ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
            return Results.Ok(await mediator.Send(new GetPagoXCombinadoQuery
            {
                Modelo = modelo,
                Inicio = inicio,
                Fim = fim,
                ConvenioId = convenioId,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken));
        }, logger, "Erro ao comparar pago e combinado", "Erro ao comparar pago e combinado");
}
