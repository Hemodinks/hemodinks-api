namespace HemodinksAPI.Application.Features.Push;

public enum WebPushSendResult
{
    Sent,
    // 404/410: o navegador cancelou a inscrição; deve ser removida.
    Gone,
    Failed
}

// Envio Web Push sem conteúdo, assinado com VAPID. Sem chaves configuradas, IsEnabled = false.
public interface IWebPushSender
{
    bool IsEnabled { get; }

    string? PublicKey { get; }

    Task<WebPushSendResult> SendAsync(string endpoint, CancellationToken cancellationToken);
}
