using System.Security.Claims;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using HemodinksAPI.Application.Features.Teams;
using HemodinksAPI.Application.Features.Users.Commands;
using Microsoft.Extensions.Options;

namespace HemodinksAPI.Api;

public sealed class AuthenticationRateLimitOptions
{
    public const string SectionName = "AuthenticationRateLimiting";
    public int LoginPermitLimit { get; set; } = 30;
    public int OperatorPermitLimit { get; set; } = 5;
    public int RecoveryPermitLimit { get; set; } = 5;
    public int SubjectWindowSeconds { get; set; } = 300;
    public int IpPermitLimit { get; set; } = 300;
    public int IpWindowSeconds { get; set; } = 60;
    public int SessionPermitLimit { get; set; } = 300;
    public int SessionWindowSeconds { get; set; } = 60;
    // #374: rotas autenticadas por identidade (usuario global, ou operador da equipe) e exportacoes.
    public int AuthenticatedPermitLimit { get; set; } = 300;
    public int AuthenticatedWindowSeconds { get; set; } = 60;
    public int ExportPermitLimit { get; set; } = 10;
    public int ExportWindowSeconds { get; set; } = 3600;
    public bool IsValid() => AuthenticatedPermitLimit is >= 1 and <= 100000 && AuthenticatedWindowSeconds is >= 1 and <= 86400
        && ExportPermitLimit is >= 1 and <= 10000 && ExportWindowSeconds is >= 1 and <= 86400
        && LoginPermitLimit is >= 1 and <= 10000
        && OperatorPermitLimit is >= 1 and <= 10000 && RecoveryPermitLimit is >= 1 and <= 10000
        && IpPermitLimit is >= 1 and <= 100000 && SessionPermitLimit is >= 1 and <= 100000
        && SubjectWindowSeconds is >= 1 and <= 86400 && IpWindowSeconds is >= 1 and <= 86400
        && SessionWindowSeconds is >= 1 and <= 86400;
}

// Process-local HTTP budgets. Durable credential failures remain in the existing database controls.
public sealed class AuthenticationRateLimits : IDisposable
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly PartitionedRateLimiter<string> subjects;
    private readonly PartitionedRateLimiter<string> origins;

    public AuthenticationRateLimits(IOptions<AuthenticationRateLimitOptions> options)
    {
        var settings = options.Value;
        subjects = PartitionedRateLimiter.Create<string, string>(subject =>
            RateLimitPartition.GetFixedWindowLimiter(subject, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = subject.StartsWith("login:", StringComparison.Ordinal) ? settings.LoginPermitLimit
                    : subject.StartsWith("operator:", StringComparison.Ordinal) ? settings.OperatorPermitLimit : settings.RecoveryPermitLimit,
                Window = TimeSpan.FromSeconds(settings.SubjectWindowSeconds), QueueLimit = 0
            }));
        origins = PartitionedRateLimiter.Create<string, string>(origin =>
            RateLimitPartition.GetFixedWindowLimiter(origin, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = settings.IpPermitLimit, Window = TimeSpan.FromSeconds(settings.IpWindowSeconds), QueueLimit = 0
            }));
    }

    internal string SubjectKey(string group, string? value, bool email = false)
    {
        var bounded = value is { Length: <= 512 } ? value : "invalid";
        if (email) bounded = bounded?.Trim().ToLowerInvariant();
        return group + ":" + Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(bounded ?? "invalid")));
    }

    internal RateLimitLease AcquireSubject(string subject) => subjects.AttemptAcquire(subject);
    internal RateLimitLease AcquireOrigin(System.Net.IPAddress? address) => origins.AttemptAcquire(
        (address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4() : address)?.ToString() ?? "unknown");
    public void Dispose() { subjects.Dispose(); origins.Dispose(); CryptographicOperations.ZeroMemory(key); }
}

public sealed class AuthenticationRateLimitFilter(AuthenticationRateLimits limits) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var subject = context.Arguments.Select(argument => argument switch
        {
            AuthenticateUserCommand command => limits.SubjectKey("login", command.Email, email: true),
            ResolveLoginClinicsCommand command => limits.SubjectKey("login", command.Email, email: true),
            ResetUserPasswordByEmailCommand command => limits.SubjectKey("recovery", command.Email, email: true),
            ConfirmPasswordResetCommand command => limits.SubjectKey("recovery-confirm", command.Token?.Trim()),
            HemodinksAPI.Application.Features.Users.Mfa.CompleteMfaLoginCommand command => limits.SubjectKey("mfa", command.Desafio?.Trim()),
            IdentificarEquipeRequest request => limits.SubjectKey("operator", request.Token + ":" + request.OperadorId.ToString(CultureInfo.InvariantCulture)),
            _ => null
        }).FirstOrDefault(value => value != null);
        if (subject == null) return await next(context);
        using var accountLease = limits.AcquireSubject(subject);
        if (!accountLease.IsAcquired) return RateLimitResponse.Result(context.HttpContext, accountLease);
        // A rejected subject does not spend the clinic's shared origin budget.
        using var originLease = limits.AcquireOrigin(context.HttpContext.Connection.RemoteIpAddress);
        if (!originLease.IsAcquired) return RateLimitResponse.Result(context.HttpContext, originLease);
        return await next(context);
    }
}

internal static class RateLimitResponse
{
    internal static readonly EventId AuthenticatedRejectedEvent = new(4410, "AuthenticatedRateLimited");

    // Particao das rotas autenticadas: a identidade global (uma sessao roubada nao multiplica o limite abrindo
    // outras sessoes); na equipe, cada operador identificado tem a sua. Sem identidade -> null (rotas anonimas
    // ja tem politicas proprias).
    internal static string? IdentityKey(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var global = user.FindFirst(HemodinksAPI.Application.Authentication.GlobalIdentityClaimTypes.UsuarioGlobalId)?.Value;
        if (string.IsNullOrEmpty(global)) return null;
        var operatorId = user.FindFirst(HemodinksAPI.Application.Authentication.GlobalIdentityClaimTypes.EquipeOperadorId)?.Value;
        return string.IsNullOrEmpty(operatorId) ? $"user:{global}" : $"user:{global}:op:{operatorId}";
    }

    // #374: excesso de uma identidade autenticada fica retido no New Relic (Warning, sem dado pessoal).
    internal static void LogAuthenticatedRejection(HttpContext context)
    {
        if (IdentityKey(context.User) != null)
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("HemodinksAPI.RateLimiting")
                .LogWarning(AuthenticatedRejectedEvent, "Limite de taxa autenticado excedido em {Endpoint}",
                    context.GetEndpoint()?.DisplayName ?? "unknown");
    }

    internal static IResult Result(HttpContext context, RateLimitLease lease)
    {
        var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? retryAfter : TimeSpan.Zero;
        return Result(context, wait);
    }

    internal static IResult Result(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new
        {
            code = "rate_limited", message = "Muitas tentativas. Aguarde antes de tentar novamente.",
            retryAfterSeconds = seconds, requestId = SecurityObservationMiddleware.SafeRequestId(context.TraceIdentifier)
        }, statusCode: StatusCodes.Status429TooManyRequests);
    }
}
