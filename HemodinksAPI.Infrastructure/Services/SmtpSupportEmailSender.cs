using System.Net;
using System.Net.Mail;
using System.Text;
using HemodinksAPI.Application.Features.Support;
using Microsoft.Extensions.Options;

namespace HemodinksAPI.Infrastructure.Services;

// Email do formulário de suporte, pelo mesmo SMTP dos demais emails (conta Gmail do HemoDinks). Texto puro, com
// Reply-To do usuário autenticado e os anexos já validados.
public sealed class SmtpSupportEmailSender(IOptions<EmailOptions> options) : ISupportEmailSender
{
    // Anexos de até 10 MB levam mais que o timeout padrão (10 s) dos demais emails.
    private const int MinimumTimeoutSeconds = 60;
    private const int MaximumTimeoutSeconds = 120;

    // Interno para testar o MIME sem enviar a um servidor SMTP externo.
    internal static MailMessage CreateMailMessage(SupportEmailMessage support, EmailOptions email)
    {
        var message = new MailMessage
        {
            From = new MailAddress(email.FromEmail!, email.FromName ?? "HemoDinks"),
            Subject = support.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = support.Body,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(support.ToEmail));
        if (support.ReplyToEmail != null && MailAddress.TryCreate(support.ReplyToEmail, support.ReplyToName, out var replyTo))
            message.ReplyToList.Add(replyTo);
        foreach (var attachment in support.Attachments)
        {
            var content = attachment.Content;
            var item = new Attachment(new MemoryStream(content.Array!, content.Offset, content.Count, writable: false),
                attachment.FileName, attachment.ContentType);
            item.NameEncoding = Encoding.UTF8;
            message.Attachments.Add(item);
        }
        return message;
    }

    public async Task SendAsync(SupportEmailMessage support, CancellationToken cancellationToken)
    {
        var email = options.Value;
        if (!(string.Equals(email.Provider, "Smtp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(email.Provider, "GmailSmtp", StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrWhiteSpace(email.Smtp.Host) || string.IsNullOrWhiteSpace(email.FromEmail)
            || string.IsNullOrWhiteSpace(email.Smtp.Username) || string.IsNullOrWhiteSpace(email.Smtp.Password)
            || email.Smtp.Port is < 1 or > 65535)
            throw new InvalidOperationException("Envio de email indisponivel.");
        using var message = CreateMailMessage(support, email);
        using var client = new SmtpClient(email.Smtp.Host, email.Smtp.Port)
        {
            EnableSsl = email.Smtp.EnableSsl, DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Timeout = Math.Clamp(email.Smtp.TimeoutSeconds, MinimumTimeoutSeconds, MaximumTimeoutSeconds) * 1000,
            Credentials = new NetworkCredential(email.Smtp.Username, email.Smtp.Password)
        };
        await client.SendMailAsync(message, cancellationToken);
    }
}
