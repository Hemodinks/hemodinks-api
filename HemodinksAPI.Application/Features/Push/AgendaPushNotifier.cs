using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Push;

public interface IAgendaPushNotifier
{
    Task NotifyAsync(int clinicaId, IReadOnlyCollection<int> recipientUserIds, CancellationToken cancellationToken, int? senderUserId = null);
}

// #460: avisa os dispositivos dos destinatários de um novo aviso da agenda. Nenhum dado do evento sai da API
// (push sem conteúdo). Nunca lança: falha de push não pode derrubar a criação do evento.
public sealed class AgendaPushNotifier(IPushFeatureDbContext context, IWebPushSender sender, ILogger<AgendaPushNotifier> logger,
    IRegistroEnvioWriter? registrosEnvio = null) : IAgendaPushNotifier
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);
    private const int MaxDevices = 50;

    public async Task NotifyAsync(int clinicaId, IReadOnlyCollection<int> recipientUserIds, CancellationToken cancellationToken, int? senderUserId = null)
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
            // Log de envios: um registro por destinatário com dispositivo; enviado se ao menos um dispositivo recebeu.
            if (registrosEnvio != null)
            {
                await registrosEnvio.RegistrarAsync(results.GroupBy(result => result.Item.UserId)
                    .Select(group => new RegistroEnvioEntrada(RegistroEnvioCanais.Push, RegistroEnvioTipos.AvisoAgenda,
                        group.Any(result => result.Result == WebPushSendResult.Sent) ? RegistroEnvioStatus.Enviado : RegistroEnvioStatus.Falha,
                        RemetenteUsuarioId: senderUserId, DestinatarioUsuarioId: group.Key,
                        MotivoFalha: RegistroEnvioMotivos.ProvedorIndisponivel))
                    .ToList(), CancellationToken.None);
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
