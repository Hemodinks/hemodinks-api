using System.Security.Claims;
using HemodinksAPI.Application.Features.Faturamentos.Conciliacao;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace HemodinksAPI.Api;

// #518: conciliação pelo demonstrativo do convênio (CSV ou XML TISS). O arquivo é lido em memória e descartado:
// nada vai para o Blob nem para fila. Prévia não grava; confirmar reenvia o arquivo e grava o que tem correspondência.
public static class FaturamentoConciliacaoEndpointExtensions
{
    private const long MaxRequestBodyBytes = DemonstrativoParser.MaxBytes + 64 * 1024;

    public static void MapFaturamentoConciliacaoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/faturamentos-medicos/conciliacao")
            .WithTags("Faturamento medico")
            .RequireAuthorization();

        group.MapPost("/previa", (IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, CancellationToken cancellationToken) =>
                ConciliarAsync(arquivo, user, mediator, confirmar: false, cancellationToken))
            .LimitConciliacaoUpload()
            .DisableAntiforgery()
            .WithName("PreviaConciliacaoDemonstrativo")
            .WithSummary("Pré-visualizar a baixa pelo demonstrativo do convênio (não grava)")
            .RequireAuthorization("FaturamentoGerenciar");

        group.MapPost("/confirmar", (IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, CancellationToken cancellationToken) =>
                ConciliarAsync(arquivo, user, mediator, confirmar: true, cancellationToken))
            .LimitConciliacaoUpload()
            .DisableAntiforgery()
            .WithClinicAudit("faturamento.conciliacao", _ => "faturamento")
            .WithName("ConfirmarConciliacaoDemonstrativo")
            .WithSummary("Baixar pagamentos e glosas pelo demonstrativo do convênio")
            .RequireAuthorization("FaturamentoGerenciar");
    }

    private static async Task<IResult> ConciliarAsync(
        IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, bool confirmar, CancellationToken cancellationToken)
    {
        var currentUser = user.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
        if (arquivo.Length == 0 || arquivo.Length > DemonstrativoParser.MaxBytes)
            return Results.BadRequest(new { message = $"Envie o demonstrativo com até {DemonstrativoParser.MaxBytes / (1024 * 1024)} MB." });

        using var memoria = new MemoryStream((int)arquivo.Length);
        await arquivo.CopyToAsync(memoria, cancellationToken);
        var resultado = await mediator.Send(new ConciliarDemonstrativoCommand
        {
            Conteudo = memoria.ToArray(),
            Confirmar = confirmar,
            CurrentUserId = currentUser.Id,
            CurrentPerfilId = currentUser.PerfilId,
            CurrentEquipeId = currentUser.EquipeId,
        }, cancellationToken);
        return Results.Ok(resultado);
    }

    private static RouteHandlerBuilder LimitConciliacaoUpload(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(
            new RequestSizeLimitAttribute(MaxRequestBodyBytes),
            new RequestFormLimitsAttribute
            {
                MultipartBodyLengthLimit = MaxRequestBodyBytes,
                ValueLengthLimit = 16 * 1024,
                KeyLengthLimit = 2 * 1024,
                MultipartHeadersLengthLimit = 16 * 1024
            });
}
