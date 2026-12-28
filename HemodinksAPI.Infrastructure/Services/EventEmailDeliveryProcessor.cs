using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Infrastructure.Services;

public sealed class EventEmailDeliveryProcessor(
    PlatformDbContext db, IEventEmailSender sender, ILogger<EventEmailDeliveryProcessor> logger,
    RegistroEnvioRetencao? retencao = null)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
    private const int MaximumAttempts = 3;

    public async Task<int> ProcessAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var candidates = await db.EventEmailDeliveries.AsNoTracking()
            .Where(item => item.Status == "pending" && item.NextAttemptAt <= now
                && (item.LeaseUntil == null || item.LeaseUntil <= now))
            .OrderBy(item => item.NextAttemptAt).ThenBy(item => item.Id)
            .Select(item => new { item.Id, item.ClinicaId }).Take(100).ToListAsync(ct);
        var sentCount = 0;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var token = Guid.NewGuid();
            var claimNow = DateTime.UtcNow;
            var claim = db.EventEmailDeliveries.Where(item => item.Id == candidate.Id
                && item.ClinicaId == candidate.ClinicaId && item.Status == "pending"
                && item.NextAttemptAt <= claimNow && (item.LeaseUntil == null || item.LeaseUntil <= claimNow));
            EventEmailDelivery delivery;
            if (db.Database.IsRelational())
            {
                var changed = await claim.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(item => item.LeaseId, token)
                        .SetProperty(item => item.LeaseUntil, claimNow.Add(LeaseDuration))
                        .SetProperty(item => item.Attempts, item => item.Attempts + 1), ct);
                if (changed != 1) continue;
                delivery = await db.EventEmailDeliveries.AsNoTracking().SingleAsync(item =>
                    item.Id == candidate.Id && item.ClinicaId == candidate.ClinicaId && item.LeaseId == token, ct);
            }
            else
            {
                delivery = await claim.SingleAsync(ct);
                delivery.LeaseId = token; delivery.LeaseUntil = claimNow.Add(LeaseDuration); delivery.Attempts++;
                await db.SaveChangesAsync(ct);
            }
            var status = "failed";
            DateTime? sentAt = null;
            // Só para o log de envios: por que a entrega terminou sem envio (lista fechada).
            string? motivo = RegistroEnvioMotivos.TentativasEsgotadas;
            try
            {
                if (delivery.Attempts <= MaximumAttempts)
                {
                    var notification = await BuildMessageAsync(delivery, ct);
                    motivo = RegistroEnvioMotivos.DestinatarioIndisponivel;
                    if (notification != null)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(60));
                        await sender.SendAsync(notification, timeout.Token);
                        status = "sent"; sentAt = DateTime.UtcNow; sentCount++;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (UnauthorizedAccessException) { motivo = RegistroEnvioMotivos.RemetenteSemPermissao; /* Revoked authorization permanently suppresses delivery. */ }
            catch (KeyNotFoundException) { motivo = RegistroEnvioMotivos.EventoIndisponivel; /* The event is no longer available to this sender. */ }
            catch (Exception exception)
            {
                // Provider exception messages can contain recipient addresses and event content.
                logger.LogWarning("Falha na entrega de email {DeliveryId}: {ErrorType}", delivery.Id, exception.GetType().Name);
                status = delivery.Attempts < MaximumAttempts ? "pending" : "failed";
                motivo = RegistroEnvioMotivos.ProvedorIndisponivel;
            }
            var nextAttempt = DateTime.UtcNow.AddMinutes(delivery.Attempts * 2);
            var finished = true;
            if (db.Database.IsRelational())
            {
                // Só quem ainda detém a reserva conclui (e registra): outra execução pode ter assumido a entrega.
                finished = 1 == await db.EventEmailDeliveries.Where(item => item.Id == delivery.Id
                    && item.ClinicaId == delivery.ClinicaId && item.LeaseId == token && item.Status == "pending")
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Status, status)
                        .SetProperty(item => item.SentAt, sentAt).SetProperty(item => item.NextAttemptAt, nextAttempt)
                        .SetProperty(item => item.LeaseUntil, (DateTime?)null)
                        .SetProperty(item => item.LeaseId, (Guid?)null), ct);
            }
            else
            {
                delivery.Status = status; delivery.SentAt = sentAt; delivery.NextAttemptAt = nextAttempt;
                delivery.LeaseUntil = null; delivery.LeaseId = null; await db.SaveChangesAsync(ct);
            }
            if (finished && status != "pending") await RecordAsync(delivery, status, sentAt, motivo, ct);
        }
        return sentCount;
    }

    // Log de envios, só no estado final (enviado ou falha). Escopo de plataforma: ClinicaId vem da própria entrega
    // e os nomes são buscados na mesma clínica. Nunca lança: a entrega já foi concluída.
    private async Task RecordAsync(EventEmailDelivery delivery, string status, DateTime? sentAt, string? motivo, CancellationToken ct)
    {
        RegistroEnvio? registro = null;
        try
        {
            var names = await db.Users.AsNoTracking()
                .Where(user => user.ClinicaId == delivery.ClinicaId
                    && (user.Id == delivery.SenderUserId || user.Id == delivery.RecipientUserId))
                .Select(user => new { user.Id, user.Nome }).ToListAsync(ct);
            registro = new RegistroEnvio
            {
                ClinicaId = delivery.ClinicaId,
                Canal = RegistroEnvioCanais.Email,
                Tipo = RegistroEnvioTipos.EventoAgenda,
                // Falha = o provedor não entregou; cancelado = o sistema deixou de enviar de propósito.
                Status = status == "sent" ? RegistroEnvioStatus.Enviado
                    : motivo is RegistroEnvioMotivos.ProvedorIndisponivel or RegistroEnvioMotivos.TentativasEsgotadas
                        ? RegistroEnvioStatus.Falha : RegistroEnvioStatus.Cancelado,
                MotivoFalha = status == "sent" ? null : motivo,
                RemetenteUsuarioId = delivery.SenderUserId,
                RemetenteNome = names.FirstOrDefault(user => user.Id == delivery.SenderUserId)?.Nome,
                DestinatarioUsuarioId = delivery.RecipientUserId,
                DestinatarioNome = names.FirstOrDefault(user => user.Id == delivery.RecipientUserId)?.Nome,
                DestinatarioEmail = RegistroEnvioEmail.Visivel(delivery.RecipientEmail),
                CriadoEmUtc = delivery.CreatedAt,
                EnviadoEmUtc = sentAt
            };
            db.RegistrosEnvio.Add(registro);
            await db.SaveChangesAsync(ct);
            // Retenção de 90 dias também para clínicas que só recebem e-mails de evento (banco já acordado pelo envio).
            if (retencao?.DevePurgar(delivery.ClinicaId, DateOnly.FromDateTime(DateTime.UtcNow)) == true)
            {
                var limite = DateTime.UtcNow.AddDays(-RegistroEnvioRetencao.Dias);
                var expirados = db.RegistrosEnvio.Where(item => item.ClinicaId == delivery.ClinicaId && item.CriadoEmUtc < limite);
                if (db.Database.IsRelational()) await expirados.ExecuteDeleteAsync(ct);
                else { db.RegistrosEnvio.RemoveRange(await expirados.ToListAsync(ct)); await db.SaveChangesAsync(ct); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("Falha ao registrar envio no log: {ErrorType}", exception.GetType().Name);
        }
        finally
        {
            // Contexto compartilhado pelo lote: o registro não fica rastreado para o próximo SaveChanges.
            if (registro != null) db.Entry(registro).State = EntityState.Detached;
        }
    }

    private async Task<EventEmailMessage?> BuildMessageAsync(EventEmailDelivery delivery, CancellationToken ct)
    {
        var actorUser = await EventRecipientScope.ActiveUsers(db, delivery.ClinicaId)
            .SingleOrDefaultAsync(item => item.Id == delivery.SenderUserId, ct);
        if (actorUser == null) return null;
        var actor = await EventEmailRules.RequireActorAsync(db,
            new CurrentUserContext(actorUser.Id, actorUser.PerfilId, actorUser.Nome, delivery.ClinicaId,
                EquipeId: delivery.SenderEquipeId, EquipeOperadorId: delivery.SenderEquipeOperadorId), ct);
        var ev = await EventEmailRules.RequireEventAsync(db, delivery.EventId, actor, ct);
        if (ev.IsCompleted) return null;
        var users = await EventEmailRules.EligibleRecipientsAsync(db, ev.Id, actor, ct);
        var user = users.SingleOrDefault(item => item.Id == delivery.RecipientUserId);
        if (user == null && delivery.RecipientUserId == ev.CreatedByUserId)
            user = await EventEmailRules.EligibleCreatorAsync(db, ev, ct);
        if (user == null || EventEmailRules.NormalizeEmail(user.Email) != delivery.RecipientEmail) return null;
        // Sender/recipient/tenant revalidation above is unchanged. Build only from
        // the persisted event: HTML is never accepted from notification recipients.
        return EventEmailTemplateRenderer.Create(ev, user.Email);
    }
}


