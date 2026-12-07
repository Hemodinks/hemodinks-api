using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Push;

// #460: inscrições do próprio usuário na clínica ativa. ClinicaId e UserId vêm do contexto autenticado.
public sealed class PushSubscriptionService(IPushFeatureDbContext context, IClinicaContext clinicaContext, TimeProvider? timeProvider = null)
{
    public const int MaxPerUser = 10;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task RegisterAsync(CurrentUserContext currentUser, string? endpoint, CancellationToken cancellationToken)
    {
        var clinicaId = RequireClinica();
        if (!WebPushEndpointPolicy.TryNormalize(endpoint, out var normalized))
        {
            throw new BusinessRuleException("Endereco de notificacao invalido.");
        }

        var hash = WebPushEndpointPolicy.Hash(normalized);
        var now = _time.GetUtcNow().UtcDateTime;
        // O mesmo dispositivo pode ter sido usado por outro login na clínica: a inscrição passa a ser de quem a registrou agora.
        var existing = await context.InscricoesPush.FirstOrDefaultAsync(item => item.ClinicaId == clinicaId && item.EndpointHash == hash, cancellationToken);
        if (existing != null)
        {
            existing.UserId = currentUser.Id;
            existing.AtualizadaEm = now;
        }
        else
        {
            context.InscricoesPush.Add(new InscricaoPush
            {
                ClinicaId = clinicaId, UserId = currentUser.Id, Endpoint = normalized, EndpointHash = hash, CriadaEm = now, AtualizadaEm = now
            });
        }

        await context.SaveChangesAsync(cancellationToken);

        // Limite de dispositivos por usuário: remove as mais antigas.
        var excess = await context.InscricoesPush
            .Where(item => item.ClinicaId == clinicaId && item.UserId == currentUser.Id)
            .OrderByDescending(item => item.AtualizadaEm).ThenByDescending(item => item.Id)
            .Skip(MaxPerUser)
            .ToListAsync(cancellationToken);
        if (excess.Count > 0)
        {
            context.InscricoesPush.RemoveRange(excess);
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    // Remove só a inscrição do próprio usuário; endereço desconhecido ou de outra pessoa não muda nada (sem revelar).
    public async Task UnregisterAsync(CurrentUserContext currentUser, string? endpoint, CancellationToken cancellationToken)
    {
        var clinicaId = RequireClinica();
        if (!WebPushEndpointPolicy.TryNormalize(endpoint, out var normalized)) return;
        var hash = WebPushEndpointPolicy.Hash(normalized);
        var own = await context.InscricoesPush
            .Where(item => item.ClinicaId == clinicaId && item.UserId == currentUser.Id && item.EndpointHash == hash)
            .ToListAsync(cancellationToken);
        if (own.Count == 0) return;
        context.InscricoesPush.RemoveRange(own);
        await context.SaveChangesAsync(cancellationToken);
    }

    private int RequireClinica() =>
        clinicaContext.ClinicaId ?? throw new UnauthorizedAccessException("Clinica nao resolvida.");
}
