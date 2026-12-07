using System.Security.Claims;
using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Features.Push;
using Microsoft.AspNetCore.Mvc;

namespace HemodinksAPI.Api;

// #460: inscrições Web Push do próprio usuário na clínica ativa (módulo Agenda, pelo ClinicaModuleAccessMiddleware).
public static class PushEndpointExtensions
{
    public const string RateLimitPolicy = "PushInscricoes";

    public sealed record InscricaoPushRequest(string? Endpoint);

    public static void MapPushEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/push")
            .WithTags("Notificacoes push")
            .RequireAuthorization();

        group.MapGet("/chave-publica", (IWebPushSender sender) =>
                sender.IsEnabled && !string.IsNullOrEmpty(sender.PublicKey)
                    ? Results.Ok(new { chavePublica = sender.PublicKey })
                    : Results.NoContent())
            .WithName("GetPushChavePublica")
            .WithSummary("Chave publica VAPID (204 quando o push nao esta configurado)");

        group.MapPost("/inscricoes", RegisterSubscription)
            .WithName("RegistrarInscricaoPush")
            .WithSummary("Registrar este dispositivo para avisos da agenda")
            .RequireRateLimiting(RateLimitPolicy);

        group.MapDelete("/inscricoes", RemoveSubscription)
            .WithName("RemoverInscricaoPush")
            .WithSummary("Remover a inscricao deste dispositivo")
            .RequireRateLimiting(RateLimitPolicy);
    }

    private static Task<IResult> RegisterSubscription(
        [FromBody] InscricaoPushRequest request,
        ClaimsPrincipal claimsPrincipal,
        IWebPushSender sender,
        PushSubscriptionService subscriptions,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            if (!sender.IsEnabled) return Results.NoContent();
            await subscriptions.RegisterAsync(currentUser, request.Endpoint, cancellationToken);
            return Results.NoContent();
        }, logger, "Erro ao registrar inscricao push", "Erro ao registrar notificacoes neste dispositivo");
    }

    private static Task<IResult> RemoveSubscription(
        [FromBody] InscricaoPushRequest request,
        ClaimsPrincipal claimsPrincipal,
        PushSubscriptionService subscriptions,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            await subscriptions.UnregisterAsync(currentUser, request.Endpoint, cancellationToken);
            return Results.NoContent();
        }, logger, "Erro ao remover inscricao push", "Erro ao remover notificacoes deste dispositivo");
    }

    private static CurrentUserContext GetRequiredCurrentUser(ClaimsPrincipal claimsPrincipal) =>
        claimsPrincipal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
}
