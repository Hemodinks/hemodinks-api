using HemodinksAPI.Application.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HemodinksAPI.Application.Features.Push;

public interface IAgendaPushNotifier
{
    Task NotifyAsync(int clinicaId, IReadOnlyCollection<int> recipientUserIds, CancellationToken cancellationToken);
}

// #460: avisa os dispositivos dos destinatários de um novo aviso da agenda. Nenhum dado do evento sai da API
// (push sem conteúdo). Nunca lança: falha de push não pode derrubar a criação do evento.
public sealed class AgendaPushNotifier(IPushFeatureDbContext context, IWebPushSender sender, ILogger<AgendaPushNotifier> logger) : IAgendaPushNotifier
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);
    private const int MaxDevices = 50;

    public async Task NotifyAsync(int clinicaId, IReadOnlyCollection<int> recipientUserIds, CancellationToken cancellationToken)
    {
        if (!sender.IsEnabled || recipientUserIds.Count == 0) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Budget);
            var subscriptions = await context.InscricoesPush
                .Where(item => item.ClinicaId == clinicaId && recipientUserIds.Contains(item.UserId))
                .OrderByDescending(item => item.AtualizadaEm)
                .Take(MaxDevices)
                .ToListAsync(timeout.Token);
            if (subscriptions.Count == 0) return;
            if (subscriptions.Count == MaxDevices) logger.LogWarning("Push da agenda limitado a {Max} dispositivos por evento", MaxDevices);

            var results = await Task.WhenAll(subscriptions.Select(async item =>
                (Item: item, Result: await SafeSendAsync(item.Endpoint, timeout.Token))));
            var gone = results.Where(result => result.Result == WebPushSendResult.Gone).Select(result => result.Item).ToList();
            var failed = results.Count(result => result.Result == WebPushSendResult.Failed);
            if (failed > 0) logger.LogWarning("Push da agenda: {Falhas} de {Total} envios falharam", failed, results.Length);
            if (gone.Count > 0)
            {
                context.InscricoesPush.RemoveRange(gone);
                await context.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("Push da agenda indisponivel: {Tipo}", ex.GetType().Name);
        }
    }

    private async Task<WebPushSendResult> SafeSendAsync(string endpoint, CancellationToken cancellationToken)
    {
        try { return await sender.SendAsync(endpoint, cancellationToken); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return WebPushSendResult.Failed; }
    }
}
