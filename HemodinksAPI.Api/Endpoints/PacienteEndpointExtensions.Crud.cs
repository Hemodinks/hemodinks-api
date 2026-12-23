using System.Security.Claims;
using HemodinksAPI.Application.Features.Pacientes.Commands;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using MediatR;

namespace HemodinksAPI.Api;

public static partial class PacienteEndpointExtensions
{
    private static Task<IResult> GetAllPacientes(
        int? page,
        int? pageSize,
        string? search,
        string? medico,
        string? convenio,
        string? medicoUserIds,
        string? convenioIds,
        string? procedimento,
        DateTime? dataInicio,
        DateTime? dataFinal,
        DateTime? dataSolicitacaoInicio,
        DateTime? dataSolicitacaoFinal,
        string? sortBy,
        string? sortDirection,
        HemodinksAPI.Domain.Models.TipoCirurgia? tipoCirurgia,
        HemodinksAPI.Domain.Models.StatusCirurgia? statusCirurgia,
        bool? pendenciaDataConsolidacao,
        string? situacao,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var result = await mediator.Send(new GetAllPacientesQuery
            {
                Page = page.GetValueOrDefault(1),
                PageSize = pageSize.GetValueOrDefault(10),
                Search = search,
                Medico = medico,
                Convenio = convenio,
                MedicoUserIds = medicoUserIds,
                ConvenioIds = convenioIds,
                Procedimento = procedimento,
                DataInicio = dataInicio,
                DataFinal = dataFinal,
                DataSolicitacaoInicio = dataSolicitacaoInicio,
                DataSolicitacaoFinal = dataSolicitacaoFinal,
                SortBy = sortBy,
                SortDirection = sortDirection,
                TipoCirurgia = tipoCirurgia,
                StatusCirurgia = statusCirurgia,
                PendenciaDataConsolidacao = pendenciaDataConsolidacao == true,
                Situacao = situacao,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken);

            return Results.Ok(result);
        }, logger, "Erro ao buscar pacientes", "Erro ao buscar pacientes");
    }

    private static Task<IResult> GetPacienteById(
        int id,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var result = await mediator.Send(
                new GetPacienteByIdQuery(id, currentUser.Id, currentUser.PerfilId, currentUser.EquipeId),
                cancellationToken);

            return result == null ? Results.NotFound() : Results.Ok(result);
        }, logger, "Erro ao buscar paciente", "Erro ao buscar paciente");
    }

    private static Task<IResult> CreatePaciente(
        CreatePacienteCommand command,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            ApplyCurrentUser(command, GetRequiredCurrentUser(claimsPrincipal));
            var result = await mediator.Send(command, cancellationToken);
            return Results.Created($"/api/pacientes/{result.Id}", result);
        }, logger, "Erro ao criar paciente", "Erro ao criar paciente");
    }

    private static Task<IResult> UpdatePaciente(
        int id,
        UpdatePacienteCommand command,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            command.Id = id;
            ApplyCurrentUser(command, GetRequiredCurrentUser(claimsPrincipal));
            return Results.Ok(await mediator.Send(command, cancellationToken));
        }, logger, "Erro ao atualizar paciente", "Erro ao atualizar paciente");
    }

    private static Task<IResult> DeletePaciente(
        int id,
        [Microsoft.AspNetCore.Mvc.FromBody] PacienteMotivoRequest? body,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            await mediator.Send(new DeletePacienteCommand
            {
                Id = id,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                Motivo = body?.Motivo
            }, cancellationToken);

            return Results.NoContent();
        }, logger, "Erro ao inativar paciente", "Erro ao inativar paciente");
    }

    private static Task<IResult> ReativarPaciente(
        int id,
        [Microsoft.AspNetCore.Mvc.FromBody] PacienteMotivoRequest? body,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            await mediator.Send(new ReativarPacienteCommand
            {
                Id = id,
                CurrentPerfilId = currentUser.PerfilId,
                Motivo = body?.Motivo
            }, cancellationToken);

            return Results.NoContent();
        }, logger, "Erro ao reativar paciente", "Erro ao reativar paciente");
    }

    public sealed record DeclinioCirurgiaRequest(HemodinksAPI.Domain.Models.MotivoDeclinio? Motivo, string? Descricao = null);

    private static Task<IResult> DeclinarCirurgia(
        int id,
        [Microsoft.AspNetCore.Mvc.FromBody] DeclinioCirurgiaRequest? body,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            await mediator.Send(new DeclinarCirurgiaCommand
            {
                Id = id,
                Motivo = body?.Motivo,
                Descricao = body?.Descricao,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken);

            return Results.NoContent();
        }, logger, "Erro ao declinar cirurgia", "Erro ao declinar cirurgia");
    }

    private static Task<IResult> DesfazerDeclinioCirurgia(
        int id,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            await mediator.Send(new DesfazerDeclinioCirurgiaCommand
            {
                Id = id,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken);

            return Results.NoContent();
        }, logger, "Erro ao desfazer declinio", "Erro ao desfazer declinio");
    }

    private static Task<IResult> GetDataConsolidacaoPendencias(
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var result = await mediator.Send(
                new GetDataConsolidacaoPendenciasQuery(currentUser.Id, currentUser.PerfilId, currentUser.EquipeId),
                cancellationToken);
            return Results.Ok(result);
        }, logger, "Erro ao consultar pendencias de pacientes", "Erro ao consultar pendencias de pacientes");
    }

    private static Task<IResult> GetSolicitacoesCirurgiaCalendario(
        DateOnly inicio,
        DateOnly fim,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var result = await mediator.Send(
                new GetSolicitacoesCirurgiaCalendarioQuery(inicio, fim, currentUser.Id, currentUser.PerfilId, currentUser.EquipeId),
                cancellationToken);
            return Results.Ok(result);
        }, logger, "Erro ao consultar solicitacoes de cirurgia", "Erro ao consultar solicitacoes de cirurgia");
    }
}
