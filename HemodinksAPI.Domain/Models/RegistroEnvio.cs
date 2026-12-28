namespace HemodinksAPI.Domain.Models;

// Log de envios (Opções → Envios): e-mails, avisos da agenda no sistema e push. Só metadados de quem enviou,
// para quem e quando. Nunca guarda token, código, conteúdo, anexo ou CPF. Nome e e-mail são cópia do momento do
// envio; sem FK para usuário de propósito, para o registro sobreviver a exclusões. Retenção de 90 dias.
public class RegistroEnvio : IClinicaOwnedEntity
{
    public long Id { get; set; }

    public int ClinicaId { get; set; }

    public Clinica Clinica { get; set; } = null!;

    // email | notificacao | push | whatsapp
    public string Canal { get; set; } = null!;

    // primeiro-acesso, recuperacao-senha, troca-email, suporte, evento-agenda, aviso-agenda, link-whatsapp
    public string Tipo { get; set; } = null!;

    // enviado | enfileirado | falha | cancelado (o sistema deixou de enviar de propósito)
    public string Status { get; set; } = null!;

    // Lista fechada (RegistroEnvioMotivos), só em falha ou cancelado; nunca a mensagem do provedor.
    public string? MotivoFalha { get; set; }

    public int? RemetenteUsuarioId { get; set; }

    public string? RemetenteNome { get; set; }

    public int? DestinatarioUsuarioId { get; set; }

    public string? DestinatarioNome { get; set; }

    public string? DestinatarioEmail { get; set; }

    public DateTime CriadoEmUtc { get; set; } = DateTime.UtcNow;

    public DateTime? EnviadoEmUtc { get; set; }
}
