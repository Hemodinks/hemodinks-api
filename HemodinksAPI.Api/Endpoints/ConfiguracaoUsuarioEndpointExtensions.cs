using System.Security.Claims;
using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Features.Auditoria;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using MediatR;

namespace HemodinksAPI.Api;

// Auditoria das configurações do usuário (Opções → Configurações):
// - qualquer perfil autenticado, exceto Paciente, registra as próprias mudanças de preferência (ClinicaId e usuário do token);
// - só Administrador e SuperAdministrador listam a trilha, sempre na clínica ativa (filtro global de tenant).
public static class ConfiguracaoUsuarioEndpointExtensions
{
    public const string RateLimitPolicy = "ConfiguracoesUsuario";

    public static void MapConfiguracaoUsuarioEndpoints(this WebApplication app)
    {
        app.MapPost("/api/configuracoes-usuario/alteracoes", RegistrarAlteracao)
            .WithTags("Auditoria de configuracoes")
            .WithName("RegistrarAlteracaoConfiguracao")
            .WithSummary("Registrar na auditoria uma alteracao de preferencia do proprio usuario")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);

        app.MapGet("/api/auditoria-configuracoes", ListarAuditoria)
            .WithTags("Auditoria de configuracoes")
            .WithName("ListarAuditoriaConfiguracoes")
            .WithSummary("Listar alteracoes de configuracoes dos usuarios da clinica ativa")
            .RequireAuthorization("Administrador");
    }

    private static async Task<IResult> RegistrarAlteracao(ConfiguracaoAlteracaoRequest request, ClaimsPrincipal principal, HttpContext http,
        IClinicAuditWriter writer, IClinicaContext tenant, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        // Fail-closed: sem perfil no token ou perfil Paciente, nada é registrado.
        if (!int.TryParse(principal.FindFirstValue("perfilId"), out var perfilId) || perfilId == Perfil.PacientesId)
            return Results.Forbid();
        // A trilha é da clínica ativa; sem clínica resolvida (escopo de plataforma) não há onde registrar.
        if (tenant.ClinicaId is null)
            return Results.Forbid();
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioId))
            return Results.Unauthorized();

        var detalhe = ConfiguracaoUsuarioAuditoria.Detalhe(request);
        if (detalhe is null) return Results.BadRequest(new { message = "Configuração inválida." });

        await writer.WriteAsync(new ClinicAuditEntry(
            usuarioId,
            int.TryParse(principal.FindFirstValue(GlobalIdentityClaimTypes.EquipeOperadorId), out var operador) ? operador : null,
            ConfiguracaoUsuarioAuditoria.Acao,
            ClinicAuditEndpointExtensions.ConfiguracaoResource,
            usuarioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            StatusCodes.Status204NoContent,
            ClinicAuditEndpointFilter.TruncateIp(http.Connection.RemoteIpAddress),
            timeProvider.GetUtcNow().UtcDateTime,
            Detalhe: detalhe), cancellationToken);
        return Results.NoContent();
    }

    private static Task<IResult> ListarAuditoria(int? page, int? pageSize, int? usuarioId, string? acao, DateTime? periodoInicio, DateTime? periodoFim,
        IMediator mediator, ILogger<Program> logger, CancellationToken cancellationToken) =>
        EndpointExecution.RunAsync(async () => Results.Ok(await mediator.Send(new ListarAuditoriaClinicaQuery(
            page.GetValueOrDefault(1), pageSize.GetValueOrDefault(20), ListarAuditoriaClinicaQueryHandler.ConfiguracaoRecurso, null,
            new AuditoriaClinicaFiltros { UsuarioId = usuarioId, Acao = acao, PeriodoInicio = periodoInicio, PeriodoFim = periodoFim }),
            cancellationToken)), logger, "Erro ao listar auditoria de configuracoes", "Erro ao listar auditoria de configuracoes");
}
