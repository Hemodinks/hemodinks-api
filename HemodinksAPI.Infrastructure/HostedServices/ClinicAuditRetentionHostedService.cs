using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Infrastructure.HostedServices;

public sealed record ClinicAuditRetentionOptions(int RetentionDays, TimeSpan Interval);

/// <summary>
/// #368: remove registros de AuditoriasClinica mais antigos que a retencao configurada
/// (AuditoriaClinica:RetencaoDias). So e registrado com retencao positiva; sem configuracao a trilha
/// e mantida. A limpeza e global (todas as clinicas) e por isso usa o PlatformDbContext. E idempotente:
/// varias replicas executando ao mesmo tempo so repetem a mesma exclusao.
/// So limpa com o banco ja acordado por uso real (requisicao autenticada recente nesta replica): o
/// arranque agendado da API (runbook das 7h), probes e trafego anonimo nao retomam o SQL serverless
/// pausado so para a limpeza. Sem uso, confere o sinal a cada minuto, sem tocar o banco.
/// </summary>
public sealed class ClinicAuditRetentionHostedService(
    IServiceProvider services,
    ClinicAuditRetentionOptions options,
    RequestActivitySignal activity,
    TimeProvider timeProvider,
    ILogger<ClinicAuditRetentionHostedService> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private const int MaxBatchesPerRun = 200;
    internal static readonly TimeSpan ActivityWindow = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan IdleCheckInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Sem uso recente, espera so o intervalo curto; depois de tentar (com sucesso ou erro), o intervalo cheio.
            var attempted = true;
            try
            {
                var removed = await TryPurgeOnceAsync(stoppingToken);
                attempted = removed is not null;
                if (removed > 0)
                    logger.LogInformation("Retencao da auditoria clinica removeu {Removidos} registros", removed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError("Falha na retencao da auditoria clinica: {ErrorType}", exception.GetType().Name);
            }

            try { await Task.Delay(attempted ? options.Interval : IdleCheckInterval, timeProvider, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    // null = replica ociosa: nao resolve contexto nem abre conexao.
    public async Task<int?> TryPurgeOnceAsync(CancellationToken cancellationToken)
    {
        if (!activity.IsActiveWithin(ActivityWindow))
            return null;
        return await PurgeOnceAsync(cancellationToken);
    }

    public async Task<int> PurgeOnceAsync(CancellationToken cancellationToken)
    {
        if (options.RetentionDays <= 0)
            return 0;

        var cutoff = timeProvider.GetUtcNow().UtcDateTime.AddDays(-options.RetentionDays);
        var removed = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var expired = await db.AuditoriasClinica
                .Where(item => item.DataUtc < cutoff)
                .OrderBy(item => item.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (expired.Count == 0)
                break;

            db.AuditoriasClinica.RemoveRange(expired);
            await db.SaveChangesAsync(cancellationToken);
            removed += expired.Count;
            if (expired.Count < BatchSize)
                break;
        }

        return removed;
    }
}
