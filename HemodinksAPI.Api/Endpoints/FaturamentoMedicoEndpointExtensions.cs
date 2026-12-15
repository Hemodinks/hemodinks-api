using System.Globalization;
using System.Security.Claims;
using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Features.Faturamentos.Queries;
using HemodinksAPI.Application.Features.Financeiro;
using MediatR;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Api;

public static class FaturamentoMedicoEndpointExtensions
{
    public static void MapFaturamentoMedicoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/faturamentos-medicos")
            .WithTags("Faturamento medico")
            .RequireAuthorization();

        group.MapGet("/", GetAllFaturamentosMedicos)
            .WithName("GetAllFaturamentosMedicos")
            .WithSummary("Listar faturamentos medicos")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        // #462: indicadores de gestão (tempo até consolidar, até receber, taxa de glosa) no recorte do faturamento.
        group.MapGet("/indicadores", GetIndicadores)
            .WithName("GetIndicadoresClinica")
            .WithSummary("Indicadores de gestão da clínica")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        // #516: a receber por faixa de dias, prazo médio por convênio e previsão de entrada, no recorte do faturamento.
        group.MapGet("/a-receber", GetAReceber)
            .WithName("GetAReceberFaturamento")
            .WithSummary("Valores a receber por faixa, convênio e previsão")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        // #543: extrato mensal de um médico (o próprio, para o perfil Médico), no recorte do faturamento.
        group.MapGet("/extrato-medico", GetExtratoMedico)
            .WithName("GetExtratoMedicoFaturamento")
            .WithSummary("Extrato mensal de um médico")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        group.MapGet("/historico/arquivos", async (
                int? ano,
                int? mes,
                FinanceiroFileUseCases files,
                CancellationToken cancellationToken) =>
            Results.Ok(await files.ListHistoryFilesAsync(ano, mes, cancellationToken)))
            .WithName("ListarArquivosHistoricoFaturamento")
            .WithSummary("Listar arquivos anexados aos meses do histórico")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        group.MapPost("/historico/{ano:int}/{mes:int}/arquivos", async (
                int ano,
                int mes,
                IFormFile arquivo,
                FinanceiroFileUseCases files,
                CancellationToken cancellationToken) =>
            Results.Ok(await files.UploadHistoryFileAsync(ano, mes, arquivo.ToUploadedFile(), cancellationToken)))
            .LimitPatientFileUpload()
            .DisableAntiforgery()
            .WithName("EnviarArquivoHistoricoFaturamento")
            .WithSummary("Anexar um arquivo a um mês do histórico")
            .RequireAuthorization("FaturamentoGerenciar");

        group.MapGet("/historico/arquivos/{arquivoId:int}/download", async (
                int arquivoId,
                FinanceiroFileUseCases files,
                CancellationToken cancellationToken) =>
        {
            var file = await files.DownloadHistoryFileAsync(arquivoId, cancellationToken);
            return Results.Stream(file.Content, file.ContentType, file.FileName);
        })
            .WithName("BaixarArquivoHistoricoFaturamento")
            .WithSummary("Baixar um arquivo anexado ao histórico")
            .RequireAuthorization("FaturamentoMedicoVisualizar");

        group.MapDelete("/historico/arquivos/{arquivoId:int}", async (
                int arquivoId,
                FinanceiroFileUseCases files,
                CancellationToken cancellationToken) =>
        {
            await files.DeleteHistoryFileAsync(arquivoId, cancellationToken);
            return Results.NoContent();
        })
            .WithName("ExcluirArquivoHistoricoFaturamento")
            .WithSummary("Excluir um arquivo anexado ao histórico")
            .RequireAuthorization("FaturamentoGerenciar");
    }

    private static Task<IResult> GetAllFaturamentosMedicos(
        int? page,
        int? pageSize,
        string? search,
        string? medico,
        string? convenio,
        string? procedimento,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        string? competenciaInicio,
        TipoCirurgia? tipoCirurgia,
        StatusCirurgia? statusCirurgia,
        string? competenciaFinal,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var parsedCompetenciaInicio = ParseCompetencia(competenciaInicio, nameof(competenciaInicio));
            var parsedCompetenciaFinal = ParseCompetencia(competenciaFinal, nameof(competenciaFinal));
            var result = await mediator.Send(new GetAllFaturamentosMedicosQuery
            {
                TipoCirurgia = tipoCirurgia,
                StatusCirurgia = statusCirurgia,
                Page = page.GetValueOrDefault(1),
                PageSize = pageSize.GetValueOrDefault(100),
                Search = search,
                Medico = medico,
                Convenio = convenio,
                Procedimento = procedimento,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId,
                CompetenciaInicio = parsedCompetenciaInicio,
                CompetenciaFinal = parsedCompetenciaFinal
            }, cancellationToken);

            return Results.Ok(result);
        }, logger, "Erro ao buscar faturamentos medicos", "Erro ao buscar faturamentos medicos");
    }

    private static Task<IResult> GetIndicadores(
        int? meses,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            if (meses is < 1 or > GetIndicadoresClinicaQuery.MesesMaximo)
            {
                return Results.BadRequest(new { message = $"Informe de 1 a {GetIndicadoresClinicaQuery.MesesMaximo} meses." });
            }

            return Results.Ok(await mediator.Send(new GetIndicadoresClinicaQuery
            {
                Meses = meses ?? GetIndicadoresClinicaQuery.MesesPadrao,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken));
        }, logger, "Erro ao buscar indicadores da clinica", "Erro ao buscar indicadores da clinica");
    }

    private static Task<IResult> GetAReceber(
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            return Results.Ok(await mediator.Send(new GetAReceberQuery
            {
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken));
        }, logger, "Erro ao buscar valores a receber", "Erro ao buscar valores a receber");
    }

    private static Task<IResult> GetExtratoMedico(
        int? ano,
        int? mes,
        int? medicoUserId,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            return Results.Ok(await mediator.Send(new GetExtratoMedicoQuery
            {
                Ano = ano.GetValueOrDefault(),
                Mes = mes.GetValueOrDefault(),
                MedicoUserId = medicoUserId,
                CurrentUserId = currentUser.Id,
                CurrentPerfilId = currentUser.PerfilId,
                CurrentEquipeId = currentUser.EquipeId
            }, cancellationToken));
        }, logger, "Erro ao buscar extrato do medico", "Erro ao buscar extrato do medico");
    }

    private static CurrentUserContext GetRequiredCurrentUser(ClaimsPrincipal claimsPrincipal)
    {
        return claimsPrincipal.ToCurrentUserContext()
            ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
    }

    private static DateTime? ParseCompetencia(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        string[] acceptedFormats =
        [
            "MM/yyyy",
            "M/yyyy",
            "MM-yyyy",
            "M-yyyy",
            "yyyy-MM",
            "yyyy-M",
            "yyyy-MM-dd",
            "yyyy-M-d"
        ];

        if (DateTime.TryParseExact(
                trimmed,
                acceptedFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var exactDate))
        {
            return exactDate;
        }

        if (DateTime.TryParse(
                trimmed,
                CultureInfo.GetCultureInfo("pt-BR"),
                DateTimeStyles.None,
                out var ptBrDate))
        {
            return ptBrDate;
        }

        if (DateTime.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var invariantDate))
        {
            return invariantDate;
        }

        throw new BusinessRuleException(
            $"Parametro {parameterName} invalido. Use MM/yyyy, yyyy-MM ou yyyy-MM-dd.");
    }
}
