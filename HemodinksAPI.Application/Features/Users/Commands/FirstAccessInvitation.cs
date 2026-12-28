using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.Users.Commands;

internal static class FirstAccessInvitation
{
    public static async Task<bool> TrySendAsync(
        IPasswordResetDbContext context,
        IPasswordResetNotificationSender? notificationSender,
        User user,
        ILogger logger,
        CancellationToken cancellationToken,
        IRegistroEnvioWriter? registros = null,
        int? remetenteUsuarioId = null)
    {
        if (notificationSender == null || TechnicalEmail.IsTechnical(user.Email))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        var token = PasswordResetRules.GenerateToken();
        var tokenEntity = PasswordCommandMutations.CreatePasswordResetToken(
            user.ClinicaId,
            user.Id,
            token,
            null,
            now);

        await PasswordCommandMutations.InvalidateActiveTokensAsync(
            context,
            user.Id,
            now,
            cancellationToken);
        context.PasswordResetTokens.Add(tokenEntity);
        await context.SaveChangesAsync(cancellationToken);

        try
        {
            var dispatch = await notificationSender.SendAsync(
                new PasswordResetNotification(
                    user.Email,
                    user.Nome,
                    token,
                    tokenEntity.ExpiresAt,
                    user.ClinicaId),
                cancellationToken);
            await registros.RegistrarAsync(Registro(user, remetenteUsuarioId,
                dispatch == PasswordResetNotificationDispatchStatus.Queued ? RegistroEnvioStatus.Enfileirado : RegistroEnvioStatus.Enviado),
                cancellationToken);
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Só o tipo do erro: mensagens do provedor podem trazer o endereço do destinatário.
            logger.LogError(
                "Nao foi possivel enviar o convite de primeiro acesso para o usuario {UserId}: {ErrorType}",
                user.Id,
                exception.GetType().Name);
            await PasswordCommandMutations.InvalidateActiveTokensAsync(
                context,
                user.Id,
                DateTime.UtcNow,
                cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            await registros.RegistrarAsync(Registro(user, remetenteUsuarioId, RegistroEnvioStatus.Falha) with
                { MotivoFalha = RegistroEnvioMotivos.ProvedorIndisponivel }, cancellationToken);
            return false;
        }
    }

    // Log de envios: só quem enviou, para quem e a situação; nunca o token.
    private static RegistroEnvioEntrada Registro(User user, int? remetenteUsuarioId, string status) => new(
        RegistroEnvioCanais.Email, RegistroEnvioTipos.PrimeiroAcesso, status,
        RemetenteUsuarioId: remetenteUsuarioId, DestinatarioUsuarioId: user.Id,
        DestinatarioEmail: user.Email, DestinatarioNome: user.Nome);
}
