using System.Security.Claims;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Features.Support;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace HemodinksAPI.Api;

// "Deixe sua mensagem" (qualquer usuário logado, exceto paciente) e notificações de plataforma (só SuperAdmin).
public static class SupportEndpointExtensions
{
    public const string RateLimitPolicy = "SupportMessages";
    public const int AttemptPermitLimit = 20;

    // 3 anexos somando até 10 MB, mais os campos de texto e o envelope multipart.
    private const long MaxRequestBodyBytes = SupportLimits.MaxTotalAttachmentBytes + 512 * 1024;

    public static void MapSupportEndpoints(this WebApplication app)
    {
        app.MapPost("/api/suporte/mensagens", SendMessage)
            .WithTags("Suporte")
            .WithName("SendSupportMessage")
            .WithSummary("Enviar mensagem ao suporte (email com anexos e aviso ao SuperAdmin)")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy)
            .DisableAntiforgery()
            .WithMetadata(
                new RequestSizeLimitAttribute(MaxRequestBodyBytes),
                new RequestFormLimitsAttribute
                {
                    MultipartBodyLengthLimit = MaxRequestBodyBytes,
                    ValueLengthLimit = 32 * 1024,
                    KeyLengthLimit = 2 * 1024,
                    MultipartHeadersLengthLimit = 16 * 1024,
                    ValueCountLimit = 16
                });

        var platform = app.MapGroup("/api/platform/notificacoes")
            .WithTags("Plataforma - Notificacoes")
            .RequireAuthorization("SuperAdministrador");
        platform.MapGet("/", ListPlatformNotifications).WithName("ListPlatformNotifications");
        platform.MapPost("/marcar-lidas", MarkPlatformNotificationsRead).WithName("MarkPlatformNotificationsRead");
    }

    // Mesma identidade no teto de tentativas e na cota de envios.
    internal static string RateLimitKey(HttpContext context)
    {
        var actor = context.User.FindFirst(GlobalIdentityClaimTypes.UsuarioGlobalId)?.Value;
        return actor != null ? $"user:{actor}" : $"ip:{context.Connection.RemoteIpAddress}";
    }

    private static Task<IResult> SendMessage(
        HttpRequest request,
        ClaimsPrincipal principal,
        IMediator mediator,
        SupportMessageQuota quota,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
            // Recusa o paciente antes de ler o formulário (até ~10 MB de anexos).
            if (user.IsPaciente) throw new UnauthorizedAccessException("Sem permissao para acessar este recurso");
            var reservation = quota.TryReserve(RateLimitKey(request.HttpContext), out var retryAfter);
            if (reservation == null)
            {
                RateLimitResponse.LogAuthenticatedRejection(request.HttpContext);
                return RateLimitResponse.Result(request.HttpContext, retryAfter);
            }
            if (!request.HasFormContentType) return Results.BadRequest(new { message = "Envie o formulário da mensagem." });
            IFormCollection form;
            try
            {
                form = await request.ReadFormAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException)
            {
                // Formulário acima dos limites (tamanho, quantidade de campos): 400 com mensagem, não 500.
                return Results.BadRequest(new { message = "A mensagem e os anexos devem somar no máximo 10 MB." });
            }
            var anexos = form.Files.GetFiles("anexos").Select(file => file.ToUploadedFile()).ToList();
            try
            {
                var result = await mediator.Send(new SendSupportMessageCommand(
                    user, form["tipo"].ToString(), form["assunto"].ToString(), form["mensagem"].ToString(), anexos),
                    cancellationToken);
                return Results.Ok(new { message = "Mensagem enviada ao suporte.", anexos = result.AttachmentCount });
            }
            catch (SupportEmailUnavailableException)
            {
                // Envio não confirmado pelo provedor: a tentativa não gasta a cota (só o teto de tentativas).
                reservation.Release();
                return Results.Json(
                    new { message = "Não foi possível enviar a mensagem agora. Tente novamente em alguns minutos." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }, logger, "Erro ao enviar mensagem de suporte", "Erro ao enviar mensagem de suporte");
    }

    private static Task<IResult> ListPlatformNotifications(
        ClaimsPrincipal principal, IMediator mediator, ILogger<Program> logger, CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
            return Results.Ok(await mediator.Send(new ListPlatformNotificationsQuery(user), cancellationToken));
        }, logger, "Erro ao listar notificacoes de plataforma", "Erro ao listar notificações");
    }

    private static Task<IResult> MarkPlatformNotificationsRead(
        ClaimsPrincipal principal, IMediator mediator, ILogger<Program> logger, CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
            var updated = await mediator.Send(new MarkPlatformNotificationsReadCommand(user), cancellationToken);
            return Results.Ok(new { updated });
        }, logger, "Erro ao marcar notificacoes de plataforma", "Erro ao marcar notificações como lidas");
    }
}
