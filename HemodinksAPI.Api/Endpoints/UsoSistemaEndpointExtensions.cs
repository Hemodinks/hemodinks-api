using System.Security.Claims;
using HemodinksAPI.Application.Features.UsoSistema;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using Microsoft.AspNetCore.Mvc;

namespace HemodinksAPI.Api;

// Uso do sistema (Opções → Uso do sistema):
// - qualquer perfil autenticado, exceto Paciente, registra telas abertas e ações do catálogo na clínica ativa
//   (ClinicaId do contexto autenticado; nada que identifique usuário ou registro é gravado);
// - só o SuperAdministrador lê o agregado de todas as clínicas.
public static class UsoSistemaEndpointExtensions
{
    public const string RateLimitPolicy = "UsoSistema";

    public sealed record UsoSistemaEventoRequest(string? Chave, int Quantidade);

    public sealed record RegistrarUsoSistemaRequest(IReadOnlyList<UsoSistemaEventoRequest>? Eventos);

    public static void MapUsoSistemaEndpoints(this WebApplication app)
    {
        app.MapPost("/api/uso-sistema/eventos", Registrar)
            .WithTags("Uso do sistema")
            .WithName("RegistrarUsoSistema")
            .WithSummary("Registrar telas abertas e acoes usadas na clinica ativa (somente contagem agregada)")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);

        app.MapGet("/api/platform/uso-sistema", Resumo)
            .WithTags("Plataforma - Uso do sistema")
            .WithName("ResumoUsoSistema")
            .WithSummary("Uso de telas e acoes por periodo, em todas as clinicas ou em uma")
            .RequireAuthorization("SuperAdministrador");
    }

    private static Task<IResult> Registrar(
        [FromBody] RegistrarUsoSistemaRequest request,
        ClaimsPrincipal principal,
        IClinicaContext tenant,
        UsoSistemaService service,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            // Fail-closed: sem perfil no token ou perfil Paciente, nada é registrado.
            if (!int.TryParse(principal.FindFirstValue("perfilId"), out var perfilId) || perfilId == Perfil.PacientesId)
                return Results.Forbid();
            // Sem clínica resolvida (escopo de plataforma) não há onde contar.
            if (tenant.ClinicaId is null)
                return Results.Forbid();
            await service.RegistrarAsync(
                request.Eventos?.Select(item => new UsoSistemaEvento(item.Chave, item.Quantidade)).ToList(), cancellationToken);
            return Results.NoContent();
        }, logger, "Erro ao registrar uso do sistema", "Erro ao registrar uso do sistema");
    }

    private static Task<IResult> Resumo(
        DateOnly? inicio,
        DateOnly? fim,
        int? clinicaId,
        UsoSistemaPlatformQuery query,
        ILogger<Program> logger,
        CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () => Results.Ok(await query.ResumoAsync(inicio, fim, clinicaId, cancellationToken)),
            logger, "Erro ao consultar uso do sistema", "Erro ao consultar uso do sistema");
}
