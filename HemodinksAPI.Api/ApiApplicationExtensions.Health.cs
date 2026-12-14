using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HemodinksAPI.Api;

public static partial class ApiApplicationExtensions
{
    private static Task<IResult> ReadinessCheckAsync(
        HealthCheckService healthChecks,
        CancellationToken cancellationToken) =>
        PublicHealthCheckAsync(healthChecks, _ => true, cancellationToken);

    private static Task<IResult> LivenessCheckAsync(
        HealthCheckService healthChecks,
        CancellationToken cancellationToken) =>
        PublicHealthCheckAsync(
            healthChecks,
            registration => registration.Tags.Contains("live"),
            cancellationToken);

    private static async Task<IResult> PublicHealthCheckAsync(
        HealthCheckService healthChecks,
        Func<HealthCheckRegistration, bool> predicate,
        CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(predicate, cancellationToken);
        var payload = new { status = report.Status == HealthStatus.Healthy ? "Healthy" : "Unhealthy" };
        return report.Status == HealthStatus.Healthy
            ? Results.Ok(payload)
            : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
