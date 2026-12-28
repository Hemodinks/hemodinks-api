using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.RegistrosEnvio;

public static class RegistroEnvioCanais
{
    public const string Email = "email";
    public const string Notificacao = "notificacao";
    public const string Push = "push";
    public const string Whatsapp = "whatsapp";

    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal) { Email, Notificacao, Push, Whatsapp };
}

public static class RegistroEnvioTipos
{
    public const string PrimeiroAcesso = "primeiro-acesso";
    public const string RecuperacaoSenha = "recuperacao-senha";
    public const string TrocaEmail = "troca-email";
    public const string Suporte = "suporte";
    public const string EventoAgenda = "evento-agenda";
    public const string AvisoAgenda = "aviso-agenda";
    // Link de WhatsApp do paciente gerado pelo usuário (a mensagem sai do WhatsApp dele, não do sistema).
    public const string LinkWhatsapp = "link-whatsapp";

    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal)
        { PrimeiroAcesso, RecuperacaoSenha, TrocaEmail, Suporte, EventoAgenda, AvisoAgenda, LinkWhatsapp };
}

public static class RegistroEnvioStatus
{
    public const string Enviado = "enviado";
    public const string Enfileirado = "enfileirado";
    public const string Falha = "falha";
    // O sistema deixou de enviar de propósito (ex.: destinatário inativado depois do pedido).
    public const string Cancelado = "cancelado";

    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal) { Enviado, Enfileirado, Falha, Cancelado };
}

// Motivo da falha ou do cancelamento: lista fechada, nunca a mensagem do provedor (pode conter endereços).
public static class RegistroEnvioMotivos
{
    public const string ProvedorIndisponivel = "provedor-indisponivel";
    public const string TentativasEsgotadas = "tentativas-esgotadas";
    public const string DestinatarioIndisponivel = "destinatario-indisponivel";
    public const string RemetenteSemPermissao = "remetente-sem-permissao";
    public const string EventoIndisponivel = "evento-indisponivel";
}

/// <summary>
/// Um envio a registrar. ClinicaId não faz parte da entrada: o writer usa a clínica do contexto autenticado.
/// Nome e e-mail ausentes são resolvidos pelo id do usuário, sob o filtro de tenant.
/// </summary>
public sealed record RegistroEnvioEntrada(
    string Canal,
    string Tipo,
    string Status,
    int? RemetenteUsuarioId = null,
    int? DestinatarioUsuarioId = null,
    string? DestinatarioEmail = null,
    string? DestinatarioNome = null,
    string? RemetenteNome = null,
    DateTime? EnviadoEmUtc = null,
    string? MotivoFalha = null);

public static class RegistroEnvioEmail
{
    // E-mail técnico (cadastro sem e-mail) não é endereço real: não aparece no log.
    public static string? Visivel(string? email)
        => string.IsNullOrWhiteSpace(email) || Security.TechnicalEmail.IsTechnical(email) ? null : email.Trim();
}

/// <summary>Grava o log de envios. Nunca lança: falha ao registrar não pode quebrar o envio.</summary>
public interface IRegistroEnvioWriter
{
    Task RegistrarAsync(IReadOnlyCollection<RegistroEnvioEntrada> entradas, CancellationToken cancellationToken);
}

public static class RegistroEnvioWriterExtensions
{
    public static Task RegistrarAsync(this IRegistroEnvioWriter? writer, RegistroEnvioEntrada entrada, CancellationToken cancellationToken)
        => writer?.RegistrarAsync([entrada], cancellationToken) ?? Task.CompletedTask;
}

// Leitura sempre sob o filtro de tenant (AppDbContext da requisição).
public interface IRegistroEnvioDbContext
{
    DbSet<RegistroEnvio> RegistrosEnvio { get; }
}

// Retenção de 90 dias feita com o banco já acordado por um envio: uma vez por dia por clínica e processo. Singleton.
public sealed class RegistroEnvioRetencao
{
    public const int Dias = 90;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateOnly> _ultima = new();

    public bool DevePurgar(int clinicaId, DateOnly hoje)
    {
        while (true)
        {
            if (!_ultima.TryGetValue(clinicaId, out var ultima))
            {
                if (_ultima.TryAdd(clinicaId, hoje)) return true;
                continue;
            }
            if (ultima >= hoje) return false;
            if (_ultima.TryUpdate(clinicaId, hoje, ultima)) return true;
        }
    }
}
