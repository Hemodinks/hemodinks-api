using System.Globalization;
using System.Text;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HemodinksAPI.Application.Features.Support;

// "Deixe sua mensagem": nome, email e clínica vêm do usuário autenticado (nunca do formulário). O email vai com os
// anexos para a caixa do suporte; só depois de enviado é criada a notificação para os SuperAdmins (sem anexos).
// Nada da mensagem ou dos anexos é registrado em log.
public sealed class SendSupportMessageCommandHandler(
    ISupportDbContext db,
    ISupportAttachmentValidator attachmentValidator,
    ISupportEmailSender emailSender,
    IOptions<SupportOptions> options,
    ILogger<SendSupportMessageCommandHandler> logger,
    IRegistroEnvioWriter? registrosEnvio = null) : IRequestHandler<SendSupportMessageCommand, SendSupportMessageResult>
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<SendSupportMessageResult> Handle(SendSupportMessageCommand request, CancellationToken cancellationToken)
    {
        var user = request.CurrentUser;
        if (user.IsPaciente) throw new UnauthorizedAccessException("Sem permissao para acessar este recurso");

        if (!SupportMessageTypes.IsValid(request.Tipo)) throw new BusinessRuleException("Escolha o tipo da mensagem.");
        var tipo = request.Tipo!;
        var assunto = NormalizeSubject(request.Assunto);
        var mensagem = NormalizeMessage(request.Mensagem);
        if (request.Anexos.Count > SupportLimits.MaxAttachments)
            throw new BusinessRuleException($"Envie no máximo {SupportLimits.MaxAttachments} anexos.");

        // Filtro global de clínica: só encontra o usuário na clínica do contexto autenticado.
        var sender = await db.Users.AsNoTracking()
            .Where(item => item.Id == user.Id && item.ClinicaId == user.ClinicaId && item.Ativo)
            .Select(item => new { item.Nome, item.Email })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("Usuario autenticado invalido");
        var clinica = await db.Clinicas.AsNoTracking()
            .Where(item => item.Id == user.ClinicaId)
            .Select(item => new { item.Nome, item.Slug })
            .SingleOrDefaultAsync(cancellationToken);

        var anexos = await attachmentValidator.ValidateAsync(request.Anexos, cancellationToken);

        var settings = options.Value;
        var now = DateTime.UtcNow;
        var operador = user.EquipeOperadorId.HasValue && !string.Equals(user.Nome, sender.Nome, StringComparison.Ordinal)
            ? user.Nome : null;
        var body = BuildBody(tipo, assunto, mensagem, sender.Nome, sender.Email, operador, clinica?.Nome, clinica?.Slug, now, anexos);
        var email = new SupportEmailMessage(
            settings.ToEmail,
            string.IsNullOrWhiteSpace(sender.Email) || HemodinksAPI.Application.Security.TechnicalEmail.IsTechnical(sender.Email) ? null : sender.Email.Trim(),
            sender.Nome,
            $"[HemoDinks · {SupportMessageTypes.Label(tipo)}] {assunto}",
            body,
            anexos);

        try
        {
            await emailSender.SendAsync(email, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A mensagem do provedor pode conter endereços; só o tipo do erro vai para o log.
            logger.LogWarning("Falha no envio da mensagem de suporte: {ErrorType}", exception.GetType().Name);
            await registrosEnvio.RegistrarAsync(RegistroSuporte(user.Id, settings.ToEmail, RegistroEnvioStatus.Falha), CancellationToken.None);
            throw new SupportEmailUnavailableException();
        }
        await registrosEnvio.RegistrarAsync(RegistroSuporte(user.Id, settings.ToEmail, RegistroEnvioStatus.Enviado), cancellationToken);

        await NotifyPlatformAsync(settings, tipo, assunto, mensagem, sender.Nome, clinica?.Nome, user.ClinicaId, now, cancellationToken);
        return new SendSupportMessageResult(anexos.Count);
    }

    // Log de envios: só o e-mail à caixa do suporte (a notificação aos SuperAdmins da plataforma fica de fora,
    // para não expor a equipe da plataforma ao Administrador da clínica). Nunca assunto, mensagem ou anexos.
    private static RegistroEnvioEntrada RegistroSuporte(int remetenteId, string toEmail, string status) => new(
        RegistroEnvioCanais.Email, RegistroEnvioTipos.Suporte, status,
        RemetenteUsuarioId: remetenteId, DestinatarioEmail: toEmail, DestinatarioNome: "Suporte HemoDinks",
        MotivoFalha: RegistroEnvioMotivos.ProvedorIndisponivel);

    private async Task NotifyPlatformAsync(SupportOptions settings, string tipo, string assunto, string mensagem,
        string senderName, string? clinicName, int clinicId, DateTime now, CancellationToken cancellationToken)
    {
        var emails = settings.PlatformNotificationEmails
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();
        if (emails.Count == 0) return;

        var recipients = await db.UsuariosGlobais.AsNoTracking()
            .Where(item => item.Ativo && emails.Contains(item.Email.ToLower()))
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        if (recipients.Count == 0) return;

        var origin = string.IsNullOrWhiteSpace(clinicName) ? senderName : $"{senderName} ({clinicName})";
        var titulo = Truncate($"{origin} enviou {SupportMessageTypes.WithArticle(tipo)} sobre \"{assunto}\"", 200);
        var resumo = Summarize(mensagem);
        foreach (var recipient in recipients)
        {
            db.NotificacoesPlataforma.Add(new NotificacaoPlataforma
            {
                UsuarioGlobalId = recipient,
                Tipo = "suporte-" + tipo,
                Titulo = titulo,
                Resumo = resumo,
                ClinicaId = clinicId,
                DataCadastro = now,
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // O email já foi entregue: falhar aqui faria a pessoa reenviar. Registra só o tipo do erro.
            logger.LogWarning("Falha ao registrar notificacao de suporte: {ErrorType}", exception.GetType().Name);
        }
    }

    public static string NormalizeSubject(string? value)
    {
        var subject = (value ?? string.Empty).Trim();
        if (subject.Length < SupportLimits.SubjectMinLength || subject.Length > SupportLimits.SubjectMaxLength)
            throw new BusinessRuleException(
                $"O assunto deve ter entre {SupportLimits.SubjectMinLength} e {SupportLimits.SubjectMaxLength} caracteres.");
        // Sem quebras ou controles: o assunto vira cabeçalho do email.
        if (subject.Any(char.IsControl)) throw new BusinessRuleException("O assunto contém caracteres inválidos.");
        return subject;
    }

    public static string NormalizeMessage(string? value)
    {
        var message = (value ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (message.Length < SupportLimits.MessageMinLength || message.Length > SupportLimits.MessageMaxLength)
            throw new BusinessRuleException(
                $"A mensagem deve ter entre {SupportLimits.MessageMinLength} e {SupportLimits.MessageMaxLength} caracteres.");
        if (message.Any(c => char.IsControl(c) && c is not '\n' and not '\t'))
            throw new BusinessRuleException("A mensagem contém caracteres inválidos.");
        return message;
    }

    public static string Summarize(string message)
    {
        var compact = string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length <= SupportLimits.SummaryMaxLength
            ? compact
            : compact[..(SupportLimits.SummaryMaxLength - 1)].TrimEnd() + "…";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    private static string BuildBody(string tipo, string assunto, string mensagem, string nome, string? email,
        string? operador, string? clinicName, string? clinicSlug, DateTime now, IReadOnlyList<SupportAttachment> anexos)
    {
        var brasilia = TimeZoneInfo.ConvertTimeFromUtc(now, BrasiliaTimeZone());
        var text = new StringBuilder()
            .AppendLine("Nova mensagem enviada pelo formulário \"Deixe sua mensagem\" do HemoDinks.")
            .AppendLine()
            .AppendLine($"Tipo: {SupportMessageTypes.Label(tipo)}")
            .AppendLine($"Assunto: {assunto}")
            .AppendLine($"Nome: {nome}")
            .AppendLine($"Email: {email}");
        if (operador != null) text.AppendLine($"Operador da equipe: {operador}");
        text.AppendLine($"Clínica: {clinicName} ({clinicSlug})")
            .AppendLine($"Data e hora: {brasilia.ToString("dd/MM/yyyy HH:mm:ss", PtBr)} (Brasília)")
            .AppendLine($"Anexos: {(anexos.Count == 0 ? "nenhum" : string.Join(", ", anexos.Select(item => item.FileName)))}")
            .AppendLine()
            .AppendLine("Mensagem:")
            .AppendLine(mensagem.Replace("\n", Environment.NewLine));
        return text.ToString();
    }

    private static TimeZoneInfo BrasiliaTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time"); }
    }
}
