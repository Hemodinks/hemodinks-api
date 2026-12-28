using HemodinksAPI.Application.Services;

namespace HemodinksAPI.Tests;

internal sealed class RecordingPasswordResetNotificationSender : IPasswordResetNotificationSender
{
    public List<PasswordResetNotification> Notifications { get; } = [];

    // Simula o provedor de e-mail fora do ar (o envio falha sem registrar a notificação).
    public bool Fail { get; set; }

    public Task<PasswordResetNotificationDispatchStatus> SendAsync(
        PasswordResetNotification notification,
        CancellationToken cancellationToken)
    {
        if (Fail)
            throw new InvalidOperationException("Provedor de e-mail indisponível (simulado).");
        Notifications.Add(notification);
        return Task.FromResult(PasswordResetNotificationDispatchStatus.Sent);
    }
}
