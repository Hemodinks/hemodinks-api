using System.Security.Claims;
using HemodinksAPI.Application.Features.Pacientes.Importacao;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace HemodinksAPI.Api;

// #544: importação de pacientes por planilha (XLSX ou CSV). O arquivo é lido em memória e descartado.
// A prévia não grava; confirmar reenvia o arquivo, recalcula tudo e grava só as linhas válidas.
public static partial class PacienteEndpointExtensions
{
    private const long MaxImportacaoRequestBytes = PacienteImportacaoParser.MaxBytes + 64 * 1024;

    private static void MapImportacao(RouteGroupBuilder group)
    {
        group.MapPost("/importacao/previa", (IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, CancellationToken cancellationToken) =>
                ImportarAsync(arquivo, user, mediator, confirmar: false, cancellationToken))
            .LimitImportacaoUpload()
            .DisableAntiforgery()
            .WithName("PreviaImportacaoPacientes")
            .WithSummary("Pre-visualizar a importacao de pacientes por planilha (nao grava)")
            .RequireAuthorization("PacienteImportar");

        group.MapPost("/importacao/confirmar", (IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, CancellationToken cancellationToken) =>
                ImportarAsync(arquivo, user, mediator, confirmar: true, cancellationToken))
            .LimitImportacaoUpload()
            .DisableAntiforgery()
            .WithName("ConfirmarImportacaoPacientes")
            .WithSummary("Importar as linhas validas da planilha de pacientes")
            .RequireAuthorization("PacienteImportar")
            .WithPacienteAudit(ImportacaoPacientesAudit.Acao);
    }

    private static async Task<IResult> ImportarAsync(
        IFormFile arquivo, ClaimsPrincipal user, IMediator mediator, bool confirmar, CancellationToken cancellationToken)
    {
        var currentUser = user.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
        if (arquivo.Length == 0 || arquivo.Length > PacienteImportacaoParser.MaxBytes)
            return Results.BadRequest(new { message = $"Envie a planilha com até {PacienteImportacaoParser.MaxBytes / 1024} KB." });

        using var memoria = new MemoryStream((int)arquivo.Length);
        await arquivo.CopyToAsync(memoria, cancellationToken);
        return Results.Ok(await mediator.Send(
            new ImportarPacientesCommand(memoria.ToArray(), confirmar, currentUser.Id, currentUser.PerfilId), cancellationToken));
    }

    private static RouteHandlerBuilder LimitImportacaoUpload(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(
            new RequestSizeLimitAttribute(MaxImportacaoRequestBytes),
            new RequestFormLimitsAttribute
            {
                MultipartBodyLengthLimit = MaxImportacaoRequestBytes,
                ValueLengthLimit = 16 * 1024,
                KeyLengthLimit = 2 * 1024,
                MultipartHeadersLengthLimit = 16 * 1024
            });
}
