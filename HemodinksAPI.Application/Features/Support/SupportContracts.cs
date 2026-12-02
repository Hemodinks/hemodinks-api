using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Storage;
using MediatR;

namespace HemodinksAPI.Application.Features.Support;

public sealed class SupportOptions
{
    public const string SectionName = "Support";

    /// <summary>Caixa que recebe as mensagens do formulário "Deixe sua mensagem".</summary>
    public string ToEmail { get; set; } = "gmtechsolutions@outlook.com.br";

    /// <summary>Emails das identidades globais notificadas no sistema (vem de Platform:SuperAdminEmails).</summary>
    public List<string> PlatformNotificationEmails { get; set; } = [];
}

public static class SupportMessageTypes
{
    public const string Reclamacao = "reclamacao";
    public const string Sugestao = "sugestao";
    public const string Duvida = "duvida";
    public const string Elogio = "elogio";

    private static readonly IReadOnlyDictionary<string, (string Label, string WithArticle)> Labels =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            [Reclamacao] = ("Reclamação", "uma reclamação"),
            [Sugestao] = ("Sugestão", "uma sugestão"),
            [Duvida] = ("Dúvida", "uma dúvida"),
            [Elogio] = ("Elogio", "um elogio"),
        };

    public static bool IsValid(string? tipo) => tipo != null && Labels.ContainsKey(tipo);

    public static string Label(string tipo) => Labels[tipo].Label;

    public static string WithArticle(string tipo) => Labels[tipo].WithArticle;
}

public static class SupportLimits
{
    public const int MaxAttachments = 3;
    public const long MaxAttachmentBytes = 5 * 1024 * 1024;
    public const long MaxTotalAttachmentBytes = 10 * 1024 * 1024;
    public const int SubjectMinLength = 3;
    public const int SubjectMaxLength = 120;
    public const int MessageMinLength = 10;
    public const int MessageMaxLength = 5000;
    public const int SummaryMaxLength = 160;
}

public sealed record SendSupportMessageCommand(
    CurrentUserContext CurrentUser,
    string? Tipo,
    string? Assunto,
    string? Mensagem,
    IReadOnlyList<UploadedFile> Anexos) : IRequest<SendSupportMessageResult>;

public sealed record SendSupportMessageResult(int AttachmentCount);

// Content aponta para o buffer lido (sem cópia extra do anexo na memória).
public sealed record SupportAttachment(string FileName, string ContentType, ArraySegment<byte> Content);

/// <summary>Valida e lê os anexos (extensão, assinatura do conteúdo e tamanho). Nada é armazenado.</summary>
public interface ISupportAttachmentValidator
{
    Task<IReadOnlyList<SupportAttachment>> ValidateAsync(IReadOnlyList<UploadedFile> files, CancellationToken cancellationToken);
}

public sealed record SupportEmailMessage(
    string ToEmail,
    string? ReplyToEmail,
    string ReplyToName,
    string Subject,
    string Body,
    IReadOnlyList<SupportAttachment> Attachments);

public interface ISupportEmailSender
{
    Task SendAsync(SupportEmailMessage message, CancellationToken cancellationToken);
}

/// <summary>O envio do email falhou; a resposta não expõe detalhes do provedor.</summary>
public sealed class SupportEmailUnavailableException() : Exception("Envio de email de suporte indisponivel.");

public sealed record ListPlatformNotificationsQuery(CurrentUserContext CurrentUser) : IRequest<PlatformNotificationsResult>;

public sealed record MarkPlatformNotificationsReadCommand(CurrentUserContext CurrentUser) : IRequest<int>;

public sealed record PlatformNotificationDto(
    long Id,
    string Tipo,
    string Titulo,
    string Resumo,
    string? ClinicaNome,
    DateTime DataCadastro,
    DateTime? LidaEm);

public sealed record PlatformNotificationsResult(int NaoLidas, IReadOnlyList<PlatformNotificationDto> Itens);
